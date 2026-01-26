using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Intermech.Bars;
using Intermech.Interfaces.Client;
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
    /// Реализует IPackage и ICommandTarget для интеграции с IPS PLM Client
    /// </summary>
    [Guid("B7E3F4A1-2D5C-4E6F-8A9B-1C2D3E4F5A6B")]
    public class IpsNotifModule : IPackage, ICommandTarget
    {
        private const string COMMAND_NAME = "IpsNotif.Settings";
        private ICommandState _commandState;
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
        /// Регистрация меню настроек в IPS
        /// </summary>
        private void RegisterSettingsMenu()
        {
            try
            {
                // Получаем BarManager
                var barManager = _serviceProvider.GetService(typeof(BarManager)) as BarManager;
                if (barManager == null)
                {
                    DebugLogger.Log("[IpsNotifModule] BarManager не найден");
                    return;
                }

                // Получаем ICommandManager
                var commandManager = _serviceProvider.GetService(typeof(ICommandManager)) as ICommandManager;
                if (commandManager == null)
                {
                    DebugLogger.Log("[IpsNotifModule] ICommandManager не найден");
                    return;
                }

                // Ищем меню "Настройка" в MenuBar
                ButtonItemBase settingsMenu = null;
                if (barManager.MenuBar != null)
                {
                    foreach (ButtonItemBase item in barManager.MenuBar.Items)
                    {
                        DebugLogger.Log($"[IpsNotifModule] Меню: {item.Text}");
                        if (item.Text == "Настройка" || item.Text == "Настройки")
                        {
                            settingsMenu = item;
                            break;
                        }
                    }
                }

                if (settingsMenu == null)
                {
                    DebugLogger.Log("[IpsNotifModule] Меню 'Настройка' не найдено, ищем 'Модули'...");

                    // Пробуем найти меню "Модули"
                    if (barManager.MenuBar != null)
                    {
                        foreach (ButtonItemBase item in barManager.MenuBar.Items)
                        {
                            if (item.Text == "Модули")
                            {
                                settingsMenu = item;
                                break;
                            }
                        }
                    }
                }

                if (settingsMenu == null)
                {
                    DebugLogger.Log("[IpsNotifModule] Подходящее меню не найдено");
                    return;
                }

                // Создаём кнопку
                var button = new ButtonItem
                {
                    CommandName = COMMAND_NAME,
                    Text = "Настройки уведомлений"
                };

                // Регистрируем команду
                _commandState = commandManager.Add(button);

                // Добавляем в меню
                // Пробуем разные способы добавления
                var itemsProperty = settingsMenu.GetType().GetProperty("Items");
                if (itemsProperty != null)
                {
                    var items = itemsProperty.GetValue(settingsMenu);
                    var addMethod = items?.GetType().GetMethod("Add", new[] { typeof(ButtonItemBase) });
                    if (addMethod != null)
                    {
                        addMethod.Invoke(items, new object[] { button });
                        DebugLogger.Log($"[IpsNotifModule] Кнопка добавлена в меню '{settingsMenu.Text}'");
                    }
                    else
                    {
                        // Пробуем Add с object
                        addMethod = items?.GetType().GetMethod("Add", new[] { typeof(object) });
                        if (addMethod != null)
                        {
                            addMethod.Invoke(items, new object[] { button });
                            DebugLogger.Log($"[IpsNotifModule] Кнопка добавлена в меню '{settingsMenu.Text}' (object)");
                        }
                    }
                }
                else
                {
                    DebugLogger.Log($"[IpsNotifModule] Свойство Items не найдено у '{settingsMenu.Text}'");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка регистрации меню", ex);
            }
        }

        #region ICommandTarget Implementation

        /// <summary>
        /// Обработка команды (ICommandTarget)
        /// </summary>
        public bool Execute(ICommandState commandState)
        {
            try
            {
                if (commandState.CommandName == COMMAND_NAME)
                {
                    DebugLogger.Log("[IpsNotifModule] Выполнение команды настроек");
                    ShowSettingsDialog();
                    return true; // Команда обработана
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка выполнения команды", ex);
            }
            return false; // Команда не обработана
        }

        /// <summary>
        /// Проверка состояния команды (ICommandTarget)
        /// </summary>
        public bool QueryStatus(ICommandState commandState)
        {
            if (commandState.CommandName == COMMAND_NAME)
            {
                // Команда всегда доступна
                commandState.Enabled = true;
                commandState.Visible = true;
                return true;
            }
            return false;
        }

        #endregion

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
