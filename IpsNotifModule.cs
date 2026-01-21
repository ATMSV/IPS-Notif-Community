using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Intermech.Bars;
using Intermech.Interfaces.Plugins;
using Intermech.Navigator;
using Intermech.Navigator.Interfaces;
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

                // Регистрация в меню
                RegisterMenuItem();

                // Регистрация callback для восстановления панели
                RegisterContentCallback();

                // Настройка ToastManager
                ConfigureToastManager();

                // Подписка на уведомления
                StartNotificationListener();

                DebugLogger.Log("[IpsNotifModule] Модуль загружен успешно");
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
        /// Регистрация пункта меню
        /// </summary>
        private void RegisterMenuItem()
        {
            try
            {
                // Пробуем получить BarManager из IPS
                var barManager = _serviceProvider.GetService(typeof(BarManager)) as BarManager;
                if (barManager == null)
                {
                    DebugLogger.Log("[IpsNotifModule] BarManager не найден, меню не будет зарегистрировано");
                    return;
                }

                // Ищем меню "Модули"
                BarSubItem modulesMenu = null;
                foreach (var item in barManager.Items)
                {
                    if (item is BarSubItem subItem)
                    {
                        var content = subItem.Content?.ToString();
                        if (content == "Модули" || content == "Modules")
                        {
                            modulesMenu = subItem;
                            break;
                        }
                    }
                }

                if (modulesMenu == null)
                {
                    DebugLogger.Log("[IpsNotifModule] Меню 'Модули' не найдено");
                    return;
                }

                // Создаем пункт меню
                var menuItem = new BarButtonItem
                {
                    Content = MENU_ITEM_NAME,
                    Description = "Панель уведомлений IPS PLM"
                };
                menuItem.ItemClick += ShowNotificationPanel_Click;

                modulesMenu.Items.Add(menuItem);

                DebugLogger.Log("[IpsNotifModule] Пункт меню зарегистрирован");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка регистрации меню", ex);
            }
        }

        /// <summary>
        /// Регистрация ContentCallback для восстановления панели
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

                // Открываем панель уведомлений
                ShowNotificationPanel();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка обработки клика по Toast", ex);
            }
        }

        /// <summary>
        /// Обработчик клика по пункту меню
        /// </summary>
        private void ShowNotificationPanel_Click(object sender, EventArgs e)
        {
            ShowNotificationPanel();
        }

        /// <summary>
        /// Показать панель уведомлений
        /// </summary>
        private void ShowNotificationPanel()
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

                // Подписка на открытие объекта
                _notificationPanel.OnOpenObject += OpenObjectInIps;

                DebugLogger.Log("[IpsNotifModule] Панель уведомлений создана");

                return _notificationPanel;
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка создания панели", ex);

                // Возвращаем заглушку
                return new TextBlock
                {
                    Text = "Ошибка загрузки панели уведомлений",
                    Foreground = System.Windows.Media.Brushes.Red,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }
        }

        /// <summary>
        /// Открыть объект в IPS PLM
        /// </summary>
        private void OpenObjectInIps(long objectId)
        {
            try
            {
                DebugLogger.Log($"[IpsNotifModule] Открытие объекта {objectId} в IPS...");

                // Используем INavigatorService для открытия объекта
                var navigatorService = _serviceProvider.GetService(typeof(INavigatorService))
                    as INavigatorService;

                if (navigatorService != null)
                {
                    navigatorService.SelectObject(objectId);
                    DebugLogger.Log($"[IpsNotifModule] Объект {objectId} выбран");
                }
                else
                {
                    DebugLogger.Log("[IpsNotifModule] INavigatorService не найден");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError($"[IpsNotifModule] Ошибка открытия объекта {objectId}", ex);
            }
        }
    }
}
