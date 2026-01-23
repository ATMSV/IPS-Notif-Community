using System;
using IPS_Notif.Entities;
using IPS_Notif.Helpers;

namespace IPS_Notif.Services
{
    /// <summary>
    /// Слушатель уведомлений IPS PLM
    /// ОТКЛЮЧЕН: Подписки на события IPS вызывают конфликты с MailItemsView.
    /// Вместо этого используется MailPollingService для обнаружения новой почты.
    /// </summary>
    public class NotificationListener
    {
        private bool _isStarted;

        /// <summary>
        /// Событие нового уведомления (не используется, оставлено для совместимости)
        /// </summary>
        public event Action<NotificationItem> OnNewNotification;

        public NotificationListener()
        {
        }

        /// <summary>
        /// Запустить прослушивание уведомлений
        /// ОТКЛЮЧЕНО: Подписки на события IPS вызывают конфликты
        /// </summary>
        public void Start(IServiceProvider serviceProvider)
        {
            if (_isStarted)
                return;

            // НЕ подписываемся на события IPS!
            // Это вызывает конфликты с MailItemsView.MailRefreshEvent и приводит к падению.
            // Вместо этого используем MailPollingService для обнаружения новой почты.

            DebugLogger.Log("[NotificationListener] Подписки на события IPS ОТКЛЮЧЕНЫ");
            DebugLogger.Log("[NotificationListener] Используется MailPollingService для обнаружения почты");

            _isStarted = true;
        }

        /// <summary>
        /// Остановить прослушивание
        /// </summary>
        public void Stop()
        {
            if (!_isStarted)
                return;

            _isStarted = false;
            DebugLogger.Log("[NotificationListener] Остановлен");
        }

        /// <summary>
        /// Проверить, запущен ли слушатель
        /// </summary>
        public bool IsStarted => _isStarted;
    }
}
