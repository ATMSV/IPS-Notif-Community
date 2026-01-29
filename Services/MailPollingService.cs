using System;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Intermech.Interfaces.Client;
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

        public void Dispose()
        {
            Stop();
        }
    }
}
