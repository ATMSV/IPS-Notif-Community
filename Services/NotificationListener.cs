using System;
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
    /// Подписывается на INotificationService и обрабатывает события создания объектов
    /// </summary>
    public class NotificationListener
    {
        private INotificationService _notificationService;
        private NotificationRepository _repository;
        private long? _mailTypeId;
        private bool _isStarted;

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

                // Подписываемся на событие создания объектов
                // NotificationEventNames.ObjectsCreated = "ObjectsCreated"
                _notificationService.Subscribe(
                    NotificationEventNames.ObjectsCreated,
                    OnObjectsCreated);

                _isStarted = true;
                DebugLogger.Log("[NotificationListener] Подписка на ObjectsCreated выполнена");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка запуска", ex);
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

                _isStarted = false;
                DebugLogger.Log("[NotificationListener] Отписка выполнена");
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
            try
            {
                DebugLogger.Log($"[NotificationListener] ObjectsCreated: {args.ObjectIds?.Length ?? 0} объектов");

                if (args.ObjectIds == null || args.ObjectIds.Length == 0)
                    return;

                foreach (var objectId in args.ObjectIds)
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

                    // Вызываем событие в UI-потоке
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
                        // Если нет Application.Current, вызываем напрямую
                        OnNewNotification?.Invoke(notification);
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError($"[NotificationListener] Ошибка обработки объекта {objectId}", ex);
            }
        }

        /// <summary>
        /// Проверить, запущен ли слушатель
        /// </summary>
        public bool IsStarted => _isStarted;
    }
}
