using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Intermech.Docking;
using Intermech.Interfaces.Plugins;
using IPS_Notif.Entities;
using IPS_Notif.Helpers;
using IPS_Notif.Services;
using IPS_Notif.UI.Panel;
using IPS_Notif.UI.Toast;

namespace IPS_Notif
{
    /// <summary>
    /// Entry Point модуля IPS-Notif
    /// Реализует IPackage для интеграции с IPS PLM Client
    /// </summary>
    [Guid("B7E3F4A1-2D5C-4E6F-8A9B-1C2D3E4F5A6B")]
    public class IpsNotifModule : IPackage
    {
        private IServiceProvider _serviceProvider;
        private NotificationPanel _notificationPanel;

        private const string PANEL_ID = "IPS-Notif-Panel";
        private const string MENU_ITEM_NAME = "Уведомления";

        /// <summary>
        /// Имя модуля (требуется IPackage)
        /// </summary>
        public string Name => "IPS-Notif";

        /// <summary>
        /// Загрузка модуля
        /// </summary>
        public void Load(IServiceProvider serviceProvider)
        {
            try
            {
                _serviceProvider = serviceProvider;

                // Включаем отладочное логирование (отключить в production)
                DebugLogger.IsEnabled = true;
                DebugLogger.Clear();
                DebugLogger.Log("========================================");
                DebugLogger.Log("[IpsNotifModule] Загрузка модуля...");

                // Инициализация сервисов
                ServiceProviderManager.Initialize(serviceProvider);

                // Регистрация callback для панели
                RegisterContentCallback();

                // Настройка ToastManager
                ConfigureToastManager();

                // Подписка на уведомления
                StartNotificationListener();

                DebugLogger.Log("[IpsNotifModule] Модуль загружен успешно");
                DebugLogger.Log("[IpsNotifModule] Панель доступна через IContentProvider");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка загрузки модуля", ex);
            }
        }

        /// <summary>
        /// Выгрузка модуля
        /// </summary>
        public void Unload()
        {
            try
            {
                DebugLogger.Log("[IpsNotifModule] Выгрузка модуля...");

                // Останавливаем слушатель
                ServiceProviderManager.NotificationListener?.Stop();

                // Закрываем все Toast
                ToastManager.Instance.CloseAll();

                // Освобождаем ресурсы
                ServiceProviderManager.Dispose();

                DebugLogger.Log("[IpsNotifModule] Модуль выгружен");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка выгрузки модуля", ex);
            }
        }

        /// <summary>
        /// Регистрация ContentCallback для панели
        /// </summary>
        private void RegisterContentCallback()
        {
            try
            {
                var contentProvider = _serviceProvider.GetService(typeof(IContentProvider))
                    as IContentProvider;

                if (contentProvider == null)
                {
                    DebugLogger.Log("[IpsNotifModule] IContentProvider не найден");
                    return;
                }

                contentProvider.RegisterContentCallback(PANEL_ID, CreateNotificationPanel);

                DebugLogger.Log("[IpsNotifModule] ContentCallback зарегистрирован");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка регистрации ContentCallback", ex);
            }
        }

        /// <summary>
        /// Настройка ToastManager
        /// </summary>
        private void ConfigureToastManager()
        {
            try
            {
                var settings = ServiceProviderManager.SettingsService;

                ToastManager.Instance.Configure(
                    enabled: settings?.ToastEnabled ?? true,
                    maxToasts: settings?.MaxToastCount ?? 3,
                    durationSeconds: settings?.ToastDurationSeconds ?? 5,
                    soundEnabled: settings?.SoundEnabled ?? true);

                // Подписка на клик по Toast
                ToastManager.Instance.OnNotificationClick += OnToastClicked;

                DebugLogger.Log("[IpsNotifModule] ToastManager настроен");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка настройки ToastManager", ex);
            }
        }

        /// <summary>
        /// Запуск слушателя уведомлений
        /// </summary>
        private void StartNotificationListener()
        {
            try
            {
                var listener = ServiceProviderManager.NotificationListener;
                if (listener == null)
                {
                    DebugLogger.Log("[IpsNotifModule] NotificationListener не создан");
                    return;
                }

                // Подписка на новые уведомления
                listener.OnNewNotification += OnNewNotification;

                // Запуск
                listener.Start(_serviceProvider);

                DebugLogger.Log("[IpsNotifModule] NotificationListener запущен");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка запуска NotificationListener", ex);
            }
        }

        /// <summary>
        /// Обработчик нового уведомления
        /// </summary>
        private void OnNewNotification(NotificationItem notification)
        {
            try
            {
                DebugLogger.Log($"[IpsNotifModule] Новое уведомление: {notification.Subject}");

                // Показываем Toast
                if (ServiceProviderManager.SettingsService?.ToastEnabled ?? true)
                {
                    ToastManager.Instance.Show(notification);
                }

                // Добавляем в панель (если открыта)
                _notificationPanel?.AddNotification(notification);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка обработки уведомления", ex);
            }
        }

        /// <summary>
        /// Обработчик клика по Toast
        /// </summary>
        private void OnToastClicked(NotificationItem notification)
        {
            try
            {
                DebugLogger.Log($"[IpsNotifModule] Клик по Toast: {notification.Subject}");
                ShowNotificationPanel();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка обработки клика по Toast", ex);
            }
        }

        /// <summary>
        /// Показать панель уведомлений
        /// </summary>
        public void ShowNotificationPanel()
        {
            try
            {
                var contentProvider = _serviceProvider.GetService(typeof(IContentProvider))
                    as IContentProvider;

                if (contentProvider != null)
                {
                    contentProvider.ShowContent(PANEL_ID, MENU_ITEM_NAME);
                    DebugLogger.Log("[IpsNotifModule] Панель показана");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка показа панели", ex);
            }
        }

        /// <summary>
        /// Создание панели уведомлений (callback)
        /// </summary>
        private FrameworkElement CreateNotificationPanel()
        {
            try
            {
                _notificationPanel = new NotificationPanel();
                DebugLogger.Log("[IpsNotifModule] Панель уведомлений создана");
                return _notificationPanel;
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка создания панели", ex);

                return new TextBlock
                {
                    Text = "Ошибка загрузки панели уведомлений",
                    Foreground = System.Windows.Media.Brushes.Red,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }
        }
    }
}
