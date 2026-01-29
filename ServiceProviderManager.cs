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
        /// Сервис polling почты
        /// </summary>
        public static MailPollingService MailPollingService { get; private set; }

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
            MailPollingService = new MailPollingService();
        }

        /// <summary>
        /// Освобождение ресурсов
        /// </summary>
        public static void Dispose()
        {
            MailPollingService?.Dispose();
            MailPollingService = null;

            SettingsService = null;
            ServiceProvider = null;
        }
    }
}
