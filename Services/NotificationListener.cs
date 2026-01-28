using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Intermech.Interfaces;
using Intermech.Interfaces.Client;
using IPS_Notif.Constants;
using IPS_Notif.Entities;
using IPS_Notif.Helpers;

namespace IPS_Notif.Services
{
    /// <summary>
    /// Слушатель уведомлений IPS PLM через INotificationService
    /// Получает ID объектов напрямую при их создании
    /// </summary>
    public class NotificationListener
    {
        private bool _isStarted;
        private IServiceProvider _serviceProvider;
        private object _notificationService; // INotificationService
        private Delegate _eventHandler;
        private Type _notificationServiceType;
        private EventInfo _objectsCreatedEvent;

        // Для маршалирования в UI поток
        private Control _invokeControl;
        private SynchronizationContext _syncContext;

        // Кэш типов почты
        private readonly HashSet<int> _mailTypeIds = new HashSet<int>();

        // Кэш показанных объектов (чтобы не показывать повторно)
        private readonly HashSet<long> _shownObjectIds = new HashSet<long>();
        private const int MAX_SHOWN_IDS = 500;

        /// <summary>
        /// Событие нового уведомления с деталями
        /// </summary>
        public event Action<NotificationItem> OnNewNotification;

        /// <summary>
        /// Событие при получении списка новых уведомлений
        /// </summary>
        public event Action<List<NotificationItem>> OnNewNotifications;

        public NotificationListener()
        {
        }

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
            DebugLogger.Log($"[NotificationListener] UI контекст инициализирован");
        }

        /// <summary>
        /// Запустить прослушивание уведомлений
        /// </summary>
        public void Start(IServiceProvider serviceProvider)
        {
            if (_isStarted)
                return;

            _serviceProvider = serviceProvider;

            try
            {
                DebugLogger.Log("[NotificationListener] Запуск...");

                // Инициализируем кэш типов почты
                InitializeMailTypeIds();

                // Получаем INotificationService
                if (!TryGetNotificationService())
                {
                    DebugLogger.Log("[NotificationListener] INotificationService не найден, подписка невозможна");
                    _isStarted = true;
                    return;
                }

                // Подписываемся на события
                SubscribeToEvents();

                _isStarted = true;
                DebugLogger.Log("[NotificationListener] Запущен успешно");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка запуска", ex);
                _isStarted = true; // Всё равно отмечаем как запущенный чтобы не пытаться снова
            }
        }

        /// <summary>
        /// Остановить прослушивание
        /// </summary>
        public void Stop()
        {
            if (!_isStarted)
                return;

            try
            {
                // Отписываемся от событий
                UnsubscribeFromEvents();

                // Освобождаем invoke control
                if (_invokeControl != null && !_invokeControl.IsDisposed)
                {
                    try { _invokeControl.Dispose(); } catch { }
                    _invokeControl = null;
                }

                _isStarted = false;
                DebugLogger.Log("[NotificationListener] Остановлен");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка остановки", ex);
            }
        }

        /// <summary>
        /// Проверить, запущен ли слушатель
        /// </summary>
        public bool IsStarted => _isStarted;

        /// <summary>
        /// Инициализация кэша ID типов почтовых объектов
        /// </summary>
        private void InitializeMailTypeIds()
        {
            try
            {
                var typeGuids = new[]
                {
                    (MailGuids.MAIL_TYPE, "Почтовое сообщение"),
                    (MailGuids.TASK_TYPE, "Задача"),
                    (MailGuids.START_TYPE, "Старт"),
                    (MailGuids.APPROVAL_TYPE, "Утверждение")
                };

                foreach (var (guid, name) in typeGuids)
                {
                    try
                    {
                        int typeId = MetaDataHelper.GetObjectTypeID(new Guid(guid));
                        if (typeId > 0)
                        {
                            _mailTypeIds.Add(typeId);
                            DebugLogger.Log($"[NotificationListener] Тип '{name}' ID: {typeId}");
                        }
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.Log($"[NotificationListener] Не удалось получить ID типа '{name}': {ex.Message}");
                    }
                }

                DebugLogger.Log($"[NotificationListener] Инициализировано {_mailTypeIds.Count} типов почты");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка инициализации типов", ex);
            }
        }

        /// <summary>
        /// Получить INotificationService через рефлексию
        /// </summary>
        private bool TryGetNotificationService()
        {
            try
            {
                // Способ 1: Через ServiceProvider напрямую
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (assembly.GetName().Name == "Intermech.Interfaces.Client")
                    {
                        _notificationServiceType = assembly.GetType("Intermech.Interfaces.Client.INotificationService");
                        if (_notificationServiceType != null)
                        {
                            DebugLogger.Log($"[NotificationListener] Тип INotificationService найден: {_notificationServiceType.FullName}");

                            // Логируем доступные методы и события
                            LogTypeInfo(_notificationServiceType);

                            // Получаем сервис
                            _notificationService = _serviceProvider?.GetService(_notificationServiceType);
                            if (_notificationService != null)
                            {
                                DebugLogger.Log("[NotificationListener] INotificationService получен через ServiceProvider");
                                return true;
                            }
                        }
                        break;
                    }
                }

                // Способ 2: Ищем в Intermech.Client.Core
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (assembly.GetName().Name == "Intermech.Client.Core")
                    {
                        // Ищем NotificationService реализацию
                        var implType = assembly.GetType("Intermech.Client.Core.NotificationService");
                        if (implType != null)
                        {
                            DebugLogger.Log($"[NotificationListener] NotificationService реализация найдена");

                            // Ищем синглтон
                            var instanceProp = implType.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                            if (instanceProp != null)
                            {
                                _notificationService = instanceProp.GetValue(null);
                                if (_notificationService != null)
                                {
                                    _notificationServiceType = _notificationService.GetType();
                                    DebugLogger.Log("[NotificationListener] NotificationService получен через Instance");
                                    LogTypeInfo(_notificationServiceType);
                                    return true;
                                }
                            }
                        }

                        // Логируем все типы с "Notification" для отладки
                        DebugLogger.Log("[NotificationListener] === Типы с Notification в Intermech.Client.Core ===");
                        foreach (var type in assembly.GetTypes())
                        {
                            if (type.Name.Contains("Notification"))
                            {
                                DebugLogger.Log($"  {type.FullName}");
                            }
                        }
                        break;
                    }
                }

                DebugLogger.Log("[NotificationListener] INotificationService не удалось получить");
                return false;
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка получения INotificationService", ex);
                return false;
            }
        }

        /// <summary>
        /// Логирование информации о типе (для отладки)
        /// </summary>
        private void LogTypeInfo(Type type)
        {
            try
            {
                DebugLogger.Log($"[NotificationListener] === Методы {type.Name} ===");
                foreach (var m in type.GetMethods(BindingFlags.Instance | BindingFlags.Public))
                {
                    if (m.DeclaringType == type || m.Name.Contains("Subscribe") || m.Name.Contains("Notification"))
                    {
                        var pars = string.Join(", ", Array.ConvertAll(m.GetParameters(), p => $"{p.ParameterType.Name}"));
                        DebugLogger.Log($"  {m.ReturnType.Name} {m.Name}({pars})");
                    }
                }

                DebugLogger.Log($"[NotificationListener] === События {type.Name} ===");
                foreach (var e in type.GetEvents(BindingFlags.Instance | BindingFlags.Public))
                {
                    DebugLogger.Log($"  event {e.EventHandlerType?.Name} {e.Name}");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[NotificationListener] Ошибка логирования типа: {ex.Message}");
            }
        }

        /// <summary>
        /// Подписаться на события INotificationService
        /// </summary>
        private void SubscribeToEvents()
        {
            if (_notificationService == null || _notificationServiceType == null)
                return;

            try
            {
                // Ищем событие ObjectsCreated или подобное
                var eventNames = new[] { "ObjectsCreated", "OnObjectsCreated", "ObjectCreated", "OnObjectCreated" };

                foreach (var eventName in eventNames)
                {
                    _objectsCreatedEvent = _notificationServiceType.GetEvent(eventName);
                    if (_objectsCreatedEvent != null)
                    {
                        DebugLogger.Log($"[NotificationListener] Найдено событие: {eventName}");
                        break;
                    }
                }

                if (_objectsCreatedEvent == null)
                {
                    // Ищем любое событие
                    var events = _notificationServiceType.GetEvents(BindingFlags.Instance | BindingFlags.Public);
                    if (events.Length > 0)
                    {
                        DebugLogger.Log("[NotificationListener] Доступные события:");
                        foreach (var evt in events)
                        {
                            DebugLogger.Log($"  {evt.Name} ({evt.EventHandlerType?.Name})");
                        }
                    }
                    else
                    {
                        DebugLogger.Log("[NotificationListener] События не найдены");
                    }
                    return;
                }

                // Создаём обработчик события
                var handlerType = _objectsCreatedEvent.EventHandlerType;
                DebugLogger.Log($"[NotificationListener] Тип обработчика: {handlerType?.FullName}");

                if (handlerType != null)
                {
                    // Создаём делегат через рефлексию
                    var invokeMethod = handlerType.GetMethod("Invoke");
                    var parameters = invokeMethod?.GetParameters();

                    DebugLogger.Log($"[NotificationListener] Параметры обработчика:");
                    if (parameters != null)
                    {
                        foreach (var p in parameters)
                        {
                            DebugLogger.Log($"  {p.ParameterType.Name} {p.Name}");
                        }
                    }

                    // Создаём динамический обработчик
                    _eventHandler = Delegate.CreateDelegate(handlerType, this,
                        typeof(NotificationListener).GetMethod(nameof(OnObjectsCreatedHandler),
                            BindingFlags.Instance | BindingFlags.NonPublic));

                    // Подписываемся
                    _objectsCreatedEvent.AddEventHandler(_notificationService, _eventHandler);
                    DebugLogger.Log($"[NotificationListener] Подписка на {_objectsCreatedEvent.Name} успешна");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка подписки на события", ex);

                // Пробуем альтернативный подход - метод Subscribe
                TrySubscribeViaMethod();
            }
        }

        /// <summary>
        /// Попытка подписки через метод Subscribe
        /// </summary>
        private void TrySubscribeViaMethod()
        {
            try
            {
                if (_notificationService == null) return;

                // Ищем метод Subscribe
                var subscribeMethod = _notificationServiceType?.GetMethod("Subscribe",
                    BindingFlags.Instance | BindingFlags.Public);

                if (subscribeMethod != null)
                {
                    var pars = subscribeMethod.GetParameters();
                    DebugLogger.Log($"[NotificationListener] Метод Subscribe найден с {pars.Length} параметрами:");
                    foreach (var p in pars)
                    {
                        DebugLogger.Log($"  {p.ParameterType.Name} {p.Name}");
                    }

                    // Пробуем подписаться на "ObjectsCreated"
                    // Сигнатура обычно: Subscribe(string eventName, NotificationEventHandler handler)
                    if (pars.Length >= 2 && pars[0].ParameterType == typeof(string))
                    {
                        var handlerType = pars[1].ParameterType;

                        // Создаём обработчик
                        var handler = CreateGenericHandler(handlerType);
                        if (handler != null)
                        {
                            subscribeMethod.Invoke(_notificationService, new object[] { "ObjectsCreated", handler });
                            DebugLogger.Log("[NotificationListener] Подписка через Subscribe('ObjectsCreated') выполнена");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка подписки через метод", ex);
            }
        }

        /// <summary>
        /// Создать обработчик для любого типа делегата
        /// </summary>
        private Delegate CreateGenericHandler(Type delegateType)
        {
            try
            {
                // Ищем подходящий метод в текущем классе
                var methods = typeof(NotificationListener).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic);
                foreach (var method in methods)
                {
                    if (method.Name.StartsWith("OnObjectsCreated"))
                    {
                        try
                        {
                            var handler = Delegate.CreateDelegate(delegateType, this, method, false);
                            if (handler != null)
                            {
                                DebugLogger.Log($"[NotificationListener] Создан обработчик {method.Name}");
                                return handler;
                            }
                        }
                        catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[NotificationListener] Ошибка создания обработчика: {ex.Message}");
            }
            return null;
        }

        /// <summary>
        /// Отписаться от событий
        /// </summary>
        private void UnsubscribeFromEvents()
        {
            try
            {
                if (_objectsCreatedEvent != null && _eventHandler != null && _notificationService != null)
                {
                    _objectsCreatedEvent.RemoveEventHandler(_notificationService, _eventHandler);
                    DebugLogger.Log("[NotificationListener] Отписка от событий выполнена");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка отписки", ex);
            }
        }

        /// <summary>
        /// Обработчик события ObjectsCreated (стандартная сигнатура EventHandler)
        /// </summary>
        private void OnObjectsCreatedHandler(object sender, EventArgs args)
        {
            try
            {
                DebugLogger.Log($"[NotificationListener] === ObjectsCreated событие! ===");
                DebugLogger.Log($"[NotificationListener] Args type: {args?.GetType().FullName}");

                // Извлекаем информацию из аргументов
                ProcessEventArgs(args);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка обработки события", ex);
            }
        }

        /// <summary>
        /// Обработчик события ObjectsCreated (альтернативная сигнатура с NotificationEventArgs)
        /// </summary>
        private void OnObjectsCreatedHandlerAlt(object sender, object args)
        {
            try
            {
                DebugLogger.Log($"[NotificationListener] === ObjectsCreated событие (alt)! ===");
                ProcessEventArgs(args);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка обработки события (alt)", ex);
            }
        }

        /// <summary>
        /// Обработка аргументов события
        /// </summary>
        private void ProcessEventArgs(object args)
        {
            if (args == null) return;

            try
            {
                var argsType = args.GetType();
                DebugLogger.Log($"[NotificationListener] Тип аргументов: {argsType.FullName}");

                // Логируем все свойства
                foreach (var prop in argsType.GetProperties(BindingFlags.Instance | BindingFlags.Public))
                {
                    try
                    {
                        var value = prop.GetValue(args);
                        DebugLogger.Log($"[NotificationListener]   {prop.Name}: {value}");
                    }
                    catch { }
                }

                // Ищем ObjectIds или ObjectId
                var objectIdsProp = argsType.GetProperty("ObjectIds") ?? argsType.GetProperty("ObjectIDs");
                var objectIdProp = argsType.GetProperty("ObjectId") ?? argsType.GetProperty("ObjectID");
                var itemsCountProp = argsType.GetProperty("ItemsCount");

                long[] objectIds = null;

                // Пробуем получить массив ObjectIds
                if (objectIdsProp != null)
                {
                    var value = objectIdsProp.GetValue(args);
                    if (value is long[] ids)
                    {
                        objectIds = ids;
                    }
                    else if (value is IEnumerable<long> enumIds)
                    {
                        objectIds = new List<long>(enumIds).ToArray();
                    }
                    else if (value is Array arr)
                    {
                        objectIds = new long[arr.Length];
                        for (int i = 0; i < arr.Length; i++)
                        {
                            objectIds[i] = Convert.ToInt64(arr.GetValue(i));
                        }
                    }
                }
                // Пробуем получить одиночный ObjectId
                else if (objectIdProp != null)
                {
                    var value = objectIdProp.GetValue(args);
                    if (value != null)
                    {
                        objectIds = new[] { Convert.ToInt64(value) };
                    }
                }

                if (objectIds != null && objectIds.Length > 0)
                {
                    DebugLogger.Log($"[NotificationListener] Получено {objectIds.Length} ID объектов");

                    // Обрабатываем асинхронно с задержкой (чтобы не конфликтовать с IPS)
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        Thread.Sleep(500); // Небольшая задержка
                        ProcessObjectIds(objectIds);
                    });
                }
                else
                {
                    DebugLogger.Log("[NotificationListener] ObjectIds не найдены в аргументах");

                    // Если есть ItemsCount - логируем
                    if (itemsCountProp != null)
                    {
                        var count = itemsCountProp.GetValue(args);
                        DebugLogger.Log($"[NotificationListener] ItemsCount: {count}");
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка обработки аргументов", ex);
            }
        }

        /// <summary>
        /// Обработка массива ID объектов
        /// </summary>
        private void ProcessObjectIds(long[] objectIds)
        {
            try
            {
                var notifications = new List<NotificationItem>();

                using (var keeper = new SessionKeeper())
                {
                    var session = keeper.Session;
                    if (session == null)
                    {
                        DebugLogger.Log("[NotificationListener] Session is null");
                        return;
                    }

                    long currentUserId = session.UserID;

                    foreach (var objectId in objectIds)
                    {
                        // Пропускаем уже показанные
                        if (_shownObjectIds.Contains(objectId))
                            continue;

                        try
                        {
                            var obj = session.GetObject(objectId);
                            if (obj == null) continue;

                            // Проверяем что это тип почты
                            int typeId = obj.ObjectType;
                            if (!_mailTypeIds.Contains(typeId))
                            {
                                DebugLogger.Log($"[NotificationListener] Объект {objectId} не является почтой (тип {typeId})");
                                continue;
                            }

                            // Проверяем что это для текущего пользователя
                            var recipientAttr = obj.GetAttributeByGuid(new Guid(MailGuids.ATTR_RECIPIENT));
                            if (recipientAttr != null)
                            {
                                long recipientId = 0;
                                try { recipientId = Convert.ToInt64(recipientAttr.Value); } catch { }

                                if (recipientId != currentUserId)
                                {
                                    DebugLogger.Log($"[NotificationListener] Объект {objectId} не для текущего пользователя");
                                    continue;
                                }
                            }

                            // Получаем данные письма
                            var notification = GetMailNotification(session, obj);
                            if (notification != null)
                            {
                                notifications.Add(notification);

                                // Запоминаем ID
                                _shownObjectIds.Add(objectId);
                                if (_shownObjectIds.Count > MAX_SHOWN_IDS)
                                {
                                    _shownObjectIds.Clear();
                                }

                                DebugLogger.Log($"[NotificationListener] Новое письмо: '{notification.Subject}' от '{notification.SenderName}'");
                            }
                        }
                        catch (Exception ex)
                        {
                            DebugLogger.Log($"[NotificationListener] Ошибка обработки объекта {objectId}: {ex.Message}");
                        }
                    }
                }

                // Отправляем уведомления
                if (notifications.Count > 0)
                {
                    InvokeOnUI(() =>
                    {
                        OnNewNotifications?.Invoke(notifications);

                        // Также отправляем по одному
                        foreach (var n in notifications)
                        {
                            OnNewNotification?.Invoke(n);
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка ProcessObjectIds", ex);
            }
        }

        /// <summary>
        /// Получить уведомление из объекта письма
        /// </summary>
        private NotificationItem GetMailNotification(IUserSession session, IDBObject mailObj)
        {
            try
            {
                // Тема
                var subjectAttr = mailObj.GetAttributeByGuid(new Guid(MailGuids.ATTR_SUBJECT));
                string subject = subjectAttr?.AsString ?? "";

                // Отправитель
                var senderAttr = mailObj.GetAttributeByGuid(new Guid(MailGuids.ATTR_SENDER));
                long senderId = 0;
                if (senderAttr?.Value != null)
                {
                    try { senderId = Convert.ToInt64(senderAttr.Value); } catch { }
                }
                string senderName = GetUserName(session, senderId);

                // Дата
                var dateAttr = mailObj.GetAttributeByGuid(new Guid(MailGuids.ATTR_DATE));
                DateTime createdDate = dateAttr?.AsDateTime ?? DateTime.Now;

                // Процесс (если есть)
                string processName = "";
                try
                {
                    // Атрибут "Процесс" - пробуем найти
                    var processAttr = mailObj.GetAttributeByName("Процесс");
                    if (processAttr != null)
                    {
                        processName = processAttr.AsString ?? "";
                    }
                }
                catch { }

                // Формируем Body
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

                return new NotificationItem
                {
                    ObjectId = mailObj.ObjectID,
                    Subject = string.IsNullOrEmpty(subject) ? "Новое сообщение" : subject,
                    Body = body,
                    SenderName = senderName,
                    CreatedDate = createdDate
                };
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[NotificationListener] GetMailNotification ошибка: {ex.Message}");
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
                    string name = userObj.Caption;
                    if (!string.IsNullOrEmpty(name))
                        return name;
                }
            }
            catch { }

            return $"User #{userId}";
        }

        /// <summary>
        /// Выполнить действие в UI потоке
        /// </summary>
        private void InvokeOnUI(Action action)
        {
            try
            {
                if (_invokeControl != null && _invokeControl.IsHandleCreated && !_invokeControl.IsDisposed)
                {
                    if (_invokeControl.InvokeRequired)
                    {
                        _invokeControl.BeginInvoke(action);
                    }
                    else
                    {
                        action();
                    }
                }
                else if (_syncContext != null)
                {
                    _syncContext.Post(_ => action(), null);
                }
                else
                {
                    action();
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[NotificationListener] InvokeOnUI ошибка: {ex.Message}");
            }
        }
    }
}
