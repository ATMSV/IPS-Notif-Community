using System;
using System.Data;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Intermech.Interfaces;
using Intermech.Interfaces.Client;
using Intermech.Kernel.Search;
using IPS_Notif.Helpers;

namespace IPS_Notif.Services
{
    /// <summary>
    /// Упрощённый сервис polling для проверки почты.
    /// Отслеживает только изменение счётчика непрочитанных.
    /// </summary>
    public class MailPollingService : IDisposable
    {
        private System.Threading.Timer _timer;
        private long _lastUnreadCount = -1;
        private bool _isRunning;
        private int _intervalSeconds = 30; // 30 секунд по умолчанию
        private readonly object _lock = new object();

        // Рефлексия для MailView
        private Type _mailViewType;
        private Type _mailTypeEnum;
        private MethodInfo _countMailMethod;
        private object _mailTypeInbox;
        private bool _reflectionInitialized;

        // CheckMailService
        private object _checkMailService;
        private MethodInfo _countUnreadMailMethod;

        // UI контекст
        private Control _invokeControl;
        private SynchronizationContext _syncContext;

        /// <summary>
        /// Событие при обнаружении новой почты (количество новых)
        /// </summary>
        public event Action<int> OnNewMailDetected;

        /// <summary>
        /// Событие при изменении количества непрочитанных (старое, новое)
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
                _intervalSeconds = Math.Max(10, Math.Min(300, value));
                if (_isRunning)
                {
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
            DebugLogger.Log($"[MailPollingService] UI контекст инициализирован");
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

                // Проверяем UI контекст
                if (_invokeControl == null || _invokeControl.IsDisposed)
                {
                    DebugLogger.Log("[MailPollingService] ВНИМАНИЕ: UI контекст не инициализирован!");
                    _syncContext = SynchronizationContext.Current;
                    _invokeControl = new Control();
                    _invokeControl.CreateControl();
                }

                // Инициализируем рефлексию и исследуем API
                InitializeReflection();
                ExploreMailApi();

                // Первая проверка - получаем начальный счётчик
                _lastUnreadCount = GetUnreadCount();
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
            if (!_isRunning) return;

            try
            {
                _timer?.Dispose();
                _timer = null;
                _isRunning = false;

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
        /// Callback таймера
        /// </summary>
        private void TimerCallback(object state)
        {
            lock (_lock)
            {
                try
                {
                    long currentCount = GetUnreadCount();

                    // Игнорируем ошибки (-1)
                    if (currentCount < 0) return;

                    if (currentCount != _lastUnreadCount)
                    {
                        long oldCount = _lastUnreadCount;
                        _lastUnreadCount = currentCount;

                        DebugLogger.Log($"[MailPollingService] Изменение: {oldCount} -> {currentCount}");

                        // Уведомляем об изменении
                        OnUnreadCountChanged?.Invoke(oldCount, currentCount);

                        // Если стало больше - есть новая почта
                        if (currentCount > oldCount && oldCount >= 0)
                        {
                            int newMessages = (int)(currentCount - oldCount);
                            DebugLogger.Log($"[MailPollingService] Новых сообщений: {newMessages}");
                            OnNewMailDetected?.Invoke(newMessages);
                        }
                    }
                }
                catch (Exception ex)
                {
                    DebugLogger.LogError("[MailPollingService] Ошибка проверки", ex);
                }
            }
        }

        /// <summary>
        /// Инициализация рефлексии
        /// </summary>
        private void InitializeReflection()
        {
            if (_reflectionInitialized) return;

            try
            {
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (assembly.GetName().Name == "Intermech.Workflow.Client")
                    {
                        DebugLogger.Log("[MailPollingService] Сборка Intermech.Workflow.Client найдена");

                        // MailType enum
                        _mailTypeEnum = assembly.GetType("Intermech.Workflow.Client.MailType");
                        if (_mailTypeEnum == null)
                        {
                            var mailBoxNodeType = assembly.GetType("Intermech.Workflow.Client.MailBoxNode");
                            if (mailBoxNodeType != null)
                            {
                                var mailTypeProp = mailBoxNodeType.GetProperty("MailType");
                                _mailTypeEnum = mailTypeProp?.PropertyType;
                            }
                        }

                        if (_mailTypeEnum != null && _mailTypeEnum.IsEnum)
                        {
                            var names = Enum.GetNames(_mailTypeEnum);
                            var values = Enum.GetValues(_mailTypeEnum);

                            for (int i = 0; i < names.Length; i++)
                            {
                                if (names[i].ToLower().Contains("inbox") || names[i].ToLower() == "in")
                                {
                                    _mailTypeInbox = values.GetValue(i);
                                    break;
                                }
                            }
                            if (_mailTypeInbox == null && values.Length > 0)
                                _mailTypeInbox = values.GetValue(0);
                        }

                        // MailView
                        _mailViewType = assembly.GetType("Intermech.Workflow.Client.MailView");

                        if (_mailViewType != null && _mailTypeEnum != null)
                        {
                            _countMailMethod = _mailViewType.GetMethod("CountMail",
                                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
                                null,
                                new Type[] { _mailTypeEnum, typeof(bool), typeof(bool) },
                                null);
                        }

                        // CheckMailService
                        var checkMailServiceType = assembly.GetType("Intermech.Workflow.Client.CheckMailService");
                        var iCheckMailServiceType = assembly.GetType("Intermech.Workflow.Client.ICheckMailService");
                        TryInitializeCheckMailService(iCheckMailServiceType, checkMailServiceType);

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
        /// Попытка инициализации CheckMailService
        /// </summary>
        private void TryInitializeCheckMailService(Type interfaceType, Type implementationType)
        {
            try
            {
                // Через ServiceProvider
                var serviceProvider = ServiceProviderManager.ServiceProvider;
                if (serviceProvider != null && interfaceType != null)
                {
                    _checkMailService = serviceProvider.GetService(interfaceType);
                    if (_checkMailService != null)
                    {
                        DebugLogger.Log("[MailPollingService] CheckMailService получен через ServiceProvider");
                    }
                }

                // Через синглтон
                if (_checkMailService == null && implementationType != null)
                {
                    var instanceProp = implementationType.GetProperty("Instance",
                        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                    if (instanceProp != null)
                    {
                        _checkMailService = instanceProp.GetValue(null);
                    }
                }

                // Получаем метод CountUnreadMail
                if (_checkMailService != null)
                {
                    _countUnreadMailMethod = _checkMailService.GetType().GetMethod("CountUnreadMail",
                        BindingFlags.Instance | BindingFlags.Public);

                    if (_countUnreadMailMethod != null)
                    {
                        DebugLogger.Log("[MailPollingService] Метод CountUnreadMail найден");
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[MailPollingService] Ошибка CheckMailService", ex);
            }
        }

        /// <summary>
        /// Обновить кэш счётчика через CheckMailService
        /// </summary>
        private void RefreshMailCount()
        {
            try
            {
                if (_checkMailService != null && _countUnreadMailMethod != null)
                {
                    var parameters = _countUnreadMailMethod.GetParameters();
                    if (parameters.Length == 1 && parameters[0].ParameterType == typeof(bool))
                    {
                        _countUnreadMailMethod.Invoke(_checkMailService, new object[] { false });
                    }
                    else if (parameters.Length == 0)
                    {
                        _countUnreadMailMethod.Invoke(_checkMailService, null);
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[MailPollingService] RefreshMailCount: {ex.Message}");
            }
        }

        /// <summary>
        /// Получить количество непрочитанных (с маршалированием в UI)
        /// </summary>
        private long GetUnreadCount()
        {
            try
            {
                if (_invokeControl != null && _invokeControl.IsHandleCreated && !_invokeControl.InvokeRequired)
                {
                    return GetUnreadCountInternal();
                }

                if (_invokeControl != null && _invokeControl.IsHandleCreated)
                {
                    long result = -1;
                    _invokeControl.Invoke(new Action(() => { result = GetUnreadCountInternal(); }));
                    return result;
                }

                return GetUnreadCountFromDescriptor();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[MailPollingService] GetUnreadCount: {ex.Message}");
                return -1;
            }
        }

        /// <summary>
        /// Внутренний метод получения счётчика (из UI потока)
        /// </summary>
        private long GetUnreadCountInternal()
        {
            try
            {
                RefreshMailCount();

                // Способ 1: MailView.CountMail
                if (_countMailMethod != null && _mailTypeInbox != null)
                {
                    var result = _countMailMethod.Invoke(null, new object[] { _mailTypeInbox, false, true });
                    if (result != null)
                    {
                        return Convert.ToInt64(result);
                    }
                }

                // Способ 2: InboxDescriptor.UnreadCount
                return GetUnreadCountFromDescriptor();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[MailPollingService] GetUnreadCountInternal: {ex.Message}");
                return -1;
            }
        }

        /// <summary>
        /// Получить счётчик из InboxDescriptor
        /// </summary>
        private long GetUnreadCountFromDescriptor()
        {
            try
            {
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (assembly.GetName().Name == "Intermech.Workflow.Client")
                    {
                        var mailNodeType = assembly.GetType("Intermech.Workflow.Client.MailNode");
                        if (mailNodeType != null)
                        {
                            var inboxDescProp = mailNodeType.GetProperty("InboxDescriptor",
                                BindingFlags.Static | BindingFlags.NonPublic);

                            if (inboxDescProp != null)
                            {
                                var inboxDesc = inboxDescProp.GetValue(null);
                                if (inboxDesc != null)
                                {
                                    var unreadCountProp = inboxDesc.GetType().GetProperty("UnreadCount",
                                        BindingFlags.Instance | BindingFlags.Public);
                                    if (unreadCountProp != null)
                                    {
                                        var value = unreadCountProp.GetValue(inboxDesc);
                                        if (value != null) return Convert.ToInt64(value);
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
        /// Исследование API для поиска способа получения деталей письма
        /// </summary>
        private void ExploreMailApi()
        {
            try
            {
                DebugLogger.Log("=== ИССЛЕДОВАНИЕ MAIL API ===");

                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (assembly.GetName().Name == "Intermech.Workflow.Client")
                    {
                        // 1. MailView - проверяем get_Caption и другие методы
                        ExploreMailView(assembly);

                        // 2. CheckMailService - события и методы
                        ExploreCheckMailService(assembly);

                        // 3. InboxDescriptor - может содержать список писем
                        ExploreInboxDescriptor(assembly);

                        // 4. MailNode - основной класс для работы с почтой
                        ExploreMailNode(assembly);

                        // 5. MailBoxes - коллекция почтовых ящиков (может содержать письма)
                        ExploreMailBoxes(assembly);

                        // 6. IDescriptor - базовый интерфейс дескрипторов
                        ExploreIDescriptor(assembly);

                        // 7. CategoryID - запрос писем через БД по категории
                        ExploreCategoryQuery();

                        // 8. MailView UI - исследование UI компонентов
                        ExploreMailViewUI(assembly);

                        break;
                    }
                }

                DebugLogger.Log("=== КОНЕЦ ИССЛЕДОВАНИЯ ===");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[ExploreMailApi]", ex);
            }
        }

        private void ExploreMailView(Assembly assembly)
        {
            var mailViewType = assembly.GetType("Intermech.Workflow.Client.MailView");
            if (mailViewType == null) return;

            DebugLogger.Log("[MailView] === Исследование MailView ===");

            // Все методы
            var methods = mailViewType.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (var m in methods)
            {
                if (m.DeclaringType == mailViewType)
                {
                    var pars = string.Join(", ", Array.ConvertAll(m.GetParameters(), p => $"{p.ParameterType.Name} {p.Name}"));
                    var staticMod = m.IsStatic ? "static " : "";
                    DebugLogger.Log($"[MailView]   {staticMod}{m.ReturnType.Name} {m.Name}({pars})");
                }
            }

            // Свойства
            var props = mailViewType.GetProperties(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (var p in props)
            {
                if (p.DeclaringType == mailViewType)
                {
                    DebugLogger.Log($"[MailView]   property {p.PropertyType.Name} {p.Name}");
                }
            }

            // Пробуем получить Caption если есть статический экземпляр
            try
            {
                var instanceProp = mailViewType.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (instanceProp != null)
                {
                    var instance = instanceProp.GetValue(null);
                    if (instance != null)
                    {
                        var captionProp = mailViewType.GetProperty("Caption");
                        if (captionProp != null)
                        {
                            var caption = captionProp.GetValue(instance);
                            DebugLogger.Log($"[MailView]   >>> Caption = '{caption}'");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[MailView]   Caption error: {ex.Message}");
            }
        }

        private void ExploreCheckMailService(Assembly assembly)
        {
            var serviceType = assembly.GetType("Intermech.Workflow.Client.CheckMailService");
            if (serviceType == null) return;

            DebugLogger.Log("[CheckMailService] === Исследование CheckMailService ===");

            // Методы
            var methods = serviceType.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (var m in methods)
            {
                if (m.DeclaringType == serviceType)
                {
                    var pars = string.Join(", ", Array.ConvertAll(m.GetParameters(), p => $"{p.ParameterType.Name} {p.Name}"));
                    DebugLogger.Log($"[CheckMailService]   {m.ReturnType.Name} {m.Name}({pars})");
                }
            }

            // События
            var events = serviceType.GetEvents(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (var e in events)
            {
                DebugLogger.Log($"[CheckMailService]   event {e.EventHandlerType?.Name} {e.Name}");
            }

            // Свойства
            var props = serviceType.GetProperties(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (var p in props)
            {
                if (p.DeclaringType == serviceType)
                {
                    DebugLogger.Log($"[CheckMailService]   property {p.PropertyType.Name} {p.Name}");
                }
            }

            // Пробуем подписаться на события если есть экземпляр
            if (_checkMailService != null)
            {
                foreach (var e in events)
                {
                    DebugLogger.Log($"[CheckMailService]   >>> Событие доступно: {e.Name}");
                }
            }
        }

        private void ExploreInboxDescriptor(Assembly assembly)
        {
            var descType = assembly.GetType("Intermech.Workflow.Client.InboxDescriptor");
            if (descType == null) return;

            DebugLogger.Log("[InboxDescriptor] === Исследование InboxDescriptor ===");

            // Свойства - могут содержать список писем
            var props = descType.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (var p in props)
            {
                DebugLogger.Log($"[InboxDescriptor]   property {p.PropertyType.Name} {p.Name}");
            }

            // Методы
            var methods = descType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (var m in methods)
            {
                if (m.DeclaringType == descType)
                {
                    var pars = string.Join(", ", Array.ConvertAll(m.GetParameters(), p => $"{p.ParameterType.Name} {p.Name}"));
                    DebugLogger.Log($"[InboxDescriptor]   {m.ReturnType.Name} {m.Name}({pars})");
                }
            }

            // Пробуем получить реальный InboxDescriptor и его данные
            try
            {
                var mailNodeType = assembly.GetType("Intermech.Workflow.Client.MailNode");
                if (mailNodeType != null)
                {
                    var inboxDescProp = mailNodeType.GetProperty("InboxDescriptor",
                        BindingFlags.Static | BindingFlags.NonPublic);
                    if (inboxDescProp != null)
                    {
                        var inboxDesc = inboxDescProp.GetValue(null);
                        if (inboxDesc != null)
                        {
                            DebugLogger.Log("[InboxDescriptor]   >>> Экземпляр получен!");

                            // Читаем все свойства
                            foreach (var p in props)
                            {
                                try
                                {
                                    var val = p.GetValue(inboxDesc);
                                    string valStr = val?.ToString() ?? "null";
                                    if (valStr.Length > 100) valStr = valStr.Substring(0, 100) + "...";
                                    DebugLogger.Log($"[InboxDescriptor]   >>> {p.Name} = {valStr}");
                                }
                                catch { }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[InboxDescriptor]   Error: {ex.Message}");
            }
        }

        private void ExploreMailNode(Assembly assembly)
        {
            var nodeType = assembly.GetType("Intermech.Workflow.Client.MailNode");
            if (nodeType == null) return;

            DebugLogger.Log("[MailNode] === Исследование MailNode ===");

            // Статические поля и свойства - могут содержать текущее состояние
            var staticProps = nodeType.GetProperties(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (var p in staticProps)
            {
                DebugLogger.Log($"[MailNode]   static property {p.PropertyType.Name} {p.Name}");
            }

            var staticFields = nodeType.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (var f in staticFields)
            {
                DebugLogger.Log($"[MailNode]   static field {f.FieldType.Name} {f.Name}");
            }

            // События
            var events = nodeType.GetEvents(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (var e in events)
            {
                var staticMod = e.AddMethod?.IsStatic == true ? "static " : "";
                DebugLogger.Log($"[MailNode]   {staticMod}event {e.EventHandlerType?.Name} {e.Name}");
            }

            // Методы
            var methods = nodeType.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (var m in methods)
            {
                if (m.DeclaringType == nodeType && (m.IsStatic || m.Name.Contains("Mail") || m.Name.Contains("Inbox")))
                {
                    var pars = string.Join(", ", Array.ConvertAll(m.GetParameters(), p => $"{p.ParameterType.Name} {p.Name}"));
                    var staticMod = m.IsStatic ? "static " : "";
                    DebugLogger.Log($"[MailNode]   {staticMod}{m.ReturnType.Name} {m.Name}({pars})");
                }
            }
        }

        /// <summary>
        /// Исследование MailBoxes - коллекция почтовых ящиков
        /// </summary>
        private void ExploreMailBoxes(Assembly assembly)
        {
            try
            {
                DebugLogger.Log("[MailBoxes] === Исследование MailBoxes ===");

                var mailNodeType = assembly.GetType("Intermech.Workflow.Client.MailNode");
                if (mailNodeType == null)
                {
                    DebugLogger.Log("[MailBoxes] MailNode не найден");
                    return;
                }

                // Получаем MailBoxes
                var mailBoxesProp = mailNodeType.GetProperty("MailBoxes",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

                if (mailBoxesProp == null)
                {
                    DebugLogger.Log("[MailBoxes] Свойство MailBoxes не найдено");
                    return;
                }

                var mailBoxes = mailBoxesProp.GetValue(null);
                if (mailBoxes == null)
                {
                    DebugLogger.Log("[MailBoxes] MailBoxes = null");
                    return;
                }

                var collectionType = mailBoxes.GetType();
                DebugLogger.Log($"[MailBoxes] Тип коллекции: {collectionType.FullName}");

                // Исследуем тип DescriptorCollection
                DebugLogger.Log("[MailBoxes] --- Методы DescriptorCollection ---");
                var methods = collectionType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                foreach (var m in methods)
                {
                    if (m.DeclaringType == collectionType || m.Name.Contains("Get") || m.Name.Contains("Item") || m.Name.Contains("Count"))
                    {
                        var pars = string.Join(", ", Array.ConvertAll(m.GetParameters(), p => $"{p.ParameterType.Name} {p.Name}"));
                        DebugLogger.Log($"[MailBoxes]   {m.ReturnType.Name} {m.Name}({pars})");
                    }
                }

                // Свойства
                DebugLogger.Log("[MailBoxes] --- Свойства DescriptorCollection ---");
                var props = collectionType.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                foreach (var p in props)
                {
                    DebugLogger.Log($"[MailBoxes]   {p.PropertyType.Name} {p.Name}");
                }

                // Пробуем получить Count
                var countProp = collectionType.GetProperty("Count");
                if (countProp != null)
                {
                    var count = countProp.GetValue(mailBoxes);
                    DebugLogger.Log($"[MailBoxes] >>> Count = {count}");
                }

                // Пробуем перебрать как IEnumerable
                if (mailBoxes is System.Collections.IEnumerable enumerable)
                {
                    DebugLogger.Log("[MailBoxes] >>> Коллекция IEnumerable, перебираем элементы:");
                    int index = 0;
                    foreach (var item in enumerable)
                    {
                        if (item == null)
                        {
                            DebugLogger.Log($"[MailBoxes]   [{index}] = null");
                        }
                        else
                        {
                            var itemType = item.GetType();
                            DebugLogger.Log($"[MailBoxes]   [{index}] Тип: {itemType.Name}");

                            // Исследуем элемент
                            ExploreMailBoxItem(item, itemType, index);
                        }
                        index++;
                        if (index > 10) // Ограничиваем вывод
                        {
                            DebugLogger.Log($"[MailBoxes]   ... и ещё {((System.Collections.ICollection)mailBoxes).Count - index} элементов");
                            break;
                        }
                    }
                }

                // Ищем методы для получения писем
                DebugLogger.Log("[MailBoxes] --- Поиск методов для получения писем ---");
                var allMethods = collectionType.GetMethods(BindingFlags.Instance | BindingFlags.Public);
                foreach (var m in allMethods)
                {
                    if (m.ReturnType.Name.Contains("Collection") ||
                        m.ReturnType.Name.Contains("List") ||
                        m.ReturnType.Name.Contains("Mail") ||
                        m.Name.Contains("Mail") ||
                        m.Name.Contains("Message"))
                    {
                        var pars = string.Join(", ", Array.ConvertAll(m.GetParameters(), p => $"{p.ParameterType.Name} {p.Name}"));
                        DebugLogger.Log($"[MailBoxes]   {m.ReturnType.Name} {m.Name}({pars})");
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[MailBoxes]", ex);
            }
        }

        /// <summary>
        /// Исследование элемента MailBox
        /// </summary>
        private void ExploreMailBoxItem(object item, Type itemType, int index)
        {
            try
            {
                // Свойства элемента
                var props = itemType.GetProperties(BindingFlags.Instance | BindingFlags.Public);
                foreach (var p in props)
                {
                    try
                    {
                        var val = p.GetValue(item);
                        string valStr = val?.ToString() ?? "null";
                        if (valStr.Length > 50) valStr = valStr.Substring(0, 50) + "...";
                        DebugLogger.Log($"[MailBoxes]     {p.Name} = {valStr}");
                    }
                    catch { }
                }

                // Методы которые могут возвращать письма
                var methods = itemType.GetMethods(BindingFlags.Instance | BindingFlags.Public);
                foreach (var m in methods)
                {
                    if (m.DeclaringType == itemType &&
                        (m.Name.Contains("Get") || m.Name.Contains("Mail") || m.Name.Contains("Message") || m.Name.Contains("Items")))
                    {
                        var pars = string.Join(", ", Array.ConvertAll(m.GetParameters(), p => $"{p.ParameterType.Name} {p.Name}"));
                        DebugLogger.Log($"[MailBoxes]     method: {m.ReturnType.Name} {m.Name}({pars})");
                    }
                }

                // Если это InboxDescriptor - пробуем найти связанные данные
                if (itemType.Name == "InboxDescriptor" || itemType.Name.Contains("Descriptor"))
                {
                    // Ищем поля которые могут содержать коллекции
                    var fields = itemType.GetFields(BindingFlags.Instance | BindingFlags.NonPublic);
                    foreach (var f in fields)
                    {
                        if (f.FieldType.Name.Contains("Collection") ||
                            f.FieldType.Name.Contains("List") ||
                            f.FieldType.Name.Contains("Dictionary"))
                        {
                            DebugLogger.Log($"[MailBoxes]     field: {f.FieldType.Name} {f.Name}");

                            // Пробуем получить значение
                            try
                            {
                                var fieldVal = f.GetValue(item);
                                if (fieldVal is System.Collections.ICollection coll)
                                {
                                    DebugLogger.Log($"[MailBoxes]       >>> {f.Name}.Count = {coll.Count}");
                                }
                            }
                            catch { }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[MailBoxes]     Error: {ex.Message}");
            }
        }

        /// <summary>
        /// Исследование IDescriptor - базовый интерфейс дескрипторов
        /// </summary>
        private void ExploreIDescriptor(Assembly assembly)
        {
            try
            {
                DebugLogger.Log("[IDescriptor] === Исследование IDescriptor ===");

                // Ищем интерфейс IDescriptor в Navigator
                Type iDescriptorType = null;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (asm.GetName().Name == "Intermech.Navigator")
                    {
                        iDescriptorType = asm.GetType("Intermech.Navigator.IDescriptor");
                        break;
                    }
                }

                if (iDescriptorType == null)
                {
                    // Пробуем найти через InboxDescriptor
                    var inboxDescType = assembly.GetType("Intermech.Workflow.Client.InboxDescriptor");
                    if (inboxDescType != null)
                    {
                        var interfaces = inboxDescType.GetInterfaces();
                        foreach (var iface in interfaces)
                        {
                            DebugLogger.Log($"[IDescriptor] InboxDescriptor implements: {iface.FullName}");
                            if (iface.Name == "IDescriptor" || iface.Name.Contains("Descriptor"))
                            {
                                iDescriptorType = iface;
                            }
                        }
                    }
                }

                if (iDescriptorType != null)
                {
                    DebugLogger.Log($"[IDescriptor] Тип найден: {iDescriptorType.FullName}");

                    // Методы интерфейса
                    var methods = iDescriptorType.GetMethods();
                    foreach (var m in methods)
                    {
                        var pars = string.Join(", ", Array.ConvertAll(m.GetParameters(), p => $"{p.ParameterType.Name} {p.Name}"));
                        DebugLogger.Log($"[IDescriptor]   {m.ReturnType.Name} {m.Name}({pars})");
                    }

                    // Свойства интерфейса
                    var props = iDescriptorType.GetProperties();
                    foreach (var p in props)
                    {
                        DebugLogger.Log($"[IDescriptor]   property {p.PropertyType.Name} {p.Name}");
                    }
                }

                // Исследуем базовый класс InboxDescriptor
                var inboxType = assembly.GetType("Intermech.Workflow.Client.InboxDescriptor");
                if (inboxType != null)
                {
                    DebugLogger.Log("[IDescriptor] --- Базовые классы InboxDescriptor ---");
                    var baseType = inboxType.BaseType;
                    while (baseType != null && baseType != typeof(object))
                    {
                        DebugLogger.Log($"[IDescriptor]   Base: {baseType.FullName}");

                        // Методы базового класса
                        var baseMethods = baseType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                        foreach (var m in baseMethods)
                        {
                            if (m.Name.Contains("Get") || m.Name.Contains("Load") || m.Name.Contains("Items") || m.Name.Contains("Child"))
                            {
                                var pars = string.Join(", ", Array.ConvertAll(m.GetParameters(), p => $"{p.ParameterType.Name} {p.Name}"));
                                DebugLogger.Log($"[IDescriptor]     {m.ReturnType.Name} {m.Name}({pars})");
                            }
                        }

                        baseType = baseType.BaseType;
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IDescriptor]", ex);
            }
        }

        /// <summary>
        /// Исследование запроса писем через CategoryID
        /// </summary>
        private void ExploreCategoryQuery()
        {
            try
            {
                DebugLogger.Log("[CategoryQuery] === Запрос писем по CategoryID ===");

                using (var keeper = new SessionKeeper())
                {
                    var session = keeper.Session;
                    if (session == null)
                    {
                        DebugLogger.Log("[CategoryQuery] Session = null");
                        return;
                    }

                    // CategoryID для входящих = 1075
                    int inboxCategoryId = 1075;

                    DebugLogger.Log($"[CategoryQuery] Пробуем получить объекты по CategoryID = {inboxCategoryId}");

                    // Способ 1: GetObjectCollection по категории
                    try
                    {
                        var collection = session.GetObjectCollection(inboxCategoryId);
                        if (collection != null)
                        {
                            DebugLogger.Log($"[CategoryQuery] GetObjectCollection({inboxCategoryId}) вернул коллекцию");

                            // Пробуем Select без параметров
                            try
                            {
                                var dt = collection.Select(new Intermech.Kernel.Search.DBRecordSetParams(null, null, null, null));
                                if (dt != null)
                                {
                                    DebugLogger.Log($"[CategoryQuery] Select вернул {dt.Rows.Count} записей");

                                    // Показываем структуру таблицы
                                    if (dt.Columns.Count > 0)
                                    {
                                        var cols = new System.Text.StringBuilder();
                                        foreach (System.Data.DataColumn col in dt.Columns)
                                        {
                                            if (cols.Length > 0) cols.Append(", ");
                                            cols.Append(col.ColumnName);
                                        }
                                        DebugLogger.Log($"[CategoryQuery] Колонки: {cols}");
                                    }

                                    // Показываем первые 3 записи
                                    for (int i = 0; i < Math.Min(3, dt.Rows.Count); i++)
                                    {
                                        var row = dt.Rows[i];
                                        var vals = new System.Text.StringBuilder();
                                        for (int j = 0; j < Math.Min(5, dt.Columns.Count); j++)
                                        {
                                            if (vals.Length > 0) vals.Append(" | ");
                                            var val = row[j]?.ToString() ?? "null";
                                            if (val.Length > 30) val = val.Substring(0, 30) + "...";
                                            vals.Append($"{dt.Columns[j].ColumnName}={val}");
                                        }
                                        DebugLogger.Log($"[CategoryQuery]   [{i}] {vals}");
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                DebugLogger.Log($"[CategoryQuery] Select error: {ex.Message}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.Log($"[CategoryQuery] GetObjectCollection error: {ex.Message}");
                    }

                    // Способ 2: Ищем метод для получения писем по категории
                    DebugLogger.Log("[CategoryQuery] --- Исследование IUserSession ---");
                    var sessionType = session.GetType();
                    var sessionMethods = sessionType.GetMethods(BindingFlags.Instance | BindingFlags.Public);
                    foreach (var m in sessionMethods)
                    {
                        if (m.Name.Contains("Mail") || m.Name.Contains("Category") || m.Name.Contains("Inbox"))
                        {
                            var pars = string.Join(", ", Array.ConvertAll(m.GetParameters(), p => $"{p.ParameterType.Name} {p.Name}"));
                            DebugLogger.Log($"[CategoryQuery]   {m.ReturnType.Name} {m.Name}({pars})");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[CategoryQuery]", ex);
            }
        }

        /// <summary>
        /// Исследование MailView UI компонентов
        /// </summary>
        private void ExploreMailViewUI(Assembly assembly)
        {
            try
            {
                DebugLogger.Log("[MailViewUI] === Исследование MailView UI ===");

                var mailViewType = assembly.GetType("Intermech.Workflow.Client.MailView");
                if (mailViewType == null)
                {
                    DebugLogger.Log("[MailViewUI] MailView не найден");
                    return;
                }

                // Ищем приватные поля - там могут быть UI контролы
                DebugLogger.Log("[MailViewUI] --- Приватные поля MailView ---");
                var fields = mailViewType.GetFields(BindingFlags.Instance | BindingFlags.NonPublic);
                foreach (var f in fields)
                {
                    string typeName = f.FieldType.Name;
                    // Ищем контролы, гриды, списки
                    if (typeName.Contains("Grid") || typeName.Contains("List") ||
                        typeName.Contains("View") || typeName.Contains("Control") ||
                        typeName.Contains("Tree") || typeName.Contains("Data") ||
                        typeName.Contains("Collection") || typeName.Contains("Binding"))
                    {
                        DebugLogger.Log($"[MailViewUI]   {f.FieldType.Name} {f.Name}");
                    }
                }

                // Ищем свойства с коллекциями
                DebugLogger.Log("[MailViewUI] --- Свойства MailView (все) ---");
                var props = mailViewType.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                foreach (var p in props)
                {
                    DebugLogger.Log($"[MailViewUI]   {p.PropertyType.Name} {p.Name}");
                }

                // Ищем типы связанные с отображением писем
                DebugLogger.Log("[MailViewUI] --- Типы связанные с Mail в сборке ---");
                foreach (var type in assembly.GetTypes())
                {
                    if ((type.Name.Contains("Mail") || type.Name.Contains("Inbox")) &&
                        (type.Name.Contains("Item") || type.Name.Contains("Node") ||
                         type.Name.Contains("Data") || type.Name.Contains("Model") ||
                         type.Name.Contains("View") || type.Name.Contains("List")))
                    {
                        DebugLogger.Log($"[MailViewUI]   Тип: {type.Name}");

                        // Для интересных типов показываем свойства
                        if (type.Name.Contains("Item") || type.Name.Contains("Data") || type.Name.Contains("Model"))
                        {
                            var typeProps = type.GetProperties(BindingFlags.Instance | BindingFlags.Public);
                            foreach (var p in typeProps)
                            {
                                DebugLogger.Log($"[MailViewUI]     {p.PropertyType.Name} {p.Name}");
                            }
                        }
                    }
                }

                // Ищем MailBoxNode - узел дерева почты
                var mailBoxNodeType = assembly.GetType("Intermech.Workflow.Client.MailBoxNode");
                if (mailBoxNodeType != null)
                {
                    DebugLogger.Log("[MailViewUI] --- MailBoxNode (узел дерева) ---");

                    // Методы для получения дочерних элементов
                    var methods = mailBoxNodeType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    foreach (var m in methods)
                    {
                        if (m.Name.Contains("Get") || m.Name.Contains("Child") ||
                            m.Name.Contains("Load") || m.Name.Contains("Items") ||
                            m.Name.Contains("Nodes") || m.Name.Contains("Data"))
                        {
                            var pars = string.Join(", ", Array.ConvertAll(m.GetParameters(), p => $"{p.ParameterType.Name} {p.Name}"));
                            DebugLogger.Log($"[MailViewUI]   {m.ReturnType.Name} {m.Name}({pars})");
                        }
                    }

                    // Свойства
                    var nodeProps = mailBoxNodeType.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    foreach (var p in nodeProps)
                    {
                        DebugLogger.Log($"[MailViewUI]   property {p.PropertyType.Name} {p.Name}");
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[MailViewUI]", ex);
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
