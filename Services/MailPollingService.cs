using System;
using System.Data;
using System.Linq;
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

                        // 9. InboxNode и INodeQuery - получение списка писем
                        ExploreInboxNodeAndQuery(assembly);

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

        /// <summary>
        /// Исследование InboxNode и INodeQuery для получения списка писем
        /// </summary>
        private void ExploreInboxNodeAndQuery(Assembly assembly)
        {
            try
            {
                DebugLogger.Log("[InboxNode] === Исследование InboxNode и INodeQuery ===");

                // 1. Находим тип InboxNode
                var inboxNodeType = assembly.GetType("Intermech.Workflow.Client.InboxNode");
                if (inboxNodeType == null)
                {
                    DebugLogger.Log("[InboxNode] Тип InboxNode не найден");
                    return;
                }

                DebugLogger.Log($"[InboxNode] Тип найден: {inboxNodeType.FullName}");

                // Методы InboxNode
                DebugLogger.Log("[InboxNode] --- Методы InboxNode ---");
                var methods = inboxNodeType.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                foreach (var m in methods)
                {
                    if (m.DeclaringType == inboxNodeType)
                    {
                        var pars = string.Join(", ", Array.ConvertAll(m.GetParameters(), p => $"{p.ParameterType.Name} {p.Name}"));
                        var staticMod = m.IsStatic ? "static " : "";
                        DebugLogger.Log($"[InboxNode]   {staticMod}{m.ReturnType.Name} {m.Name}({pars})");
                    }
                }

                // Свойства InboxNode
                DebugLogger.Log("[InboxNode] --- Свойства InboxNode ---");
                var props = inboxNodeType.GetProperties(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                foreach (var p in props)
                {
                    if (p.DeclaringType == inboxNodeType)
                    {
                        var staticMod = p.GetMethod?.IsStatic == true ? "static " : "";
                        DebugLogger.Log($"[InboxNode]   {staticMod}{p.PropertyType.Name} {p.Name}");
                    }
                }

                // 2. Пробуем получить экземпляр InboxNode
                object inboxNode = null;

                // Способ 1: Статическое свойство Instance
                var instanceProp = inboxNodeType.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (instanceProp != null)
                {
                    inboxNode = instanceProp.GetValue(null);
                    DebugLogger.Log($"[InboxNode] Instance получен через свойство: {inboxNode != null}");
                }

                // Способ 2: Через MailNode
                if (inboxNode == null)
                {
                    var mailNodeType = assembly.GetType("Intermech.Workflow.Client.MailNode");
                    if (mailNodeType != null)
                    {
                        // Ищем статический метод или свойство для получения InboxNode
                        var inboxProp = mailNodeType.GetProperty("Inbox", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                        if (inboxProp != null)
                        {
                            inboxNode = inboxProp.GetValue(null);
                            DebugLogger.Log($"[InboxNode] Получен через MailNode.Inbox: {inboxNode != null}");
                        }
                    }
                }

                // Способ 3: Создать экземпляр через конструктор
                if (inboxNode == null)
                {
                    var constructors = inboxNodeType.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    foreach (var ctor in constructors)
                    {
                        var ctorParams = ctor.GetParameters();
                        DebugLogger.Log($"[InboxNode] Конструктор: ({string.Join(", ", Array.ConvertAll(ctorParams, p => $"{p.ParameterType.Name} {p.Name}"))})");

                        // Пробуем конструктор без параметров
                        if (ctorParams.Length == 0)
                        {
                            try
                            {
                                inboxNode = ctor.Invoke(null);
                                DebugLogger.Log($"[InboxNode] Создан через конструктор без параметров: {inboxNode != null}");
                            }
                            catch (Exception ex)
                            {
                                DebugLogger.Log($"[InboxNode] Ошибка конструктора: {ex.Message}");
                            }
                        }
                    }
                }

                // 3. Если есть экземпляр - пробуем GetQuery
                if (inboxNode != null)
                {
                    ExploreNodeQueryFromInstance(inboxNode, assembly);
                }

                // 4. Исследуем INodeItems интерфейс (InboxDescriptor его реализует!)
                ExploreINodeItems(assembly);

                // 5. Исследуем INodeQuery интерфейс
                ExploreINodeQuery(assembly);

                // 5. Исследуем MailBoxNode (базовый класс)
                ExploreMailBoxNodeBase(assembly, inboxNodeType);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[InboxNode]", ex);
            }
        }

        /// <summary>
        /// Попытка получить запрос из экземпляра узла
        /// </summary>
        private void ExploreNodeQueryFromInstance(object node, Assembly assembly)
        {
            try
            {
                DebugLogger.Log("[NodeQuery] --- Получение INodeQuery из экземпляра ---");

                var nodeType = node.GetType();

                // Ищем метод GetQuery
                var getQueryMethod = nodeType.GetMethod("GetQuery", BindingFlags.Instance | BindingFlags.Public);
                if (getQueryMethod != null)
                {
                    DebugLogger.Log($"[NodeQuery] Найден метод GetQuery");

                    // Получаем параметры
                    var parameters = getQueryMethod.GetParameters();
                    DebugLogger.Log($"[NodeQuery] Параметры: {string.Join(", ", Array.ConvertAll(parameters, p => $"{p.ParameterType.Name} {p.Name}"))}");

                    // Если нужен ContentType - пробуем найти его
                    if (parameters.Length == 1 && parameters[0].ParameterType.Name == "ContentType")
                    {
                        var contentTypeEnum = parameters[0].ParameterType;
                        DebugLogger.Log($"[NodeQuery] ContentType enum: {contentTypeEnum.FullName}");

                        // Выводим значения enum
                        if (contentTypeEnum.IsEnum)
                        {
                            var names = Enum.GetNames(contentTypeEnum);
                            var values = Enum.GetValues(contentTypeEnum);
                            for (int i = 0; i < names.Length; i++)
                            {
                                DebugLogger.Log($"[NodeQuery]   ContentType.{names[i]} = {(int)values.GetValue(i)}");
                            }

                            // Пробуем вызвать с NonFolders (2) - письма это не папки
                            DebugLogger.Log("[NodeQuery] Ищем NonFolders в enum...");
                            object nonFoldersValue = null;
                            for (int i = 0; i < names.Length; i++)
                            {
                                if (names[i] == "NonFolders")
                                {
                                    nonFoldersValue = values.GetValue(i);
                                    DebugLogger.Log($"[NodeQuery] NonFolders найден: {nonFoldersValue}");
                                    break;
                                }
                            }

                            if (nonFoldersValue == null)
                            {
                                DebugLogger.Log("[NodeQuery] NonFolders не найден, используем fallback = 2");
                                nonFoldersValue = Enum.ToObject(contentTypeEnum, 2); // Fallback
                            }

                            DebugLogger.Log($"[NodeQuery] Вызываем GetQuery с ContentType.NonFolders ({nonFoldersValue})...");
                            try
                            {
                                var query = getQueryMethod.Invoke(node, new object[] { nonFoldersValue });
                                if (query != null)
                                {
                                    DebugLogger.Log($"[NodeQuery] >>> GetQuery вернул: {query.GetType().FullName}");
                                    ExploreQueryObject(query);

                                    // Пробуем выполнить Select на query
                                    TryExecuteQuerySelect(query);
                                }
                                else
                                {
                                    DebugLogger.Log("[NodeQuery] >>> GetQuery вернул null");
                                }
                            }
                            catch (Exception ex)
                            {
                                DebugLogger.Log($"[NodeQuery] Ошибка вызова GetQuery: {ex.Message}");
                                if (ex.InnerException != null)
                                    DebugLogger.Log($"[NodeQuery] InnerException: {ex.InnerException.Message}");
                            }
                        }
                    }
                }

                // Пробуем свойство NodeQuery
                var nodeQueryProp = nodeType.GetProperty("NodeQuery", BindingFlags.Instance | BindingFlags.Public);
                if (nodeQueryProp != null)
                {
                    var nodeQuery = nodeQueryProp.GetValue(node);
                    if (nodeQuery != null)
                    {
                        DebugLogger.Log($"[NodeQuery] >>> NodeQuery свойство: {nodeQuery.GetType().Name}");
                        ExploreQueryObject(nodeQuery);
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NodeQuery]", ex);
            }
        }

        /// <summary>
        /// Исследование объекта запроса
        /// </summary>
        private void ExploreQueryObject(object query)
        {
            try
            {
                var queryType = query.GetType();
                DebugLogger.Log($"[Query] --- Исследование {queryType.Name} ---");

                // Методы
                var methods = queryType.GetMethods(BindingFlags.Instance | BindingFlags.Public);
                foreach (var m in methods)
                {
                    if (m.Name.Contains("Get") || m.Name.Contains("Select") ||
                        m.Name.Contains("Execute") || m.Name.Contains("Read") ||
                        m.Name.Contains("Fetch") || m.Name.Contains("Load") ||
                        m.Name.Contains("Query") || m.Name.Contains("Data"))
                    {
                        var pars = string.Join(", ", Array.ConvertAll(m.GetParameters(), p => $"{p.ParameterType.Name} {p.Name}"));
                        DebugLogger.Log($"[Query]   {m.ReturnType.Name} {m.Name}({pars})");
                    }
                }

                // Свойства
                var props = queryType.GetProperties(BindingFlags.Instance | BindingFlags.Public);
                foreach (var p in props)
                {
                    if (p.PropertyType.Name.Contains("Collection") ||
                        p.PropertyType.Name.Contains("List") ||
                        p.PropertyType.Name.Contains("Data") ||
                        p.PropertyType.Name.Contains("Table") ||
                        p.Name.Contains("Count") ||
                        p.Name.Contains("Result"))
                    {
                        try
                        {
                            var val = p.GetValue(query);
                            DebugLogger.Log($"[Query]   {p.Name} = {val}");
                        }
                        catch
                        {
                            DebugLogger.Log($"[Query]   property {p.PropertyType.Name} {p.Name}");
                        }
                    }
                }

                // Пробуем выполнить запрос
                var selectMethod = queryType.GetMethod("Select", BindingFlags.Instance | BindingFlags.Public);
                if (selectMethod != null)
                {
                    var selectParams = selectMethod.GetParameters();
                    DebugLogger.Log($"[Query] Найден метод Select({string.Join(", ", Array.ConvertAll(selectParams, p => $"{p.ParameterType.Name}"))})");

                    // Если без параметров или с nullable - пробуем вызвать
                    if (selectParams.Length == 0)
                    {
                        try
                        {
                            var result = selectMethod.Invoke(query, null);
                            if (result is DataTable dt)
                            {
                                DebugLogger.Log($"[Query] >>> Select вернул DataTable: {dt.Rows.Count} записей");
                                LogDataTableSample(dt, "[Query]");
                            }
                            else if (result != null)
                            {
                                DebugLogger.Log($"[Query] >>> Select вернул: {result.GetType().Name}");
                            }
                        }
                        catch (Exception ex)
                        {
                            DebugLogger.Log($"[Query] Ошибка Select: {ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[Query]", ex);
            }
        }

        /// <summary>
        /// Вывод примера данных из DataTable
        /// </summary>
        private void LogDataTableSample(DataTable dt, string prefix)
        {
            // Колонки
            var cols = new System.Text.StringBuilder();
            foreach (DataColumn col in dt.Columns)
            {
                if (cols.Length > 0) cols.Append(", ");
                cols.Append(col.ColumnName);
                if (cols.Length > 200) { cols.Append("..."); break; }
            }
            DebugLogger.Log($"{prefix} Колонки: {cols}");

            // Первые 5 записей
            for (int i = 0; i < Math.Min(5, dt.Rows.Count); i++)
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
                DebugLogger.Log($"{prefix}   [{i}] {vals}");
            }
        }

        /// <summary>
        /// Исследование интерфейса INodeItems (InboxDescriptor его реализует)
        /// </summary>
        private void ExploreINodeItems(Assembly assembly)
        {
            try
            {
                DebugLogger.Log("[INodeItems] === Исследование INodeItems ===");

                // Ищем интерфейс
                Type iNodeItemsType = null;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (asm.GetName().Name == "Intermech.Navigator")
                    {
                        iNodeItemsType = asm.GetType("Intermech.Navigator.Interfaces.INodeItems");
                        break;
                    }
                }

                if (iNodeItemsType != null)
                {
                    DebugLogger.Log($"[INodeItems] Интерфейс найден: {iNodeItemsType.FullName}");

                    // Методы
                    var methods = iNodeItemsType.GetMethods();
                    foreach (var m in methods)
                    {
                        var pars = string.Join(", ", Array.ConvertAll(m.GetParameters(), p => $"{p.ParameterType.Name} {p.Name}"));
                        DebugLogger.Log($"[INodeItems]   {m.ReturnType.Name} {m.Name}({pars})");
                    }

                    // Свойства
                    var props = iNodeItemsType.GetProperties();
                    foreach (var p in props)
                    {
                        DebugLogger.Log($"[INodeItems]   property {p.PropertyType.Name} {p.Name}");
                    }
                }

                // Получаем InboxDescriptor и пробуем вызвать методы INodeItems
                var mailNodeType = assembly.GetType("Intermech.Workflow.Client.MailNode");
                if (mailNodeType != null)
                {
                    var inboxDescProp = mailNodeType.GetProperty("InboxDescriptor",
                        BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                    if (inboxDescProp != null)
                    {
                        var inboxDesc = inboxDescProp.GetValue(null);
                        if (inboxDesc != null)
                        {
                            DebugLogger.Log("[INodeItems] Пробуем методы INodeItems на InboxDescriptor...");

                            // Ищем методы связанные с Items
                            var descType = inboxDesc.GetType();
                            var allMethods = descType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                            foreach (var m in allMethods)
                            {
                                if (m.Name.Contains("Item") || m.Name.Contains("Node") ||
                                    m.Name.Contains("Get") || m.Name.Contains("Count") ||
                                    m.Name.Contains("Query") || m.Name.Contains("Select"))
                                {
                                    var pars = string.Join(", ", Array.ConvertAll(m.GetParameters(), p => $"{p.ParameterType.Name} {p.Name}"));
                                    DebugLogger.Log($"[INodeItems]   {m.ReturnType.Name} {m.Name}({pars})");
                                }
                            }

                            // Пробуем GetItems если есть
                            var getItemsMethod = descType.GetMethod("GetItems", BindingFlags.Instance | BindingFlags.Public);
                            if (getItemsMethod != null)
                            {
                                DebugLogger.Log("[INodeItems] Найден метод GetItems!");
                                try
                                {
                                    var items = getItemsMethod.Invoke(inboxDesc, null);
                                    if (items != null)
                                    {
                                        DebugLogger.Log($"[INodeItems] >>> GetItems вернул: {items.GetType().Name}");
                                        if (items is System.Collections.IEnumerable enumerable)
                                        {
                                            int count = 0;
                                            foreach (var item in enumerable)
                                            {
                                                if (count < 5)
                                                    DebugLogger.Log($"[INodeItems]   Item[{count}]: {item}");
                                                count++;
                                            }
                                            DebugLogger.Log($"[INodeItems] Всего items: {count}");
                                        }
                                    }
                                }
                                catch (Exception ex)
                                {
                                    DebugLogger.Log($"[INodeItems] Ошибка GetItems: {ex.Message}");
                                }
                            }

                            // Пробуем GetNodeItems
                            var getNodeItemsMethod = descType.GetMethod("GetNodeItems", BindingFlags.Instance | BindingFlags.Public);
                            if (getNodeItemsMethod != null)
                            {
                                DebugLogger.Log("[INodeItems] Найден метод GetNodeItems!");
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[INodeItems]", ex);
            }
        }

        /// <summary>
        /// Исследование интерфейса INodeQuery
        /// </summary>
        private void ExploreINodeQuery(Assembly assembly)
        {
            try
            {
                DebugLogger.Log("[INodeQuery] === Исследование INodeQuery ===");

                // Ищем интерфейс в Navigator
                Type iNodeQueryType = null;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (asm.GetName().Name == "Intermech.Navigator")
                    {
                        iNodeQueryType = asm.GetType("Intermech.Navigator.Interfaces.INodeQuery");
                        if (iNodeQueryType == null)
                            iNodeQueryType = asm.GetType("Intermech.Navigator.INodeQuery");
                        break;
                    }
                }

                if (iNodeQueryType != null)
                {
                    DebugLogger.Log($"[INodeQuery] Интерфейс найден: {iNodeQueryType.FullName}");

                    // Методы
                    var methods = iNodeQueryType.GetMethods();
                    foreach (var m in methods)
                    {
                        var pars = string.Join(", ", Array.ConvertAll(m.GetParameters(), p => $"{p.ParameterType.Name} {p.Name}"));
                        DebugLogger.Log($"[INodeQuery]   {m.ReturnType.Name} {m.Name}({pars})");
                    }

                    // Свойства
                    var props = iNodeQueryType.GetProperties();
                    foreach (var p in props)
                    {
                        DebugLogger.Log($"[INodeQuery]   property {p.PropertyType.Name} {p.Name}");
                    }
                }
                else
                {
                    DebugLogger.Log("[INodeQuery] Интерфейс не найден в Navigator");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[INodeQuery]", ex);
            }
        }

        /// <summary>
        /// Попытка выполнить Select на INodeQuery
        /// </summary>
        private void TryExecuteQuerySelect(object query)
        {
            try
            {
                DebugLogger.Log("[QuerySelect] === Попытка выполнить Execute и получить данные ===");

                var queryType = query.GetType();

                // Сначала пробуем Execute для загрузки данных
                var executeMethod = queryType.GetMethod("Execute", new Type[] { typeof(object), typeof(int) });
                if (executeMethod != null)
                {
                    DebugLogger.Log("[QuerySelect] Найден Execute(object bookmark, int count), вызываем...");
                    try
                    {
                        executeMethod.Invoke(query, new object[] { null, 100 }); // Загружаем первые 100 записей
                        DebugLogger.Log("[QuerySelect] Execute выполнен успешно");

                        // Проверяем RecordCount после Execute
                        var recordCountProp = queryType.GetProperty("RecordCount");
                        var totalCountProp = queryType.GetProperty("TotalRecordCount");

                        if (recordCountProp != null)
                        {
                            var recordCount = recordCountProp.GetValue(query);
                            DebugLogger.Log($"[QuerySelect] >>> RecordCount после Execute: {recordCount}");
                        }
                        if (totalCountProp != null)
                        {
                            var totalCount = totalCountProp.GetValue(query);
                            DebugLogger.Log($"[QuerySelect] >>> TotalRecordCount после Execute: {totalCount}");
                        }

                        // Пробуем получить записи
                        TryReadQueryRecords(query, queryType);
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.Log($"[QuerySelect] Ошибка Execute: {ex.Message}");
                        if (ex.InnerException != null)
                            DebugLogger.Log($"[QuerySelect] Inner: {ex.InnerException.Message}");
                    }
                }
                else
                {
                    DebugLogger.Log("[QuerySelect] Метод Execute(object, int) не найден");
                }

                // Ищем метод Select с различными сигнатурами
                var selectMethods = queryType.GetMethods(BindingFlags.Instance | BindingFlags.Public)
                    .Where(m => m.Name == "Select")
                    .ToArray();

                DebugLogger.Log($"[QuerySelect] Найдено методов Select: {selectMethods.Length}");

                foreach (var selectMethod in selectMethods)
                {
                    var pars = selectMethod.GetParameters();
                    DebugLogger.Log($"[QuerySelect]   Select({string.Join(", ", pars.Select(p => $"{p.ParameterType.Name} {p.Name}"))}) -> {selectMethod.ReturnType.Name}");
                }

                // Пробуем Select без параметров
                var selectNoParams = selectMethods.FirstOrDefault(m => m.GetParameters().Length == 0);
                if (selectNoParams != null)
                {
                    DebugLogger.Log("[QuerySelect] Вызываем Select() без параметров...");
                    try
                    {
                        var result = selectNoParams.Invoke(query, null);
                        ProcessSelectResult(result, "[QuerySelect]");
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.Log($"[QuerySelect] Ошибка Select(): {ex.Message}");
                        if (ex.InnerException != null)
                            DebugLogger.Log($"[QuerySelect] Inner: {ex.InnerException.Message}");
                    }
                }

                // Пробуем Select с DBRecordSetParams
                var selectWithParams = selectMethods.FirstOrDefault(m =>
                {
                    var pars = m.GetParameters();
                    return pars.Length == 1 && pars[0].ParameterType.Name == "DBRecordSetParams";
                });

                if (selectWithParams != null)
                {
                    DebugLogger.Log("[QuerySelect] Вызываем Select(DBRecordSetParams) с null...");
                    try
                    {
                        var result = selectWithParams.Invoke(query, new object[] { null });
                        ProcessSelectResult(result, "[QuerySelect DBParams null]");
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.Log($"[QuerySelect] Ошибка Select(null): {ex.Message}");
                    }

                    // Пробуем с пустыми параметрами
                    DebugLogger.Log("[QuerySelect] Пробуем с DBRecordSetParams(null, null, null, null)...");
                    try
                    {
                        var dbParams = new DBRecordSetParams(null, null, null, null);
                        var result = selectWithParams.Invoke(query, new object[] { dbParams });
                        ProcessSelectResult(result, "[QuerySelect DBParams empty]");
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.Log($"[QuerySelect] Ошибка Select(empty): {ex.Message}");
                    }
                }

                // Ищем метод GetData или ExecuteQuery
                var getDataMethod = queryType.GetMethod("GetData", BindingFlags.Instance | BindingFlags.Public);
                if (getDataMethod != null)
                {
                    var pars = getDataMethod.GetParameters();
                    DebugLogger.Log($"[QuerySelect] Найден GetData({string.Join(", ", pars.Select(p => p.ParameterType.Name))})");
                }

                // Ищем свойство Data или Result
                var dataProp = queryType.GetProperty("Data");
                if (dataProp != null)
                {
                    DebugLogger.Log($"[QuerySelect] Найдено свойство Data: {dataProp.PropertyType.Name}");
                    try
                    {
                        var data = dataProp.GetValue(query);
                        ProcessSelectResult(data, "[QuerySelect Data prop]");
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.Log($"[QuerySelect] Ошибка чтения Data: {ex.Message}");
                    }
                }

                // Смотрим все публичные свойства
                DebugLogger.Log("[QuerySelect] --- Все публичные свойства query ---");
                var allProps = queryType.GetProperties(BindingFlags.Instance | BindingFlags.Public);
                foreach (var p in allProps)
                {
                    try
                    {
                        var val = p.GetValue(query);
                        string valStr = val?.ToString() ?? "null";
                        if (valStr.Length > 50) valStr = valStr.Substring(0, 50) + "...";
                        DebugLogger.Log($"[QuerySelect]   {p.Name} = {valStr}");
                    }
                    catch
                    {
                        DebugLogger.Log($"[QuerySelect]   {p.Name} = (error reading)");
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[QuerySelect]", ex);
            }
        }

        /// <summary>
        /// Попытка прочитать записи из query после Execute
        /// </summary>
        private void TryReadQueryRecords(object query, Type queryType)
        {
            try
            {
                DebugLogger.Log("[QueryRecords] === Чтение записей из query ===");

                // Получаем RecordCount
                var recordCountProp = queryType.GetProperty("RecordCount");
                int recordCount = 0;
                if (recordCountProp != null)
                {
                    recordCount = Convert.ToInt32(recordCountProp.GetValue(query));
                }

                if (recordCount == 0)
                {
                    DebugLogger.Log("[QueryRecords] RecordCount = 0, записей нет");
                    return;
                }

                DebugLogger.Log($"[QueryRecords] Найдено записей: {recordCount}");

                // Методы для получения данных
                var getNodeIdMethod = queryType.GetMethod("GetRecordNodeID", new Type[] { typeof(int) });
                var getValuesMethod = queryType.GetMethod("GetRecordValues", new Type[] { typeof(int) });
                var getRawValuesMethod = queryType.GetMethod("GetRawRecordValues", new Type[] { typeof(int) });

                // Читаем первые 5 записей
                int maxToRead = Math.Min(5, recordCount);
                for (int i = 0; i < maxToRead; i++)
                {
                    DebugLogger.Log($"[QueryRecords] --- Запись [{i}] ---");

                    // NodeID
                    if (getNodeIdMethod != null)
                    {
                        try
                        {
                            var nodeId = getNodeIdMethod.Invoke(query, new object[] { i });
                            if (nodeId != null)
                            {
                                DebugLogger.Log($"[QueryRecords]   NodeID: {nodeId} (тип: {nodeId.GetType().Name})");

                                // Исследуем свойства NodeID
                                var nodeIdType = nodeId.GetType();
                                var nodeIdProps = nodeIdType.GetProperties(BindingFlags.Instance | BindingFlags.Public);
                                foreach (var p in nodeIdProps)
                                {
                                    try
                                    {
                                        var val = p.GetValue(nodeId);
                                        DebugLogger.Log($"[QueryRecords]     {p.Name} = {val}");
                                    }
                                    catch { }
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            DebugLogger.Log($"[QueryRecords]   Ошибка GetRecordNodeID: {ex.Message}");
                        }
                    }

                    // Values
                    if (getValuesMethod != null)
                    {
                        try
                        {
                            var values = getValuesMethod.Invoke(query, new object[] { i }) as object[];
                            if (values != null && values.Length > 0)
                            {
                                DebugLogger.Log($"[QueryRecords]   Values ({values.Length} элементов):");
                                for (int j = 0; j < Math.Min(10, values.Length); j++)
                                {
                                    var val = values[j];
                                    string valStr = val?.ToString() ?? "null";
                                    if (valStr.Length > 50) valStr = valStr.Substring(0, 50) + "...";
                                    DebugLogger.Log($"[QueryRecords]     [{j}] = {valStr}");
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            DebugLogger.Log($"[QueryRecords]   Ошибка GetRecordValues: {ex.Message}");
                        }
                    }
                }

                // Исследуем структуру колонок если есть
                ExploreQueryColumns(query, queryType);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[QueryRecords]", ex);
            }
        }

        /// <summary>
        /// Исследование колонок query
        /// </summary>
        private void ExploreQueryColumns(object query, Type queryType)
        {
            try
            {
                DebugLogger.Log("[QueryColumns] === Исследование колонок ===");

                // Ищем свойство Columns
                var columnsProp = queryType.GetProperty("Columns");
                if (columnsProp != null)
                {
                    var columns = columnsProp.GetValue(query);
                    if (columns != null)
                    {
                        DebugLogger.Log($"[QueryColumns] Columns тип: {columns.GetType().Name}");

                        if (columns is System.Collections.IEnumerable enumerable)
                        {
                            int idx = 0;
                            foreach (var col in enumerable)
                            {
                                if (col != null)
                                {
                                    var colType = col.GetType();

                                    // Пробуем получить имя колонки
                                    var nameProp = colType.GetProperty("Name") ?? colType.GetProperty("Caption");
                                    var idProp = colType.GetProperty("ID") ?? colType.GetProperty("AttributeID");

                                    string name = nameProp?.GetValue(col)?.ToString() ?? "?";
                                    string id = idProp?.GetValue(col)?.ToString() ?? "?";

                                    DebugLogger.Log($"[QueryColumns]   [{idx}] {name} (ID: {id})");
                                }
                                idx++;
                                if (idx > 15) break;
                            }
                        }
                    }
                }

                // Ищем поле _columns или fields
                var fields = queryType.GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
                    .Where(f => f.Name.Contains("column") || f.Name.Contains("Column") || f.Name.Contains("field") || f.Name.Contains("Field"))
                    .ToArray();

                foreach (var f in fields)
                {
                    DebugLogger.Log($"[QueryColumns] Поле: {f.FieldType.Name} {f.Name}");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[QueryColumns] Ошибка: {ex.Message}");
            }
        }

        /// <summary>
        /// Обработка результата Select
        /// </summary>
        private void ProcessSelectResult(object result, string prefix)
        {
            if (result == null)
            {
                DebugLogger.Log($"{prefix} Результат: null");
                return;
            }

            DebugLogger.Log($"{prefix} Результат типа: {result.GetType().FullName}");

            if (result is DataTable dt)
            {
                DebugLogger.Log($"{prefix} >>> DataTable: {dt.Rows.Count} записей, {dt.Columns.Count} колонок");
                LogDataTableSample(dt, prefix);

                // Если есть записи - пробуем понять структуру письма
                if (dt.Rows.Count > 0)
                {
                    DebugLogger.Log($"{prefix} === СТРУКТУРА ПИСЬМА (первая запись) ===");
                    var row = dt.Rows[0];
                    for (int i = 0; i < dt.Columns.Count; i++)
                    {
                        var col = dt.Columns[i];
                        var val = row[i];
                        string valStr = val?.ToString() ?? "null";
                        if (valStr.Length > 100) valStr = valStr.Substring(0, 100) + "...";
                        DebugLogger.Log($"{prefix}   [{i}] {col.ColumnName} ({col.DataType.Name}) = {valStr}");
                    }
                }
            }
            else if (result is System.Collections.IEnumerable enumerable && !(result is string))
            {
                int count = 0;
                foreach (var item in enumerable)
                {
                    if (count == 0)
                        DebugLogger.Log($"{prefix} >>> IEnumerable, тип элемента: {item?.GetType().Name ?? "null"}");

                    if (count < 3 && item != null)
                    {
                        DebugLogger.Log($"{prefix}   [{count}] {item}");

                        // Исследуем свойства элемента
                        var itemType = item.GetType();
                        var itemProps = itemType.GetProperties(BindingFlags.Instance | BindingFlags.Public);
                        foreach (var p in itemProps.Take(10))
                        {
                            try
                            {
                                var val = p.GetValue(item);
                                string valStr = val?.ToString() ?? "null";
                                if (valStr.Length > 50) valStr = valStr.Substring(0, 50) + "...";
                                DebugLogger.Log($"{prefix}       {p.Name} = {valStr}");
                            }
                            catch { }
                        }
                    }
                    count++;
                }
                DebugLogger.Log($"{prefix} >>> Всего элементов: {count}");
            }
            else
            {
                DebugLogger.Log($"{prefix} >>> Значение: {result}");
            }
        }

        /// <summary>
        /// Исследование базового класса MailBoxNode
        /// </summary>
        private void ExploreMailBoxNodeBase(Assembly assembly, Type inboxNodeType)
        {
            try
            {
                DebugLogger.Log("[MailBoxNodeBase] === Базовые классы InboxNode ===");

                var baseType = inboxNodeType.BaseType;
                while (baseType != null && baseType != typeof(object))
                {
                    DebugLogger.Log($"[MailBoxNodeBase] {baseType.Name}");

                    // Интересные методы базового класса
                    var methods = baseType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                    foreach (var m in methods)
                    {
                        if (m.Name.Contains("Get") || m.Name.Contains("Query") ||
                            m.Name.Contains("Select") || m.Name.Contains("Load") ||
                            m.Name.Contains("Child") || m.Name.Contains("Data"))
                        {
                            var pars = string.Join(", ", Array.ConvertAll(m.GetParameters(), p => $"{p.ParameterType.Name} {p.Name}"));
                            DebugLogger.Log($"[MailBoxNodeBase]   {m.ReturnType.Name} {m.Name}({pars})");
                        }
                    }

                    baseType = baseType.BaseType;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[MailBoxNodeBase]", ex);
            }
        }

        /// <summary>
        /// Получить список непрочитанных писем с деталями
        /// </summary>
        public System.Collections.Generic.List<MailInfo> GetUnreadMails(int maxCount = 10)
        {
            var result = new System.Collections.Generic.List<MailInfo>();
            try
            {
                DebugLogger.Log($"[GetUnreadMails] Получение до {maxCount} непрочитанных писем...");

                // Находим InboxNode
                var workflowAssembly = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(a => a.GetName().Name == "Intermech.Workflow.Client");

                if (workflowAssembly == null)
                {
                    DebugLogger.Log("[GetUnreadMails] Сборка Intermech.Workflow.Client не найдена");
                    return result;
                }

                var inboxNodeType = workflowAssembly.GetType("Intermech.Workflow.Client.InboxNode");
                if (inboxNodeType == null)
                {
                    DebugLogger.Log("[GetUnreadMails] Тип InboxNode не найден");
                    return result;
                }

                // Создаём InboxNode
                var inboxNode = Activator.CreateInstance(inboxNodeType);
                if (inboxNode == null)
                {
                    DebugLogger.Log("[GetUnreadMails] Не удалось создать InboxNode");
                    return result;
                }

                // Получаем GetQuery метод
                var getQueryMethod = inboxNodeType.GetMethod("GetQuery", BindingFlags.Instance | BindingFlags.Public);
                if (getQueryMethod == null)
                {
                    DebugLogger.Log("[GetUnreadMails] Метод GetQuery не найден");
                    return result;
                }

                // Получаем ContentType.NonFolders
                var parameters = getQueryMethod.GetParameters();
                if (parameters.Length != 1) return result;

                var contentTypeEnum = parameters[0].ParameterType;
                object nonFoldersValue = Enum.ToObject(contentTypeEnum, 2); // NonFolders = 2

                // Вызываем GetQuery
                var query = getQueryMethod.Invoke(inboxNode, new object[] { nonFoldersValue });
                if (query == null)
                {
                    DebugLogger.Log("[GetUnreadMails] GetQuery вернул null");
                    return result;
                }

                var queryType = query.GetType();

                // Вызываем Execute
                var executeMethod = queryType.GetMethod("Execute", new Type[] { typeof(object), typeof(int) });
                if (executeMethod == null)
                {
                    DebugLogger.Log("[GetUnreadMails] Метод Execute не найден");
                    return result;
                }

                executeMethod.Invoke(query, new object[] { null, maxCount });

                // Получаем количество записей
                var recordCountProp = queryType.GetProperty("RecordCount");
                int recordCount = 0;
                if (recordCountProp != null)
                {
                    recordCount = Convert.ToInt32(recordCountProp.GetValue(query));
                }

                DebugLogger.Log($"[GetUnreadMails] Получено записей: {recordCount}");

                if (recordCount == 0) return result;

                // Читаем записи
                var getNodeIdMethod = queryType.GetMethod("GetRecordNodeID", new Type[] { typeof(int) });

                for (int i = 0; i < recordCount; i++)
                {
                    try
                    {
                        var nodeId = getNodeIdMethod?.Invoke(query, new object[] { i });
                        if (nodeId == null) continue;

                        var mailInfo = ExtractMailInfo(nodeId);
                        if (mailInfo != null)
                        {
                            // Фильтруем только непрочитанные
                            if (mailInfo.RecipStatus != "Read")
                            {
                                // Загружаем полные детали из объекта
                                if (mailInfo.ObjectId > 0)
                                {
                                    var details = LoadMailDetails(mailInfo.ObjectId);
                                    if (details != null)
                                    {
                                        // Используем Caption из деталей если он лучше
                                        if (!string.IsNullOrEmpty(details.Caption) && details.Caption != mailInfo.Caption)
                                            mailInfo.Caption = details.Caption;

                                        // Заполняем Body
                                        if (!string.IsNullOrEmpty(details.Body))
                                            mailInfo.Body = details.Body;

                                        // Дата
                                        if (details.CreatedDate != DateTime.MinValue)
                                            mailInfo.CreatedDate = details.CreatedDate;
                                    }
                                }

                                result.Add(mailInfo);
                                DebugLogger.Log($"[GetUnreadMails] Добавлено: {mailInfo.Caption} | Body: {mailInfo.Body} (Status: {mailInfo.RecipStatus})");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.Log($"[GetUnreadMails] Ошибка чтения записи {i}: {ex.Message}");
                    }
                }

                DebugLogger.Log($"[GetUnreadMails] Итого непрочитанных: {result.Count}");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[GetUnreadMails]", ex);
            }
            return result;
        }

        /// <summary>
        /// Извлечение информации из MailNodeID
        /// </summary>
        private MailInfo ExtractMailInfo(object nodeId)
        {
            try
            {
                var nodeIdType = nodeId.GetType();
                var info = new MailInfo();

                // Читаем свойства через рефлексию
                var props = nodeIdType.GetProperties(BindingFlags.Instance | BindingFlags.Public);
                foreach (var p in props)
                {
                    try
                    {
                        var val = p.GetValue(nodeId);
                        switch (p.Name)
                        {
                            case "ObjectID":
                                info.ObjectId = Convert.ToInt64(val ?? 0);
                                break;
                            case "ID":
                                info.Id = Convert.ToInt64(val ?? 0);
                                break;
                            case "Caption":
                                info.Caption = val?.ToString() ?? "";
                                break;
                            case "RecipStatus":
                                info.RecipStatus = val?.ToString() ?? "";
                                break;
                            case "SenderStatus":
                                info.SenderStatus = val?.ToString() ?? "";
                                break;
                            case "ObjectTypeID":
                                info.ObjectTypeId = Convert.ToInt32(val ?? 0);
                                break;
                        }
                    }
                    catch { }
                }

                return info;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[ExtractMailInfo] Ошибка: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Загрузка полных деталей письма по ObjectID
        /// </summary>
        public MailInfo LoadMailDetails(long objectId)
        {
            try
            {
                DebugLogger.Log($"[LoadMailDetails] Загрузка деталей объекта {objectId}...");

                using (var keeper = new SessionKeeper())
                {
                    var obj = keeper.Session.GetObject(objectId);
                    if (obj == null)
                    {
                        DebugLogger.Log($"[LoadMailDetails] Объект {objectId} не найден");
                        return null;
                    }

                    var info = new MailInfo
                    {
                        ObjectId = objectId,
                        Caption = obj.NameInMessages ?? "",
                        ObjectTypeId = obj.ObjectType
                    };

                    DebugLogger.Log($"[LoadMailDetails] Объект: NameInMessages={obj.NameInMessages}, ObjectType={obj.ObjectType}");

                    // Читаем атрибуты письма/задачи
                    try
                    {
                        // Процесс (название задачи) - основной атрибут для Body
                        var processAttr = obj.GetAttributeByGuid(new Guid(Constants.MailGuids.ATTR_PROCESS));
                        if (processAttr != null && !string.IsNullOrEmpty(processAttr.AsString))
                        {
                            info.Body = processAttr.AsString;
                            DebugLogger.Log($"[LoadMailDetails] Процесс: {info.Body}");
                        }

                        // Тема (для почтовых сообщений)
                        var subjectAttr = obj.GetAttributeByGuid(new Guid(Constants.MailGuids.ATTR_SUBJECT));
                        if (subjectAttr != null && !string.IsNullOrEmpty(subjectAttr.AsString))
                        {
                            info.Caption = subjectAttr.AsString;
                            DebugLogger.Log($"[LoadMailDetails] Тема: {info.Caption}");
                        }

                        // Текст сообщения (для почтовых сообщений)
                        var bodyAttr = obj.GetAttributeByGuid(new Guid(Constants.MailGuids.ATTR_BODY));
                        if (bodyAttr != null && !string.IsNullOrEmpty(bodyAttr.AsString))
                        {
                            // Если Body ещё пуст, используем текст сообщения
                            if (string.IsNullOrEmpty(info.Body))
                                info.Body = bodyAttr.AsString;
                            DebugLogger.Log($"[LoadMailDetails] Сообщение: {bodyAttr.AsString}");
                        }

                        // Дата создания
                        var dateAttr = obj.GetAttributeByGuid(new Guid(Constants.MailGuids.ATTR_DATE));
                        if (dateAttr != null && dateAttr.AsDateTime != DateTime.MinValue)
                        {
                            info.CreatedDate = dateAttr.AsDateTime;
                            DebugLogger.Log($"[LoadMailDetails] Дата: {info.CreatedDate}");
                        }

                        DebugLogger.Log($"[LoadMailDetails] Итого: Caption={info.Caption}, Body={info.Body}");
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.Log($"[LoadMailDetails] Ошибка чтения атрибутов: {ex.Message}");
                    }

                    return info;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[LoadMailDetails]", ex);
                return null;
            }
        }

        /// <summary>
        /// Открыть окно почты IPS
        /// </summary>
        public void GoToMail()
        {
            try
            {
                if (_checkMailService == null)
                {
                    DebugLogger.Log("[GoToMail] CheckMailService не инициализирован");
                    return;
                }

                var goToMailMethod = _checkMailService.GetType().GetMethod("GoToMail");
                if (goToMailMethod != null)
                {
                    goToMailMethod.Invoke(_checkMailService, null);
                    DebugLogger.Log("[GoToMail] Вызван успешно");
                }
                else
                {
                    DebugLogger.Log("[GoToMail] Метод не найден");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[GoToMail]", ex);
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }

    /// <summary>
    /// Информация о письме
    /// </summary>
    public class MailInfo
    {
        public long ObjectId { get; set; }
        public long Id { get; set; }
        public string Caption { get; set; } = "";
        public string Body { get; set; } = "";
        public string RecipStatus { get; set; } = "";
        public string SenderStatus { get; set; } = "";
        public int ObjectTypeId { get; set; }
        public DateTime CreatedDate { get; set; } = DateTime.Now;
        public string SenderName { get; set; } = "IPS PLM";

        public bool IsUnread => RecipStatus != "Read";
    }
}
