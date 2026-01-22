using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Intermech.Interfaces.Client;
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

                // Включаем отладочное логирование
                DebugLogger.IsEnabled = true;
                DebugLogger.Clear();
                DebugLogger.Log("========================================");
                DebugLogger.Log("[IpsNotifModule] Загрузка модуля...");

                // Инициализация сервисов
                ServiceProviderManager.Initialize(serviceProvider);

                // Настройка ToastManager
                ConfigureToastManager();

                // Подписка на уведомления (через INotificationService)
                StartNotificationListener();

                // Запуск собственного polling почты
                StartMailPolling();

                DebugLogger.Log("[IpsNotifModule] Модуль загружен успешно");

                // Тестовый Toast для проверки работы системы уведомлений
                ShowTestToast();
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

                // Останавливаем слушатели
                ServiceProviderManager.NotificationListener?.Stop();
                ServiceProviderManager.MailPollingService?.Stop();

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
                // TODO: Открыть панель уведомлений когда будет реализована интеграция с меню
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка обработки клика по Toast", ex);
            }
        }

        /// <summary>
        /// Запуск собственного polling почты
        /// </summary>
        private void StartMailPolling()
        {
            try
            {
                var settings = ServiceProviderManager.SettingsService;

                // Проверяем включен ли polling
                if (settings != null && !settings.PollingEnabled)
                {
                    DebugLogger.Log("[IpsNotifModule] MailPolling отключен в настройках");
                    return;
                }

                var polling = ServiceProviderManager.MailPollingService;
                if (polling == null)
                {
                    DebugLogger.Log("[IpsNotifModule] MailPollingService не создан");
                    return;
                }

                // Настраиваем интервал из настроек (или 60 сек по умолчанию)
                polling.IntervalSeconds = settings?.PollingIntervalSeconds ?? 60;

                // Подписываемся на события
                polling.OnNewMailDetected += OnNewMailDetected;
                polling.OnUnreadCountChanged += OnUnreadCountChanged;

                // Запускаем с небольшой задержкой (после полной загрузки IPS)
                System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                {
                    System.Threading.Thread.Sleep(5000); // 5 секунд задержка
                    try
                    {
                        polling.Start();
                        DebugLogger.Log("[IpsNotifModule] MailPollingService запущен");
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.LogError("[IpsNotifModule] Ошибка запуска MailPollingService", ex);
                    }
                });
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка настройки MailPollingService", ex);
            }
        }

        /// <summary>
        /// Обработчик обнаружения новой почты
        /// </summary>
        private void OnNewMailDetected(int newCount)
        {
            try
            {
                DebugLogger.Log($"[IpsNotifModule] Обнаружено новых сообщений: {newCount}");

                var notification = new NotificationItem
                {
                    ObjectId = DateTime.Now.Ticks,
                    Subject = newCount == 1 ? "Новое сообщение" : $"Новых сообщений: {newCount}",
                    Body = "У вас есть непрочитанная почта",
                    CreatedDate = DateTime.Now,
                    SenderName = "IPS PLM"
                };

                // Показываем Toast
                if (Application.Current != null)
                {
                    Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        ToastManager.Instance.Show(notification);
                    }));
                }
                else
                {
                    ToastManager.Instance.Show(notification);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка показа уведомления о новой почте", ex);
            }
        }

        /// <summary>
        /// Обработчик изменения количества непрочитанных
        /// </summary>
        private void OnUnreadCountChanged(long oldCount, long newCount)
        {
            DebugLogger.Log($"[IpsNotifModule] Количество непрочитанных изменилось: {oldCount} -> {newCount}");
        }

        /// <summary>
        /// Показать тестовый Toast при загрузке модуля
        /// </summary>
        private void ShowTestToast()
        {
            try
            {
                DebugLogger.Log("[IpsNotifModule] ShowTestToast вызван");

                var testNotification = new NotificationItem
                {
                    ObjectId = 0,
                    Subject = "IPS-Notif загружен",
                    Body = "Модуль уведомлений успешно загружен. Это тестовое сообщение.",
                    CreatedDate = DateTime.Now,
                    SenderName = "IPS-Notif"
                };

                if (Application.Current == null)
                {
                    DebugLogger.Log("[IpsNotifModule] Application.Current = null, показываем Toast напрямую");
                    ToastManager.Instance.Show(testNotification);
                    DebugLogger.Log("[IpsNotifModule] Тестовый Toast показан (напрямую)");
                }
                else
                {
                    DebugLogger.Log("[IpsNotifModule] Application.Current найден, используем Dispatcher");
                    Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            ToastManager.Instance.Show(testNotification);
                            DebugLogger.Log("[IpsNotifModule] Тестовый Toast показан (через Dispatcher)");
                        }
                        catch (Exception ex)
                        {
                            DebugLogger.LogError("[IpsNotifModule] Ошибка показа тестового Toast в Dispatcher", ex);
                        }
                    }), System.Windows.Threading.DispatcherPriority.Loaded);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка создания тестового Toast", ex);
            }
        }
    }
}
