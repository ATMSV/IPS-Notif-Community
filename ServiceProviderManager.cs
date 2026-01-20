using System;
using IPS_Notif.Services;

namespace IPS_Notif
{
    /// <summary>
    /// Менеджер сервисов (простой DI)
    /// </summary>
    public static class ServiceProviderManager
    {
        /// <summary>
        /// IPS ServiceProvider
        /// </summary>
        public static IServiceProvider ServiceProvider { get; private set; }

        /// <summary>
        /// Слушатель уведомлений
        /// </summary>
        public static NotificationListener NotificationListener { get; private set; }

        /// <summary>
        /// Сервис настроек
        /// </summary>
        public static SettingsService SettingsService { get; private set; }

        /// <summary>
        /// Инициализация сервисов
        /// </summary>
        public static void Initialize(IServiceProvider serviceProvider)
        {
            ServiceProvider = serviceProvider;

            // Создаем сервисы
            SettingsService = new SettingsService();
            NotificationListener = new NotificationListener();
        }

        /// <summary>
        /// Освобождение ресурсов
        /// </summary>
        public static void Dispose()
        {
            NotificationListener?.Stop();
            NotificationListener = null;
            SettingsService = null;
            ServiceProvider = null;
        }
    }
}
