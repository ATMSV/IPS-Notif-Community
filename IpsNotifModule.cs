using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Intermech.Interfaces.Plugins;
using IPS_Notif.Entities;
using IPS_Notif.Helpers;
using IPS_Notif.Services;
using IPS_Notif.UI.Settings;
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

                // Инициализация сервисов
                ServiceProviderManager.Initialize(serviceProvider);

                // Применяем настройки логирования
                var settings = ServiceProviderManager.SettingsService;
                DebugLogger.IsEnabled = settings?.DebugLoggingEnabled ?? false;

                // При первом запуске включаем логирование для отладки
                if (DebugLogger.IsEnabled)
                {
                    DebugLogger.Clear();
                }

                DebugLogger.Log("========================================");
                DebugLogger.Log("[IpsNotifModule] Загрузка модуля...");

                // Настройка ToastManager
                ConfigureToastManager();

                // Подписка на уведомления (через INotificationService) - ОТКЛЮЧЕНО
                StartNotificationListener();

                // Запуск собственного polling почты
                StartMailPolling();

                // Регистрация меню "Настройки уведомлений"
                RegisterSettingsMenu();

                DebugLogger.Log("[IpsNotifModule] Модуль загружен успешно");

                // Тестовый Toast для проверки работы системы уведомлений (только если включено логирование)
                if (settings?.DebugLoggingEnabled == true)
                {
                    ShowTestToast();
                }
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
                    soundEnabled: settings?.SoundEnabled ?? true,
                    position: settings?.ToastPosition ?? ToastPosition.BottomRight,
                    autoClose: settings?.AutoCloseToast ?? false);

                // Подписка на клик по Toast
                ToastManager.Instance.OnNotificationClick += OnToastClicked;

                // Подписка на правый клик (открытие настроек)
                ToastManager.Instance.OnSettingsRequested += ShowSettingsDialog;

                DebugLogger.Log("[IpsNotifModule] ToastManager настроен");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка настройки ToastManager", ex);
            }
        }

        /// <summary>
        /// Запуск слушателя уведомлений (ОТКЛЮЧЕН - вызывает конфликты с IPS)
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

                // Запуск (подписки на события IPS отключены внутри)
                listener.Start(_serviceProvider);

                DebugLogger.Log("[IpsNotifModule] NotificationListener запущен");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка запуска NotificationListener", ex);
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
                // TODO: Открыть почту IPS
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

                // WinForms - показываем Toast напрямую
                ToastManager.Instance.Show(notification);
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

                // WinForms - показываем Toast напрямую
                ToastManager.Instance.Show(testNotification);
                DebugLogger.Log("[IpsNotifModule] Тестовый Toast показан");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка создания тестового Toast", ex);
            }
        }

        /// <summary>
        /// Регистрация меню настроек (через рефлексию для совместимости)
        /// </summary>
        private void RegisterSettingsMenu()
        {
            try
            {
                // Пробуем найти BarManager через рефлексию
                var barManagerType = Type.GetType("Intermech.Bars.BarManager, Intermech.Bars");
                if (barManagerType == null)
                {
                    // Ищем в загруженных сборках
                    foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        barManagerType = asm.GetType("Intermech.Bars.BarManager");
                        if (barManagerType != null) break;
                    }
                }

                if (barManagerType == null)
                {
                    DebugLogger.Log("[IpsNotifModule] Тип BarManager не найден - меню не добавлено");
                    DebugLogger.Log("[IpsNotifModule] Настройки доступны через правый клик по уведомлению");
                    return;
                }

                var barManager = _serviceProvider.GetService(barManagerType);
                if (barManager == null)
                {
                    DebugLogger.Log("[IpsNotifModule] BarManager не найден в сервисах");
                    return;
                }

                // Получаем Items
                var itemsProp = barManagerType.GetProperty("Items");
                if (itemsProp == null)
                {
                    DebugLogger.Log("[IpsNotifModule] Свойство Items не найдено");
                    return;
                }

                var items = itemsProp.GetValue(barManager) as System.Collections.IEnumerable;
                if (items == null)
                {
                    DebugLogger.Log("[IpsNotifModule] Items пусто");
                    return;
                }

                // Ищем меню "Модули"
                object modulesMenu = null;
                var barSubItemType = barManagerType.Assembly.GetType("Intermech.Bars.BarSubItem");

                foreach (var item in items)
                {
                    if (barSubItemType != null && barSubItemType.IsInstanceOfType(item))
                    {
                        var contentProp = item.GetType().GetProperty("Content");
                        var content = contentProp?.GetValue(item)?.ToString();
                        if (content == "Модули")
                        {
                            modulesMenu = item;
                            break;
                        }
                    }
                }

                if (modulesMenu == null)
                {
                    DebugLogger.Log("[IpsNotifModule] Меню 'Модули' не найдено");
                    return;
                }

                // Создаём пункт меню
                var barButtonItemType = barManagerType.Assembly.GetType("Intermech.Bars.BarButtonItem");
                if (barButtonItemType == null)
                {
                    DebugLogger.Log("[IpsNotifModule] Тип BarButtonItem не найден");
                    return;
                }

                var menuItem = Activator.CreateInstance(barButtonItemType);
                var contentPropBtn = barButtonItemType.GetProperty("Content");
                contentPropBtn?.SetValue(menuItem, "Настройки уведомлений");

                // Подписываемся на клик
                var itemClickEvent = barButtonItemType.GetEvent("ItemClick");
                if (itemClickEvent != null)
                {
                    var handler = Delegate.CreateDelegate(
                        itemClickEvent.EventHandlerType,
                        this,
                        typeof(IpsNotifModule).GetMethod("OnSettingsMenuClick",
                            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance));
                    itemClickEvent.AddEventHandler(menuItem, handler);
                }

                // Добавляем в меню
                var menuItemsProp = modulesMenu.GetType().GetProperty("Items");
                var menuItems = menuItemsProp?.GetValue(modulesMenu);
                var addMethod = menuItems?.GetType().GetMethod("Add", new[] { barButtonItemType });
                addMethod?.Invoke(menuItems, new[] { menuItem });

                DebugLogger.Log("[IpsNotifModule] Меню 'Настройки уведомлений' добавлено");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка регистрации меню", ex);
                DebugLogger.Log("[IpsNotifModule] Настройки доступны через правый клик по уведомлению");
            }
        }

        /// <summary>
        /// Обработчик клика по меню настроек
        /// </summary>
        private void OnSettingsMenuClick(object sender, EventArgs e)
        {
            ShowSettingsDialog();
        }

        /// <summary>
        /// Показать диалог настроек
        /// </summary>
        private void ShowSettingsDialog()
        {
            try
            {
                DebugLogger.Log("[IpsNotifModule] Открытие настроек...");

                var settings = ServiceProviderManager.SettingsService;
                var form = new SettingsForm(settings);

                // Обработка тестового Toast
                form.OnTestToastRequested += (position, duration, sound) =>
                {
                    var testNotification = new NotificationItem
                    {
                        ObjectId = DateTime.Now.Ticks,
                        Subject = "Тестовое уведомление",
                        Body = $"Позиция: {GetPositionName(position)}, Автозакрытие: {(duration > 0 ? duration + " сек" : "нет")}",
                        CreatedDate = DateTime.Now,
                        SenderName = "IPS-Notif"
                    };

                    // Временно применяем настройки для теста
                    ToastManager.Instance.UpdateSettings(
                        enabled: true,
                        maxToasts: 3,
                        durationSeconds: duration,
                        soundEnabled: sound,
                        position: position,
                        autoClose: duration > 0);

                    ToastManager.Instance.Show(testNotification);
                };

                if (form.ShowDialog() == DialogResult.OK)
                {
                    // Применяем новые настройки
                    ApplySettings();
                    DebugLogger.Log("[IpsNotifModule] Настройки применены");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка открытия настроек", ex);
                MessageBox.Show(
                    $"Ошибка открытия настроек:\n{ex.Message}",
                    "Ошибка",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        /// <summary>
        /// Применить настройки
        /// </summary>
        private void ApplySettings()
        {
            var settings = ServiceProviderManager.SettingsService;

            // Обновляем логирование
            DebugLogger.IsEnabled = settings.DebugLoggingEnabled;

            // Обновляем ToastManager
            ToastManager.Instance.UpdateSettings(
                enabled: settings.ToastEnabled,
                maxToasts: settings.MaxToastCount,
                durationSeconds: settings.ToastDurationSeconds,
                soundEnabled: settings.SoundEnabled,
                position: settings.ToastPosition,
                autoClose: settings.AutoCloseToast);

            // Обновляем интервал polling
            var polling = ServiceProviderManager.MailPollingService;
            if (polling != null)
            {
                polling.IntervalSeconds = settings.PollingIntervalSeconds;
            }
        }

        /// <summary>
        /// Получить название позиции
        /// </summary>
        private string GetPositionName(ToastPosition position)
        {
            switch (position)
            {
                case ToastPosition.TopLeft: return "Сверху слева";
                case ToastPosition.TopRight: return "Сверху справа";
                case ToastPosition.BottomLeft: return "Снизу слева";
                case ToastPosition.BottomRight: return "Снизу справа";
                default: return position.ToString();
            }
        }
    }
}
