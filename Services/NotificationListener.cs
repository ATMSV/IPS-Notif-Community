using System;
using System.Windows;
using Intermech.Interfaces;
using Intermech.Interfaces.Client;
using IPS_Notif.Data;
using IPS_Notif.Entities;
using IPS_Notif.Helpers;

namespace IPS_Notif.Services
{
    /// <summary>
    /// Слушатель уведомлений IPS PLM
    /// Упрощённая версия - подписка на INotificationService
    /// </summary>
    public class NotificationListener
    {
        private INotificationService _notificationService;
        private NotificationRepository _repository;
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

                // Подписываемся на событие создания объектов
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
                DebugLogger.Log($"[NotificationListener] ObjectsCreated event: {args.EventName}, ItemsCount: {args.ItemsCount}");

                // NotificationEventArgs не имеет ObjectIds напрямую
                // Нужно исследовать API подробнее
                // Пока создаём тестовое уведомление для проверки работы Toast

                var testNotification = new NotificationItem
                {
                    ObjectId = DateTime.Now.Ticks,
                    Subject = $"Событие: {args.EventName}",
                    Body = $"Получено событие от IPS PLM. Количество элементов: {args.ItemsCount}",
                    CreatedDate = DateTime.Now,
                    SenderName = "IPS PLM"
                };

                // Вызываем событие в UI-потоке
                if (Application.Current != null)
                {
                    Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            OnNewNotification?.Invoke(testNotification);
                        }
                        catch (Exception ex)
                        {
                            DebugLogger.LogError("[NotificationListener] Ошибка вызова OnNewNotification", ex);
                        }
                    }));
                }
                else
                {
                    OnNewNotification?.Invoke(testNotification);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationListener] Ошибка обработки ObjectsCreated", ex);
            }
        }

        /// <summary>
        /// Проверить, запущен ли слушатель
        /// </summary>
        public bool IsStarted => _isStarted;
    }
}
