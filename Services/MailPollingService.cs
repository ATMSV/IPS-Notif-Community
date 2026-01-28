using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Intermech.Interfaces;
using Intermech.Interfaces.Client;
using Intermech.Kernel.Search;
using IPS_Notif.Constants;
using IPS_Notif.Entities;
using IPS_Notif.Helpers;

namespace IPS_Notif.Services
{
    /// <summary>
    /// Сервис polling для проверки почты
    /// Независим от стандартных настроек IPS - работает всегда
    /// </summary>
    public class MailPollingService : IDisposable
    {
        private System.Threading.Timer _timer;
        private long _lastUnreadCount = -1;
        private bool _isRunning;
        private int _intervalSeconds = 60; // По умолчанию 1 минута
        private readonly object _lock = new object();

        // Кэшированные типы и методы для рефлексии
        private Type _mailViewType;
        private Type _mailTypeEnum;
        private MethodInfo _countMailMethod;
        private object _mailTypeInbox; // MailType.Inbox enum value
        private bool _reflectionInitialized;

        // CheckMailService для принудительного обновления счётчика
        private object _checkMailService;
        private MethodInfo _countUnreadMailMethod;

        // Контрол для маршалирования в UI поток
        private Control _invokeControl;
        private SynchronizationContext _syncContext;

        // Хранение ID уже показанных писем (чтобы не показывать повторно)
        private readonly HashSet<long> _shownMailIds = new HashSet<long>();
        private const int MAX_SHOWN_IDS = 1000; // Максимум записей в кэше

        /// <summary>
        /// Событие при обнаружении новой почты (количество)
        /// </summary>
        public event Action<int> OnNewMailDetected;

        /// <summary>
        /// Событие при обнаружении новой почты (с информацией о письмах)
        /// </summary>
        public event Action<List<NotificationItem>> OnNewMailWithDetails;

        /// <summary>
        /// Событие при изменении количества непрочитанных
        /// </summary>
        public event Action<long, long> OnUnreadCountChanged;

        /// <summary>
        /// Интервал проверки в секундах
        /// </summary>
        public int IntervalSeconds
        {
            get => _intervalSeconds;
            set
            {
                _intervalSeconds = Math.Max(10, Math.Min(600, value)); // 10 сек - 10 мин
                if (_isRunning)
                {
                    // Перезапускаем таймер с новым интервалом
                    _timer?.Change(_intervalSeconds * 1000, _intervalSeconds * 1000);
                }
            }
        }

        /// <summary>
        /// Текущее количество непрочитанных
        /// </summary>
        public long LastUnreadCount => _lastUnreadCount;

        /// <summary>
        /// Инициализация UI контекста (вызывать из UI потока до Start!)
        /// </summary>
        public void InitializeUIContext()
        {
            _syncContext = SynchronizationContext.Current;
            if (_invokeControl == null || _invokeControl.IsDisposed)
            {
                _invokeControl = new Control();
                _invokeControl.CreateControl();
            }
            DebugLogger.Log($"[MailPollingService] UI контекст инициализирован: SyncContext={_syncContext?.GetType().Name ?? "null"}, InvokeControl={_invokeControl?.IsHandleCreated}");
        }

        /// <summary>
        /// Запустить polling
        /// </summary>
        public void Start()
        {
            if (_isRunning)
            {
                DebugLogger.Log("[MailPollingService] Уже запущен");
                return;
            }

            try
            {
                DebugLogger.Log($"[MailPollingService] Запуск с интервалом {_intervalSeconds} сек...");

                // Проверяем UI контекст (должен быть инициализирован через InitializeUIContext до Start)
                if (_invokeControl == null || _invokeControl.IsDisposed)
                {
                    DebugLogger.Log("[MailPollingService] ВНИМАНИЕ: UI контекст не инициализирован! Вызовите InitializeUIContext() из UI потока до Start()");
                    // Пробуем создать здесь (может не работать из фонового потока)
                    _syncContext = SynchronizationContext.Current;
                    _invokeControl = new Control();
                    _invokeControl.CreateControl();
                }
                DebugLogger.Log($"[MailPollingService] UI контекст: {_syncContext?.GetType().Name ?? "null"}, InvokeControl: {_invokeControl?.IsHandleCreated}");

                // Инициализируем рефлексию
                InitializeReflection();

                // Исследуем API (только для отладки)
                ExploreMailApiOnce();

                // Первая проверка сразу (мы в UI потоке, можно вызывать напрямую)
                _lastUnreadCount = GetUnreadCountInternal();
                DebugLogger.Log($"[MailPollingService] Начальное количество непрочитанных: {_lastUnreadCount}");

                // Запускаем таймер
                _timer = new System.Threading.Timer(TimerCallback, null, _intervalSeconds * 1000, _intervalSeconds * 1000);
                _isRunning = true;

                DebugLogger.Log("[MailPollingService] Запущен успешно");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[MailPollingService] Ошибка запуска", ex);
            }
        }

        /// <summary>
        /// Остановить polling
        /// </summary>
        public void Stop()
        {
            if (!_isRunning)
                return;

            try
            {
                _timer?.Dispose();
                _timer = null;
                _isRunning = false;

                // Освобождаем invoke control
                if (_invokeControl != null && !_invokeControl.IsDisposed)
                {
                    try { _invokeControl.Dispose(); } catch { }
                    _invokeControl = null;
                }

                DebugLogger.Log("[MailPollingService] Остановлен");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[MailPollingService] Ошибка остановки", ex);
            }
        }

        /// <summary>
        /// Принудительная проверка почты
        /// </summary>
        public void CheckNow()
        {
            ThreadPool.QueueUserWorkItem(_ => TimerCallback(null));
        }

        /// <summary>
        /// Callback таймера (вызывается из фонового потока)
        /// </summary>
        private void TimerCallback(object state)
        {
            lock (_lock)
            {
                try
                {
                    DebugLogger.Log("[MailPollingService] Проверка почты...");

                    // Получаем счётчик (маршалируя в UI поток если нужно)
                    long currentCount = GetUnreadCount();
                    DebugLogger.Log($"[MailPollingService] Непрочитанных: {currentCount} (было: {_lastUnreadCount})");

                    // Игнорируем -1 (ошибка получения данных)
                    if (currentCount < 0)
                    {
                        DebugLogger.Log("[MailPollingService] Пропуск: получено -1 (ошибка)");
                        return;
                    }

                    if (currentCount != _lastUnreadCount)
                    {
                        long oldCount = _lastUnreadCount;
                        _lastUnreadCount = currentCount;

                        // Уведомляем об изменении
                        OnUnreadCountChanged?.Invoke(oldCount, currentCount);

                        // Если стало больше - есть новая почта
                        if (currentCount > oldCount)
                        {
                            int newMessages = (int)(currentCount - Math.Max(0, oldCount));
                            DebugLogger.Log($"[MailPollingService] Обнаружено новых сообщений: {newMessages}");

                            // Пробуем получить информацию о письмах
                            if (OnNewMailWithDetails != null)
                            {
                                var mailItems = GetRecentUnreadMails(newMessages);
                                if (mailItems != null && mailItems.Count > 0)
                                {
                                    OnNewMailWithDetails.Invoke(mailItems);
                                }
                                else
                                {
                                    // Fallback - только количество
                                    OnNewMailDetected?.Invoke(newMessages);
                                }
                            }
                            else
                            {
                                OnNewMailDetected?.Invoke(newMessages);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    DebugLogger.LogError("[MailPollingService] Ошибка проверки почты", ex);
                }
            }
        }

        /// <summary>
        /// Инициализация рефлексии для вызова MailView.CountMail
        /// </summary>
        private void InitializeReflection()
        {
            if (_reflectionInitialized)
                return;

            try
            {
                // Ищем сборку Intermech.Workflow.Client в загруженных
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (assembly.GetName().Name == "Intermech.Workflow.Client")
                    {
                        DebugLogger.Log("[MailPollingService] Сборка Intermech.Workflow.Client найдена");

                        // Логируем все типы связанные с Mail для исследования API
                        LogMailRelatedTypes(assembly);

                        // Сначала ищем MailType enum
                        _mailTypeEnum = assembly.GetType("Intermech.Workflow.Client.MailType");
                        DebugLogger.Log($"[MailPollingService] MailType enum найден напрямую: {_mailTypeEnum != null}");

                        // Если не найден напрямую, ищем через MailBoxNode.MailType property
                        if (_mailTypeEnum == null)
                        {
                            var mailBoxNodeType = assembly.GetType("Intermech.Workflow.Client.MailBoxNode");
                            if (mailBoxNodeType != null)
                            {
                                var mailTypeProp = mailBoxNodeType.GetProperty("MailType");
                                if (mailTypeProp != null)
                                {
                                    _mailTypeEnum = mailTypeProp.PropertyType;
                                    DebugLogger.Log($"[MailPollingService] MailType enum найден через MailBoxNode: {_mailTypeEnum?.FullName}");
                                }
                            }
                        }

                        if (_mailTypeEnum != null && _mailTypeEnum.IsEnum)
                        {
                            // Получаем значение MailType.Inbox
                            var values = Enum.GetValues(_mailTypeEnum);
                            var names = Enum.GetNames(_mailTypeEnum);

                            DebugLogger.Log($"[MailPollingService] MailType значения: {string.Join(", ", names)}");

                            // Ищем Inbox
                            for (int i = 0; i < names.Length; i++)
                            {
                                if (names[i].ToLower().Contains("inbox") || names[i].ToLower() == "in")
                                {
                                    _mailTypeInbox = values.GetValue(i);
                                    DebugLogger.Log($"[MailPollingService] MailType.Inbox = {_mailTypeInbox}");
                                    break;
                                }
                            }

                            // Если не нашли Inbox, берём первое значение
                            if (_mailTypeInbox == null && values.Length > 0)
                            {
                                _mailTypeInbox = values.GetValue(0);
                                DebugLogger.Log($"[MailPollingService] MailType первое значение = {_mailTypeInbox}");
                            }
                        }

                        _mailViewType = assembly.GetType("Intermech.Workflow.Client.MailView");
                        DebugLogger.Log($"[MailPollingService] MailView найден: {_mailViewType != null}");

                        if (_mailViewType != null)
                        {
                            // Логируем все методы MailView
                            LogTypeMethods(_mailViewType, "MailView");
                        }

                        // Исследуем MailNode
                        var mailNodeType = assembly.GetType("Intermech.Workflow.Client.MailNode");
                        if (mailNodeType != null)
                        {
                            LogTypeMethods(mailNodeType, "MailNode");
                            LogTypeProperties(mailNodeType, "MailNode");
                            LogTypeEvents(mailNodeType, "MailNode");
                        }

                        // Исследуем InboxDescriptor
                        var inboxDescType = assembly.GetType("Intermech.Workflow.Client.InboxDescriptor");
                        if (inboxDescType != null)
                        {
                            LogTypeMethods(inboxDescType, "InboxDescriptor");
                            LogTypeProperties(inboxDescType, "InboxDescriptor");
                        }

                        // Пробуем найти CountMail
                        if (_mailViewType != null && _mailTypeEnum != null)
                        {
                            _countMailMethod = _mailViewType.GetMethod("CountMail",
                                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
                                null,
                                new Type[] { _mailTypeEnum, typeof(bool), typeof(bool) },
                                null);

                            DebugLogger.Log($"[MailPollingService] CountMail(MailType,bool,bool) найден: {_countMailMethod != null}");
                        }

                        break;
                    }
                }

                _reflectionInitialized = true;
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[MailPollingService] Ошибка инициализации рефлексии", ex);
            }
        }

        /// <summary>
        /// Логирование всех типов связанных с Mail
        /// </summary>
        private void LogMailRelatedTypes(Assembly assembly)
        {
            DebugLogger.Log("[MailPollingService] === Типы связанные с Mail ===");
            foreach (var type in assembly.GetTypes())
            {
                if (type.Name.Contains("Mail") || type.Name.Contains("Inbox") || type.Name.Contains("Notification"))
                {
                    DebugLogger.Log($"  Тип: {type.FullName}");
                }
            }

            // Исследуем CheckMailService
            var checkMailServiceType = assembly.GetType("Intermech.Workflow.Client.CheckMailService");
            if (checkMailServiceType != null)
            {
                DebugLogger.Log("[MailPollingService] === CheckMailService найден! ===");
                LogTypeMethods(checkMailServiceType, "CheckMailService");
                LogTypeProperties(checkMailServiceType, "CheckMailService");
                LogTypeEvents(checkMailServiceType, "CheckMailService");
            }

            // Исследуем ICheckMailService
            var iCheckMailServiceType = assembly.GetType("Intermech.Workflow.Client.ICheckMailService");
            if (iCheckMailServiceType != null)
            {
                DebugLogger.Log("[MailPollingService] === ICheckMailService найден! ===");
                LogTypeMethods(iCheckMailServiceType, "ICheckMailService");
                LogTypeProperties(iCheckMailServiceType, "ICheckMailService");
                LogTypeEvents(iCheckMailServiceType, "ICheckMailService");

                // Пробуем получить экземпляр CheckMailService через ServiceProvider
                TryInitializeCheckMailService(iCheckMailServiceType, checkMailServiceType);
            }

            // Исследуем MailBoxNode
            var mailBoxNodeType = assembly.GetType("Intermech.Workflow.Client.MailBoxNode");
            if (mailBoxNodeType != null)
            {
                DebugLogger.Log("[MailPollingService] === MailBoxNode ===");
                LogTypeMethods(mailBoxNodeType, "MailBoxNode");
                LogTypeProperties(mailBoxNodeType, "MailBoxNode");
                LogTypeEvents(mailBoxNodeType, "MailBoxNode");
            }

            // Исследуем InboxNode
            var inboxNodeType = assembly.GetType("Intermech.Workflow.Client.InboxNode");
            if (inboxNodeType != null)
            {
                DebugLogger.Log("[MailPollingService] === InboxNode ===");
                LogTypeMethods(inboxNodeType, "InboxNode");
                LogTypeProperties(inboxNodeType, "InboxNode");
                LogTypeEvents(inboxNodeType, "InboxNode");
            }
        }

        /// <summary>
        /// Логирование методов типа
        /// </summary>
        private void LogTypeMethods(Type type, string typeName)
        {
            DebugLogger.Log($"[MailPollingService] === Методы {typeName} ===");
            var methods = type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (var m in methods)
            {
                if (m.DeclaringType == type) // Только собственные методы
                {
                    var pars = string.Join(", ", Array.ConvertAll(m.GetParameters(), p => $"{p.ParameterType.Name} {p.Name}"));
                    var staticMod = m.IsStatic ? "static " : "";
                    DebugLogger.Log($"  {staticMod}{m.ReturnType.Name} {m.Name}({pars})");
                }
            }
        }

        /// <summary>
        /// Логирование свойств типа
        /// </summary>
        private void LogTypeProperties(Type type, string typeName)
        {
            DebugLogger.Log($"[MailPollingService] === Свойства {typeName} ===");
            var props = type.GetProperties(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (var p in props)
            {
                if (p.DeclaringType == type)
                {
                    var staticMod = p.GetMethod?.IsStatic == true ? "static " : "";
                    DebugLogger.Log($"  {staticMod}{p.PropertyType.Name} {p.Name}");
                }
            }
        }

        /// <summary>
        /// Логирование событий типа
        /// </summary>
        private void LogTypeEvents(Type type, string typeName)
        {
            DebugLogger.Log($"[MailPollingService] === События {typeName} ===");
            var events = type.GetEvents(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (var e in events)
            {
                if (e.DeclaringType == type)
                {
                    var staticMod = e.AddMethod?.IsStatic == true ? "static " : "";
                    DebugLogger.Log($"  {staticMod}event {e.EventHandlerType?.Name} {e.Name}");
                }
            }
        }

        /// <summary>
        /// Попытка инициализации CheckMailService для принудительного обновления счётчика
        /// </summary>
        private void TryInitializeCheckMailService(Type interfaceType, Type implementationType)
        {
            try
            {
                // Способ 1: Через ServiceProvider
                var serviceProvider = ServiceProviderManager.ServiceProvider;
                if (serviceProvider != null && interfaceType != null)
                {
                    _checkMailService = serviceProvider.GetService(interfaceType);
                    if (_checkMailService != null)
                    {
                        DebugLogger.Log("[MailPollingService] CheckMailService получен через ServiceProvider");
                    }
                }

                // Способ 2: Если не получилось через ServiceProvider, ищем синглтон
                if (_checkMailService == null && implementationType != null)
                {
                    // Ищем статическое свойство Instance или Current
                    var instanceProp = implementationType.GetProperty("Instance",
                        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    if (instanceProp != null)
                    {
                        _checkMailService = instanceProp.GetValue(null);
                        DebugLogger.Log("[MailPollingService] CheckMailService получен через Instance");
                    }
                    else
                    {
                        var currentProp = implementationType.GetProperty("Current",
                            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                        if (currentProp != null)
                        {
                            _checkMailService = currentProp.GetValue(null);
                            DebugLogger.Log("[MailPollingService] CheckMailService получен через Current");
                        }
                    }
                }

                // Способ 3: Ищем статический экземпляр в полях
                if (_checkMailService == null && implementationType != null)
                {
                    var fields = implementationType.GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                    foreach (var field in fields)
                    {
                        if (field.FieldType == implementationType ||
                            (interfaceType != null && interfaceType.IsAssignableFrom(field.FieldType)))
                        {
                            _checkMailService = field.GetValue(null);
                            if (_checkMailService != null)
                            {
                                DebugLogger.Log($"[MailPollingService] CheckMailService получен через поле {field.Name}");
                                break;
                            }
                        }
                    }
                }

                // Получаем метод CountUnreadMail
                if (_checkMailService != null)
                {
                    _countUnreadMailMethod = _checkMailService.GetType().GetMethod("CountUnreadMail",
                        BindingFlags.Instance | BindingFlags.Public,
                        null,
                        new Type[] { typeof(bool) },
                        null);

                    if (_countUnreadMailMethod != null)
                    {
                        DebugLogger.Log("[MailPollingService] Метод CountUnreadMail(bool) найден!");
                    }
                    else
                    {
                        // Может быть без параметров?
                        _countUnreadMailMethod = _checkMailService.GetType().GetMethod("CountUnreadMail",
                            BindingFlags.Instance | BindingFlags.Public);
                        if (_countUnreadMailMethod != null)
                        {
                            DebugLogger.Log($"[MailPollingService] Метод CountUnreadMail найден с параметрами: {string.Join(", ", Array.ConvertAll(_countUnreadMailMethod.GetParameters(), p => p.ParameterType.Name))}");
                        }
                    }
                }
                else
                {
                    DebugLogger.Log("[MailPollingService] CheckMailService не найден");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[MailPollingService] Ошибка инициализации CheckMailService", ex);
            }
        }

        /// <summary>
        /// Вызвать CheckMailService.CountUnreadMail для принудительного обновления кэша
        /// </summary>
        private void RefreshMailCount()
        {
            try
            {
                if (_checkMailService != null && _countUnreadMailMethod != null)
                {
                    var parameters = _countUnreadMailMethod.GetParameters();
                    object result;

                    if (parameters.Length == 1 && parameters[0].ParameterType == typeof(bool))
                    {
                        // CountUnreadMail(showForm: false) - не показывать форму
                        result = _countUnreadMailMethod.Invoke(_checkMailService, new object[] { false });
                    }
                    else if (parameters.Length == 0)
                    {
                        result = _countUnreadMailMethod.Invoke(_checkMailService, null);
                    }
                    else
                    {
                        DebugLogger.Log($"[MailPollingService] Неизвестная сигнатура CountUnreadMail");
                        return;
                    }

                    DebugLogger.Log($"[MailPollingService] CountUnreadMail вызван успешно");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[MailPollingService] Ошибка вызова CountUnreadMail", ex);
            }
        }

        /// <summary>
        /// Получить количество непрочитанных сообщений (с маршалированием в UI поток)
        /// </summary>
        private long GetUnreadCount()
        {
            try
            {
                // Если мы в UI потоке - вызываем напрямую
                if (_invokeControl != null && _invokeControl.IsHandleCreated && !_invokeControl.InvokeRequired)
                {
                    return GetUnreadCountInternal();
                }

                // Если нужно маршалировать в UI поток
                if (_invokeControl != null && _invokeControl.IsHandleCreated)
                {
                    long result = -1;
                    try
                    {
                        _invokeControl.Invoke(new Action(() =>
                        {
                            result = GetUnreadCountInternal();
                        }));
                        return result;
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.Log($"[MailPollingService] Ошибка Invoke: {ex.Message}");
                        // Fallback - пробуем без RefreshMailCount
                        return GetUnreadCountFromDescriptor();
                    }
                }

                // Fallback - без маршалирования (может вызвать ошибку)
                return GetUnreadCountFromDescriptor();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[MailPollingService] Ошибка получения количества непрочитанных", ex);
                return -1;
            }
        }

        /// <summary>
        /// Получить количество непрочитанных сообщений (внутренний метод, должен вызываться из UI потока)
        /// </summary>
        private long GetUnreadCountInternal()
        {
            try
            {
                // ВАЖНО: Сначала вызываем RefreshMailCount для принудительного обновления кэша!
                RefreshMailCount();

                // Способ 1: Через рефлексию MailView.CountMail (статический метод)
                if (_countMailMethod != null && _mailTypeInbox != null)
                {
                    // CountMail(MailType.Inbox, countRead: false, countUnread: true)
                    var result = _countMailMethod.Invoke(null, new object[] { _mailTypeInbox, false, true });
                    if (result != null)
                    {
                        long count = Convert.ToInt64(result);
                        DebugLogger.Log($"[MailPollingService] CountMail вернул: {count}");
                        return count;
                    }
                }

                // Способ 2: Через InboxDescriptor.UnreadCount (кэш уже обновлён)
                var unreadCount = GetUnreadCountFromDescriptor();
                if (unreadCount >= 0)
                {
                    DebugLogger.Log($"[MailPollingService] InboxDescriptor.UnreadCount: {unreadCount}");
                    return unreadCount;
                }

                // Способ 3: Fallback - свой SQL запрос
                return GetUnreadCountDirect();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[MailPollingService] Ошибка GetUnreadCountInternal", ex);
                return -1;
            }
        }

        /// <summary>
        /// Получить UnreadCount из MailNode.InboxDescriptor
        /// </summary>
        private long GetUnreadCountFromDescriptor()
        {
            try
            {
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (assembly.GetName().Name == "Intermech.Workflow.Client")
                    {
                        // Пробуем MailNode.InboxDescriptor (internal static)
                        var mailNodeType = assembly.GetType("Intermech.Workflow.Client.MailNode");

                        if (mailNodeType != null)
                        {
                            // Свойство internal static InboxDescriptor InboxDescriptor
                            var inboxDescProp = mailNodeType.GetProperty("InboxDescriptor",
                                BindingFlags.Static | BindingFlags.NonPublic);

                            if (inboxDescProp != null)
                            {
                                var inboxDesc = inboxDescProp.GetValue(null);

                                if (inboxDesc != null)
                                {
                                    // UnreadCount это public property
                                    var unreadCountProp = inboxDesc.GetType().GetProperty("UnreadCount",
                                        BindingFlags.Instance | BindingFlags.Public);

                                    if (unreadCountProp != null)
                                    {
                                        var value = unreadCountProp.GetValue(inboxDesc);
                                        if (value != null)
                                        {
                                            return Convert.ToInt64(value);
                                        }
                                    }
                                }
                            }

                            // Альтернатива: приватное поле _inboxDescriptor
                            var inboxDescField = mailNodeType.GetField("_inboxDescriptor",
                                BindingFlags.Static | BindingFlags.NonPublic);

                            if (inboxDescField != null)
                            {
                                var inboxDesc = inboxDescField.GetValue(null);
                                if (inboxDesc != null)
                                {
                                    var unreadCountProp = inboxDesc.GetType().GetProperty("UnreadCount",
                                        BindingFlags.Instance | BindingFlags.Public);
                                    if (unreadCountProp != null)
                                    {
                                        var value = unreadCountProp.GetValue(inboxDesc);
                                        if (value != null)
                                        {
                                            return Convert.ToInt64(value);
                                        }
                                    }
                                }
                            }
                        }

                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[MailPollingService] GetUnreadCountFromDescriptor: {ex.Message}");
            }
            return -1;
        }

        /// <summary>
        /// Прямой запрос к БД (fallback)
        /// </summary>
        private long GetUnreadCountDirect()
        {
            try
            {
                // Этот метод будет реализован если рефлексия не работает
                // Пока возвращаем -1 чтобы показать что метод не реализован
                DebugLogger.Log("[MailPollingService] GetUnreadCountDirect: не реализован, используем InboxDescriptor");
                return -1;
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[MailPollingService] Ошибка прямого запроса", ex);
                return -1;
            }
        }

        public void Dispose()
        {
            Stop();
        }

        /// <summary>
        /// Получить информацию о последних непрочитанных письмах
        /// </summary>
        private List<NotificationItem> GetRecentUnreadMails(int maxCount)
        {
            var result = new List<NotificationItem>();

            try
            {
                DebugLogger.Log($"[MailPollingService] Получение информации о {maxCount} последних письмах...");

                // Сначала пробуем через прямой запрос к БД (надёжнее)
                result = GetMailItemsViaDatabase(maxCount);

                if (result.Count == 0)
                {
                    DebugLogger.Log("[MailPollingService] Не удалось получить детали писем через БД");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[MailPollingService] Ошибка получения списка писем", ex);
            }

            return result;
        }

        /// <summary>
        /// Получить письма через прямой запрос к базе данных
        /// Запрашивает все типы объектов почты: Почтовое сообщение, Задача, Старт, Утверждение
        /// </summary>
        private List<NotificationItem> GetMailItemsViaDatabase(int maxCount)
        {
            var result = new List<NotificationItem>();

            try
            {
                using (var keeper = new SessionKeeper())
                {
                    var session = keeper.Session;
                    if (session == null)
                    {
                        DebugLogger.Log("[MailPollingService] Session = null");
                        return result;
                    }

                    long currentUserId = session.UserID;
                    DebugLogger.Log($"[MailPollingService] Текущий пользователь ID: {currentUserId}");

                    // Получаем ID атрибута "Получатель" для фильтрации
                    int recipientAttrId = MetaDataHelper.GetAttributeID(new Guid(MailGuids.ATTR_RECIPIENT));

                    // Запрашиваем все типы объектов почты
                    var allMailTypes = new[]
                    {
                        (MailGuids.MAIL_TYPE, "Почтовое сообщение"),
                        (MailGuids.TASK_TYPE, "Задача"),
                        (MailGuids.START_TYPE, "Старт"),
                        (MailGuids.APPROVAL_TYPE, "Утверждение")
                    };

                    DataTable dt = null;

                    foreach (var (typeGuid, typeName) in allMailTypes)
                    {
                        try
                        {
                            int typeId = MetaDataHelper.GetObjectTypeID(new Guid(typeGuid));
                            if (typeId <= 0)
                            {
                                DebugLogger.Log($"[MailPollingService] Тип '{typeName}' не найден");
                                continue;
                            }

                            DebugLogger.Log($"[MailPollingService] Запрос типа '{typeName}' (ID: {typeId})...");

                            var collection = session.GetObjectCollection(typeId);
                            if (collection == null) continue;

                            // Создаём условие: Получатель = текущий пользователь
                            var conditions = new ConditionStructure[]
                            {
                                new ConditionStructure(
                                    recipientAttrId,
                                    (RelationalOperators)2,    // Equals
                                    currentUserId,
                                    (LogicalOperators)0,
                                    0,
                                    false)
                            };

                            try
                            {
                                var queryParams = new DBRecordSetParams(conditions, null, null, null);
                                var typeDt = collection.Select(queryParams);

                                if (typeDt != null && typeDt.Rows.Count > 0)
                                {
                                    DebugLogger.Log($"[MailPollingService] '{typeName}': получено {typeDt.Rows.Count} записей");

                                    // Используем первую успешную таблицу
                                    if (dt == null)
                                    {
                                        dt = typeDt;
                                    }
                                    else
                                    {
                                        // Объединяем таблицы если структура совпадает
                                        try
                                        {
                                            foreach (DataRow row in typeDt.Rows)
                                            {
                                                dt.ImportRow(row);
                                            }
                                        }
                                        catch
                                        {
                                            // Если структура разная - используем первую таблицу
                                        }
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                DebugLogger.Log($"[MailPollingService] Ошибка запроса '{typeName}': {ex.Message}");
                            }
                        }
                        catch (Exception ex)
                        {
                            DebugLogger.Log($"[MailPollingService] Ошибка обработки типа '{typeName}': {ex.Message}");
                        }
                    }

                    if (dt == null || dt.Rows.Count == 0)
                    {
                        DebugLogger.Log("[MailPollingService] Нет данных ни по одному типу");
                        return result;
                    }

                    DebugLogger.Log($"[MailPollingService] Всего записей: {dt.Rows.Count}");

                    // Логируем структуру таблицы (только первые 5 колонок)
                    var colNames = dt.Columns.Cast<DataColumn>().Take(10).Select(c => c.ColumnName);
                    DebugLogger.Log($"[MailPollingService] Колонки (первые 10): {string.Join(", ", colNames)}");

                    // Определяем имена колонок (могут быть русские или системные)
                    string objectIdCol = FindColumn(dt, "Идентификатор версии объекта", "F_OBJECT_ID", "ObjectID", "ID");
                    string subjectCol = FindColumn(dt, "Тема сообщения", "Тема", "Subject");
                    string senderCol = FindColumn(dt, "Отправитель", "Sender", "От");
                    string dateCol = FindColumn(dt, "Начато", "Дата", "Date", "CreatedDate");
                    string processCol = FindColumn(dt, "Процесс", "Process");
                    string statusCol = FindColumn(dt, "Статус у получателя", "Статус", "Status");

                    DebugLogger.Log($"[MailPollingService] Найденные колонки: ID='{objectIdCol}', Subject='{subjectCol}', Process='{processCol}', Status='{statusCol}'");

                    if (string.IsNullOrEmpty(objectIdCol))
                    {
                        DebugLogger.Log("[MailPollingService] Колонка с ID объекта не найдена!");
                        // Показываем все колонки для отладки
                        foreach (DataColumn col in dt.Columns)
                        {
                            DebugLogger.Log($"[MailPollingService]   Колонка: '{col.ColumnName}' ({col.DataType.Name})");
                        }
                        return result;
                    }

                    // Сортируем по дате DESC (самые новые первые)
                    DataRow[] sortedRows;
                    if (!string.IsNullOrEmpty(dateCol) && dt.Columns.Contains(dateCol))
                    {
                        try
                        {
                            sortedRows = dt.Select("", $"[{dateCol}] DESC");
                            DebugLogger.Log($"[MailPollingService] Отсортировано по дате DESC");
                        }
                        catch
                        {
                            sortedRows = dt.Rows.Cast<DataRow>().ToArray();
                        }
                    }
                    else
                    {
                        sortedRows = dt.Rows.Cast<DataRow>().Reverse().ToArray();
                    }

                    // Обрабатываем отсортированные результаты
                    foreach (var row in sortedRows)
                    {
                        if (result.Count >= maxCount) break;

                        try
                        {
                            // Получаем ID объекта
                            long objectId = 0;
                            if (!string.IsNullOrEmpty(objectIdCol) && row[objectIdCol] != DBNull.Value)
                            {
                                objectId = Convert.ToInt64(row[objectIdCol]);
                            }

                            if (objectId <= 0) continue;

                            // Пропускаем уже показанные письма
                            if (_shownMailIds.Contains(objectId))
                            {
                                continue;
                            }

                            // Проверяем статус - показываем только непрочитанные
                            // Статус 0 или null обычно означает "непрочитано"
                            if (!string.IsNullOrEmpty(statusCol) && dt.Columns.Contains(statusCol))
                            {
                                var statusValue = row[statusCol];
                                if (statusValue != DBNull.Value)
                                {
                                    int status = 0;
                                    try { status = Convert.ToInt32(statusValue); } catch { }

                                    // Пропускаем прочитанные (статус != 0)
                                    if (status != 0)
                                    {
                                        continue;
                                    }
                                }
                            }

                            // Получаем тему напрямую из таблицы (быстрее чем GetObject)
                            string subject = "";
                            if (!string.IsNullOrEmpty(subjectCol) && dt.Columns.Contains(subjectCol) && row[subjectCol] != DBNull.Value)
                            {
                                subject = row[subjectCol].ToString();
                            }

                            // Получаем отправителя
                            string senderName = "";
                            if (!string.IsNullOrEmpty(senderCol) && dt.Columns.Contains(senderCol) && row[senderCol] != DBNull.Value)
                            {
                                var senderValue = row[senderCol];
                                // Может быть ID пользователя или имя
                                if (senderValue is long senderId)
                                {
                                    senderName = GetUserName(session, senderId);
                                }
                                else
                                {
                                    senderName = senderValue.ToString();
                                }
                            }

                            // Получаем дату
                            DateTime createdDate = DateTime.Now;
                            if (!string.IsNullOrEmpty(dateCol) && dt.Columns.Contains(dateCol) && row[dateCol] != DBNull.Value)
                            {
                                try { createdDate = Convert.ToDateTime(row[dateCol]); } catch { }
                            }

                            // Получаем название процесса (это и есть "тема" для пользователя)
                            string processName = "";
                            if (!string.IsNullOrEmpty(processCol) && dt.Columns.Contains(processCol) && row[processCol] != DBNull.Value)
                            {
                                processName = row[processCol].ToString();
                            }

                            // Формируем тело уведомления
                            string body = "";
                            if (!string.IsNullOrEmpty(processName))
                            {
                                body = processName;
                                if (!string.IsNullOrEmpty(senderName))
                                    body += $"\nОт: {senderName}";
                            }
                            else if (!string.IsNullOrEmpty(senderName))
                            {
                                body = $"От: {senderName}";
                            }

                            var item = new NotificationItem
                            {
                                ObjectId = objectId,
                                Subject = string.IsNullOrEmpty(subject) ? "Новое сообщение" : subject,
                                Body = body,
                                SenderName = senderName,
                                CreatedDate = createdDate
                            };

                            result.Add(item);

                            // Запоминаем ID чтобы не показывать повторно
                            _shownMailIds.Add(objectId);

                            // Очищаем кэш если слишком много записей
                            if (_shownMailIds.Count > MAX_SHOWN_IDS)
                            {
                                _shownMailIds.Clear();
                            }

                            DebugLogger.Log($"[MailPollingService] НОВОЕ письмо ID={objectId}: '{subject}' | Процесс: '{processName}' | От: '{senderName}'");
                        }
                        catch (Exception ex)
                        {
                            DebugLogger.Log($"[MailPollingService] Ошибка обработки строки: {ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[MailPollingService] Ошибка GetMailItemsViaDatabase", ex);
            }

            if (result.Count == 0)
            {
                DebugLogger.Log("[MailPollingService] Новых непрочитанных писем не найдено");
            }

            return result;
        }

        /// <summary>
        /// Найти колонку по одному из возможных имён
        /// </summary>
        private string FindColumn(DataTable dt, params string[] possibleNames)
        {
            foreach (var name in possibleNames)
            {
                if (dt.Columns.Contains(name))
                    return name;
            }
            return null;
        }

        /// <summary>
        /// Получить список писем через ID из кэша InboxDescriptor
        /// </summary>
        private List<NotificationItem> GetMailItemsViaRecentIds(IUserSession session, int maxCount)
        {
            var result = new List<NotificationItem>();

            try
            {
                // Пробуем получить ID последних писем через InboxDescriptor
                DebugLogger.Log("[MailPollingService] Пытаемся получить ID через InboxDescriptor...");

                // Этот метод пока не реализован полностью
                // TODO: Исследовать как получить список ID писем из InboxDescriptor
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[MailPollingService] GetMailItemsViaRecentIds ошибка: {ex.Message}");
            }

            return result;
        }

        /// <summary>
        /// Получить детали одного письма по ID объекта
        /// </summary>
        private NotificationItem GetMailItemDetails(IUserSession session, long objectId)
        {
            try
            {
                var mailObj = session.GetObject(objectId);
                if (mailObj == null) return null;

                // Читаем атрибуты письма
                var subjectAttr = mailObj.GetAttributeByGuid(new Guid(MailGuids.ATTR_SUBJECT));
                var senderAttr = mailObj.GetAttributeByGuid(new Guid(MailGuids.ATTR_SENDER));
                var dateAttr = mailObj.GetAttributeByGuid(new Guid(MailGuids.ATTR_DATE));

                string subject = subjectAttr?.AsString ?? "";
                long senderId = 0;
                if (senderAttr != null && senderAttr.Value != null)
                {
                    try { senderId = Convert.ToInt64(senderAttr.Value); } catch { }
                }
                DateTime createdDate = dateAttr?.AsDateTime ?? DateTime.Now;

                // Получаем имя отправителя
                string senderName = GetUserName(session, senderId);

                var item = new NotificationItem
                {
                    ObjectId = objectId,
                    Subject = string.IsNullOrEmpty(subject) ? "Новое сообщение" : subject,
                    SenderName = senderName,
                    CreatedDate = createdDate
                };

                DebugLogger.Log($"[MailPollingService] Письмо: '{subject}' от '{senderName}'");
                return item;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[MailPollingService] GetMailItemDetails ошибка: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Получить имя пользователя по ID
        /// </summary>
        private string GetUserName(IUserSession session, long userId)
        {
            if (userId <= 0) return "";

            try
            {
                var userObj = session.GetObject(userId);
                if (userObj != null)
                {
                    // Пробуем получить Caption
                    string name = userObj.Caption;
                    if (!string.IsNullOrEmpty(name))
                        return name;

                    // Пробуем атрибут наименования
                    var nameAttr = userObj.GetAttributeByGuid(
                        new Guid("cad00141-306c-11d8-b4e9-00304f19f545")); // ATTR_NAME
                    if (nameAttr != null)
                        return nameAttr.AsString ?? "";
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[MailPollingService] GetUserName ошибка: {ex.Message}");
            }

            return $"User #{userId}";
        }

        /// <summary>
        /// Исследование API (для отладки) - вызывается только при первом запуске
        /// </summary>
        private void ExploreMailApiOnce()
        {
            try
            {
                DebugLogger.Log("[API] === Исследование доступных методов IDBObjectCollection ===");

                using (var keeper = new SessionKeeper())
                {
                    var session = keeper.Session;
                    if (session == null) return;

                    int mailTypeId = MetaDataHelper.GetObjectTypeID(new Guid(MailGuids.MAIL_TYPE));
                    if (mailTypeId <= 0) return;

                    var collection = session.GetObjectCollection(mailTypeId);
                    if (collection == null) return;

                    var collType = collection.GetType();
                    DebugLogger.Log($"[API] Collection type: {collType.FullName}");

                    // Логируем методы
                    foreach (var method in collType.GetMethods(BindingFlags.Instance | BindingFlags.Public))
                    {
                        if (method.DeclaringType == collType || method.Name == "Select")
                        {
                            var pars = string.Join(", ", Array.ConvertAll(method.GetParameters(), p => $"{p.ParameterType.Name}"));
                            DebugLogger.Log($"[API]   {method.ReturnType.Name} {method.Name}({pars})");
                        }
                    }

                    // Проверяем конструкторы DBRecordSetParams
                    DebugLogger.Log("[API] === Конструкторы DBRecordSetParams ===");
                    foreach (var ctor in typeof(DBRecordSetParams).GetConstructors())
                    {
                        var pars = string.Join(", ", Array.ConvertAll(ctor.GetParameters(), p => $"{p.ParameterType.Name} {p.Name}"));
                        DebugLogger.Log($"[API]   ctor({pars})");
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[API] Ошибка исследования: {ex.Message}");
            }
        }

    }
}
