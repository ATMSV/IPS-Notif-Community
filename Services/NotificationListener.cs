using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using Intermech.Interfaces;
using Intermech.Interfaces.Client;
using IPS_Notif.Constants;
using IPS_Notif.Data;
using IPS_Notif.Entities;
using IPS_Notif.Helpers;

namespace IPS_Notif.Services
{
    /// <summary>
    /// Слушатель уведомлений IPS PLM
    /// Подписывается на INotificationService и обрабатывает события создания объектов и связей
    /// </summary>
    public class NotificationListener
    {
        private INotificationService _notificationService;
        private NotificationRepository _repository;
        private int? _mailTypeId;
        private bool _isStarted;
        private int _eventCounter = 0;

        /// <summary>
        /// Событие нового уведомления
        /// </summary>
        public event Action<NotificationItem> OnNewNotification;

        public NotificationListener()
        {
            _repository = new NotificationRepository();
        }

        /// <summary>
        /// Запустить прослушивание уведомлений
        /// </summary>
        public void Start(IServiceProvider serviceProvider)
        {
            if (_isStarted)
            {
                DebugLogger.Log("[NotificationListener] Уже запущен");
                return;
            }

            try
            {
                _notificationService = serviceProvider.GetService(typeof(INotificationService))
                    as INotificationService;

                if (_notificationService == null)
                {
                    DebugLogger.Log("[NotificationListener] INotificationService не найден!");
                    return;
                }

                // Инициализируем ID типа почты
                _mailTypeId = _repository.GetMailTypeId();
                DebugLogger.Log($"[NotificationListener] Mail type ID: {_mailTypeId}");

                // Логируем доступные имена событий
                LogAvailableEventNames();

                // Подписываемся на событие создания объектов
                _notificationService.Subscribe(
                    NotificationEventNames.ObjectsCreated,
                    OnObjectsCreated);
                DebugLogger.Log("[NotificationListener] Подписка на ObjectsCreated выполнена");

                // Подписываемся на событие создания связей (почта может приходить как связь)
                _notificationService.Subscribe(
                    NotificationEventNames.RelationsCreated,
                    OnRelationsCreated);
                DebugLogger.Log("[NotificationListener] Подписка на RelationsCreated выполнена");

                // Подписываемся на изменение объектов (на случай если почта обновляется)
                _notificationService.Subscribe(
                    NotificationEventNames.ObjectsChanged,
                    OnObjectsChanged);
                DebugLogger.Log("[NotificationListener] Подписка на ObjectsChanged выполнена");

                // КЛЮЧЕВЫЕ СОБЫТИЯ ПОЧТЫ (найдены в wfClientPlugin.cs)
                // "MailRefresh" - генерируется когда IPS проверяет почту по таймеру
                _notificationService.Subscribe("MailRefresh", OnMailRefresh);
                DebugLogger.Log("[NotificationListener] Подписка на MailRefresh выполнена");

                // "UnreadCountChanged" - изменение количества непрочитанных
                _notificationService.Subscribe("UnreadCountChanged", OnUnreadCountChanged);
                DebugLogger.Log("[NotificationListener] Подписка на UnreadCountChanged выполнена");

                // ОТЛАДКА: Подписываемся на дополнительные события
                SubscribeToAllEventsForDebug();

                _isStarted = true;
                DebugLogger.Log("[NotificationListener] Все подписки выполнены успешно");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка запуска", ex);
            }
        }

        /// <summary>
        /// Логирование доступных имен событий для отладки
        /// </summary>
        private void LogAvailableEventNames()
        {
            try
            {
                DebugLogger.Log("[NotificationListener] === Доступные имена событий NotificationEventNames ===");
                var fields = typeof(NotificationEventNames).GetFields(BindingFlags.Public | BindingFlags.Static);
                foreach (var field in fields)
                {
                    var value = field.GetValue(null);
                    DebugLogger.Log($"  {field.Name} = \"{value}\"");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка получения имен событий", ex);
            }
        }

        /// <summary>
        /// Подписаться на ВСЕ события для отладки (временно)
        /// </summary>
        private void SubscribeToAllEventsForDebug()
        {
            try
            {
                DebugLogger.Log("[NotificationListener] === ПОДПИСКА НА ВСЕ СОБЫТИЯ ДЛЯ ОТЛАДКИ ===");

                var eventNames = new[]
                {
                    "EmailAccountChanged",
                    "ManagedObjectsCreated",
                    "ManagedRelationsCreated",
                    "ManagedRelationsInsert",
                    "ObjectsCheckedIn",
                    "ObjectsCheckedOut",
                    "RecentObjectsChanged"
                };

                foreach (var eventName in eventNames)
                {
                    try
                    {
                        _notificationService.Subscribe(eventName, OnAnyEvent);
                        DebugLogger.Log($"  Подписка на {eventName} выполнена");
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.Log($"  Ошибка подписки на {eventName}: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка подписки на все события", ex);
            }
        }

        /// <summary>
        /// Обработчик любого события (для отладки)
        /// </summary>
        private void OnAnyEvent(object sender, NotificationEventArgs args)
        {
            _eventCounter++;
            try
            {
                DebugLogger.Log($"[NotificationListener] !!! СОБЫТИЕ #{_eventCounter}: {args.EventName} !!!");
                LogEventArgsDetails(args, args.EventName);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError($"[NotificationListener] Ошибка обработки события {args.EventName}", ex);
            }
        }

        /// <summary>
        /// Обработчик события MailRefresh (проверка почты по таймеру)
        /// </summary>
        private void OnMailRefresh(object sender, NotificationEventArgs args)
        {
            _eventCounter++;
            try
            {
                DebugLogger.Log($"[NotificationListener] *** MAIL REFRESH #{_eventCounter} ***");
                LogEventArgsDetails(args, "MailRefresh");

                // Показываем Toast что пришла новая почта!
                var notification = new NotificationItem
                {
                    ObjectId = DateTime.Now.Ticks,
                    Subject = "Новая почта!",
                    Body = "У вас есть непрочитанные сообщения",
                    CreatedDate = DateTime.Now,
                    SenderName = "IPS PLM"
                };

                InvokeOnNewNotification(notification);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка обработки MailRefresh", ex);
            }
        }

        /// <summary>
        /// Обработчик события UnreadCountChanged (изменение количества непрочитанных)
        /// </summary>
        private void OnUnreadCountChanged(object sender, NotificationEventArgs args)
        {
            _eventCounter++;
            try
            {
                DebugLogger.Log($"[NotificationListener] *** UNREAD COUNT CHANGED #{_eventCounter} ***");
                LogEventArgsDetails(args, "UnreadCountChanged");

                // Показываем Toast
                var notification = new NotificationItem
                {
                    ObjectId = DateTime.Now.Ticks,
                    Subject = "Изменение в почте",
                    Body = "Количество непрочитанных сообщений изменилось",
                    CreatedDate = DateTime.Now,
                    SenderName = "IPS PLM"
                };

                InvokeOnNewNotification(notification);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка обработки UnreadCountChanged", ex);
            }
        }

        /// <summary>
        /// Остановить прослушивание
        /// </summary>
        public void Stop()
        {
            if (!_isStarted || _notificationService == null)
                return;

            try
            {
                _notificationService.Unsubscribe(
                    NotificationEventNames.ObjectsCreated,
                    OnObjectsCreated);

                _notificationService.Unsubscribe(
                    NotificationEventNames.RelationsCreated,
                    OnRelationsCreated);

                _notificationService.Unsubscribe(
                    NotificationEventNames.ObjectsChanged,
                    OnObjectsChanged);

                // Отписка от почтовых событий
                _notificationService.Unsubscribe("MailRefresh", OnMailRefresh);
                _notificationService.Unsubscribe("UnreadCountChanged", OnUnreadCountChanged);

                _isStarted = false;
                DebugLogger.Log("[NotificationListener] Отписка от всех событий выполнена");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка остановки", ex);
            }
        }

        /// <summary>
        /// Обработчик события создания объектов
        /// </summary>
        private void OnObjectsCreated(object sender, NotificationEventArgs args)
        {
            _eventCounter++;
            try
            {
                DebugLogger.Log($"[NotificationListener] === EVENT #{_eventCounter}: ObjectsCreated ===");
                LogEventArgsDetails(args, "ObjectsCreated");

                // Пробуем получить IDs из DBObjectsEventArgs
                long[] objectIds = ExtractObjectIds(args);

                if (objectIds == null || objectIds.Length == 0)
                {
                    DebugLogger.Log("[NotificationListener] Нет объектов в событии ObjectsCreated");
                    return;
                }

                DebugLogger.Log($"[NotificationListener] ObjectsCreated: получено {objectIds.Length} объектов");

                foreach (var objectId in objectIds)
                {
                    ProcessCreatedObject(objectId);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка обработки ObjectsCreated", ex);
            }
        }

        /// <summary>
        /// Обработчик события создания связей
        /// </summary>
        private void OnRelationsCreated(object sender, NotificationEventArgs args)
        {
            _eventCounter++;
            try
            {
                DebugLogger.Log($"[NotificationListener] === EVENT #{_eventCounter}: RelationsCreated ===");
                LogEventArgsDetails(args, "RelationsCreated");

                // Пробуем получить IDs из DBRelationsEventArgs
                long[] relationIds = ExtractRelationIds(args);
                long[] objectIds = ExtractObjectIds(args);

                if (relationIds != null && relationIds.Length > 0)
                {
                    DebugLogger.Log($"[NotificationListener] RelationsCreated: получено {relationIds.Length} связей");
                    foreach (var relationId in relationIds)
                    {
                        ProcessCreatedRelation(relationId);
                    }
                }

                if (objectIds != null && objectIds.Length > 0)
                {
                    DebugLogger.Log($"[NotificationListener] RelationsCreated: получено {objectIds.Length} объектов");
                    foreach (var objectId in objectIds)
                    {
                        ProcessCreatedObject(objectId);
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка обработки RelationsCreated", ex);
            }
        }

        /// <summary>
        /// Обработчик события изменения объектов
        /// </summary>
        private void OnObjectsChanged(object sender, NotificationEventArgs args)
        {
            _eventCounter++;
            try
            {
                DebugLogger.Log($"[NotificationListener] === EVENT #{_eventCounter}: ObjectsChanged ===");
                LogEventArgsDetails(args, "ObjectsChanged");

                long[] objectIds = ExtractObjectIds(args);

                if (objectIds != null && objectIds.Length > 0)
                {
                    DebugLogger.Log($"[NotificationListener] ObjectsChanged: получено {objectIds.Length} объектов");
                    // Пока просто логируем, не показываем Toast при каждом изменении
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка обработки ObjectsChanged", ex);
            }
        }

        /// <summary>
        /// Логирование деталей события для отладки
        /// </summary>
        private void LogEventArgsDetails(NotificationEventArgs args, string eventType)
        {
            try
            {
                DebugLogger.Log($"  EventName: {args.EventName}");
                DebugLogger.Log($"  ItemsCount: {args.ItemsCount}");
                DebugLogger.Log($"  Args Type: {args.GetType().FullName}");

                // Выводим все публичные свойства
                var props = args.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
                foreach (var prop in props)
                {
                    try
                    {
                        var value = prop.GetValue(args);
                        if (value is long[] arr)
                        {
                            DebugLogger.Log($"  {prop.Name}: long[{arr.Length}] = [{string.Join(", ", arr.Length > 5 ? arr.Take(5).Select(x => x.ToString()).Concat(new[] { "..." }) : arr.Select(x => x.ToString()))}]");
                        }
                        else if (value is int[] intArr)
                        {
                            DebugLogger.Log($"  {prop.Name}: int[{intArr.Length}] = [{string.Join(", ", intArr.Length > 5 ? intArr.Take(5).Select(x => x.ToString()).Concat(new[] { "..." }) : intArr.Select(x => x.ToString()))}]");
                        }
                        else
                        {
                            DebugLogger.Log($"  {prop.Name}: {value ?? "null"}");
                        }
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError($"[NotificationListener] Ошибка логирования деталей {eventType}", ex);
            }
        }

        /// <summary>
        /// Извлечение ObjectIds из аргументов события
        /// </summary>
        private long[] ExtractObjectIds(NotificationEventArgs args)
        {
            try
            {
                // Пробуем IDs
                var idsProperty = args.GetType().GetProperty("IDs");
                if (idsProperty != null)
                {
                    var value = idsProperty.GetValue(args);
                    if (value is long[] longArr) return longArr;
                    if (value is int[] intArr) return intArr.Select(x => (long)x).ToArray();
                }

                // Пробуем ObjectIds
                var objIdsProperty = args.GetType().GetProperty("ObjectIds");
                if (objIdsProperty != null)
                {
                    var value = objIdsProperty.GetValue(args);
                    if (value is long[] longArr) return longArr;
                    if (value is int[] intArr) return intArr.Select(x => (long)x).ToArray();
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Извлечение RelationIds из аргументов события
        /// </summary>
        private long[] ExtractRelationIds(NotificationEventArgs args)
        {
            try
            {
                // Пробуем RelationIDs
                var relIdsProperty = args.GetType().GetProperty("RelationIDs");
                if (relIdsProperty != null)
                {
                    var value = relIdsProperty.GetValue(args);
                    if (value is long[] longArr) return longArr;
                    if (value is int[] intArr) return intArr.Select(x => (long)x).ToArray();
                }

                // Пробуем IDs для DBRelationsEventArgs
                if (args.GetType().Name.Contains("Relation"))
                {
                    var idsProperty = args.GetType().GetProperty("IDs");
                    if (idsProperty != null)
                    {
                        var value = idsProperty.GetValue(args);
                        if (value is long[] longArr) return longArr;
                        if (value is int[] intArr) return intArr.Select(x => (long)x).ToArray();
                    }
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Обработка созданной связи
        /// </summary>
        private void ProcessCreatedRelation(long relationId)
        {
            try
            {
                DebugLogger.Log($"[NotificationListener] Обработка связи {relationId}");
                // TODO: Получить информацию о связи и проверить, связана ли она с почтой
            }
            catch (Exception ex)
            {
                DebugLogger.LogError($"[NotificationListener] Ошибка обработки связи {relationId}", ex);
            }
        }

        /// <summary>
        /// Обработать созданный объект
        /// </summary>
        private void ProcessCreatedObject(long objectId)
        {
            try
            {
                DebugLogger.Log($"[NotificationListener] Проверяем объект {objectId}");

                using (SessionKeeper keeper = new SessionKeeper())
                {
                    IDBObject obj = keeper.Session.GetObject(objectId);
                    if (obj == null)
                    {
                        DebugLogger.Log($"[NotificationListener] Объект {objectId} не найден");
                        return;
                    }

                    // Проверяем тип объекта
                    if (_mailTypeId.HasValue && obj.ObjectType != _mailTypeId.Value)
                    {
                        DebugLogger.Log($"[NotificationListener] Объект {objectId} не является почтой (type={obj.ObjectType}, mail={_mailTypeId})");
                        return;
                    }

                    // Проверяем, что это сообщение для текущего пользователя
                    var notification = _repository.CheckAndCreate(objectId, keeper.Session);
                    if (notification == null)
                    {
                        DebugLogger.Log($"[NotificationListener] Объект {objectId} не для текущего пользователя");
                        return;
                    }

                    DebugLogger.Log($"[NotificationListener] Новое уведомление: {notification.Subject}");

                    InvokeOnNewNotification(notification);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError($"[NotificationListener] Ошибка обработки объекта {objectId}", ex);
            }
        }

        /// <summary>
        /// Вызвать событие OnNewNotification в UI-потоке
        /// </summary>
        private void InvokeOnNewNotification(NotificationItem notification)
        {
            if (Application.Current != null)
            {
                Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        OnNewNotification?.Invoke(notification);
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.LogError("[NotificationListener] Ошибка вызова OnNewNotification", ex);
                    }
                }));
            }
            else
            {
                OnNewNotification?.Invoke(notification);
            }
        }

        /// <summary>
        /// Проверить, запущен ли слушатель
        /// </summary>
        public bool IsStarted => _isStarted;
    }
}
