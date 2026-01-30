using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Intermech.Bars;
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
    /// Упрощённая версия: отслеживает только счётчик непрочитанных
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

                if (DebugLogger.IsEnabled)
                {
                    DebugLogger.Clear();
                }

                DebugLogger.Log("========================================");
                DebugLogger.Log("[IpsNotifModule] Загрузка модуля v2 (упрощённый)...");

                // Настройка ToastManager
                ConfigureToastManager();

                // Запуск polling почты
                StartMailPolling();

                // Регистрация меню "Настройки уведомлений"
                RegisterSettingsMenu();

                DebugLogger.Log("[IpsNotifModule] Модуль загружен успешно");

                // Тестовый Toast при включённом логировании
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

                ServiceProviderManager.MailPollingService?.Stop();
                ToastManager.Instance.CloseAll();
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
                    autoClose: settings?.AutoCloseToast ?? false,
                    targetMonitor: settings?.TargetMonitor ?? MonitorSelection.Primary);

                ToastManager.Instance.OnNotificationClick += OnToastClicked;
                ToastManager.Instance.OnSettingsRequested += ShowSettingsDialog;

                DebugLogger.Log("[IpsNotifModule] ToastManager настроен");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка настройки ToastManager", ex);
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

                // Открываем почту IPS через CheckMailService.GoToMail()
                OpenMailView();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка обработки клика по Toast", ex);
            }
        }

        /// <summary>
        /// Открыть окно почты IPS
        /// </summary>
        private void OpenMailView()
        {
            try
            {
                var workflowAssembly = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(a => a.GetName().Name == "Intermech.Workflow.Client");

                if (workflowAssembly == null)
                {
                    DebugLogger.Log("[OpenMailView] Сборка Intermech.Workflow.Client не найдена");
                    return;
                }

                var checkMailServiceType = workflowAssembly.GetType("Intermech.Workflow.Client.CheckMailService");
                if (checkMailServiceType == null)
                {
                    DebugLogger.Log("[OpenMailView] Тип CheckMailService не найден");
                    return;
                }

                object checkMailService = null;

                // Способ 1: Через ServiceProvider
                checkMailService = _serviceProvider?.GetService(checkMailServiceType);

                // Способ 2: Ищем статическое свойство Instance или Default
                if (checkMailService == null)
                {
                    var instanceProp = checkMailServiceType.GetProperty("Instance",
                        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public);
                    if (instanceProp != null)
                    {
                        checkMailService = instanceProp.GetValue(null);
                        DebugLogger.Log("[OpenMailView] Получен через Instance");
                    }
                }

                // Способ 3: Ищем статическое поле
                if (checkMailService == null)
                {
                    var fields = checkMailServiceType.GetFields(
                        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                    foreach (var field in fields)
                    {
                        if (field.FieldType == checkMailServiceType || field.FieldType.Name.Contains("CheckMail"))
                        {
                            checkMailService = field.GetValue(null);
                            if (checkMailService != null)
                            {
                                DebugLogger.Log($"[OpenMailView] Получен через поле {field.Name}");
                                break;
                            }
                        }
                    }
                }

                // Способ 4: Создаём новый экземпляр и вызываем статический метод
                if (checkMailService == null)
                {
                    // Пробуем вызвать GoToMail как статический метод
                    var goToMailStatic = checkMailServiceType.GetMethod("GoToMail",
                        System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public);
                    if (goToMailStatic != null)
                    {
                        goToMailStatic.Invoke(null, null);
                        DebugLogger.Log("[OpenMailView] GoToMail() вызван как статический метод");
                        return;
                    }

                    // Пробуем создать экземпляр
                    var ctor = checkMailServiceType.GetConstructor(Type.EmptyTypes);
                    if (ctor != null)
                    {
                        checkMailService = ctor.Invoke(null);
                        DebugLogger.Log("[OpenMailView] Создан новый экземпляр");
                    }
                }

                if (checkMailService == null)
                {
                    DebugLogger.Log("[OpenMailView] Не удалось получить CheckMailService");
                    return;
                }

                // Вызываем GoToMail()
                var goToMailMethod = checkMailServiceType.GetMethod("GoToMail",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public);
                if (goToMailMethod != null)
                {
                    goToMailMethod.Invoke(checkMailService, null);
                    DebugLogger.Log("[OpenMailView] GoToMail() вызван успешно");
                }
                else
                {
                    DebugLogger.Log("[OpenMailView] Метод GoToMail не найден");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[OpenMailView]", ex);
            }
        }

        /// <summary>
        /// Запуск polling почты (упрощённый)
        /// </summary>
        private void StartMailPolling()
        {
            try
            {
                var settings = ServiceProviderManager.SettingsService;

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

                // Настраиваем интервал
                polling.IntervalSeconds = settings?.PollingIntervalSeconds ?? 30;

                // Подписываемся только на простые события
                polling.OnNewMailDetected += OnNewMailDetected;
                polling.OnUnreadCountChanged += OnUnreadCountChanged;

                // Инициализируем UI контекст (мы в UI потоке)
                polling.InitializeUIContext();

                // Запускаем с задержкой
                System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                {
                    System.Threading.Thread.Sleep(5000);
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
                DebugLogger.Log($"[IpsNotifModule] Новых сообщений: {newCount}");

                // Пробуем получить детали непрочитанных писем
                var polling = ServiceProviderManager.MailPollingService;
                var unreadMails = polling?.GetUnreadMails(5);

                if (unreadMails != null && unreadMails.Count > 0)
                {
                    // Показываем уведомление для каждого нового письма (до 3)
                    int shown = 0;
                    foreach (var mail in unreadMails)
                    {
                        if (shown >= 3) break;

                        var notification = new NotificationItem
                        {
                            ObjectId = mail.ObjectId,
                            Subject = string.IsNullOrEmpty(mail.Caption) ? "Новое сообщение" : mail.Caption,
                            Body = mail.Body ?? "",
                            CreatedDate = mail.CreatedDate,
                            SenderName = mail.SenderName ?? "IPS PLM"
                        };

                        ToastManager.Instance.Show(notification);
                        shown++;

                        DebugLogger.Log($"[IpsNotifModule] Toast показан: {notification.Subject}");
                    }
                }
                else
                {
                    // Fallback - простое уведомление
                    string subject;
                    string body;

                    if (newCount == 1)
                    {
                        subject = "Новое сообщение";
                        body = "У вас есть непрочитанное сообщение";
                    }
                    else
                    {
                        subject = $"Новых сообщений: {newCount}";
                        body = "У вас есть непрочитанная почта";
                    }

                    var notification = new NotificationItem
                    {
                        ObjectId = DateTime.Now.Ticks,
                        Subject = subject,
                        Body = body,
                        CreatedDate = DateTime.Now,
                        SenderName = "IPS PLM"
                    };

                    ToastManager.Instance.Show(notification);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка показа уведомления", ex);
            }
        }

        /// <summary>
        /// Обработчик изменения количества непрочитанных
        /// </summary>
        private void OnUnreadCountChanged(long oldCount, long newCount)
        {
            DebugLogger.Log($"[IpsNotifModule] Счётчик: {oldCount} -> {newCount}");
        }

        /// <summary>
        /// Показать тестовый Toast
        /// </summary>
        private void ShowTestToast()
        {
            try
            {
                var testNotification = new NotificationItem
                {
                    ObjectId = 0,
                    Subject = "Уведомления активны",
                    Body = "Модуль уведомлений IPS-Notif успешно запущен",
                    CreatedDate = DateTime.Now,
                    SenderName = "IPS-Notif"
                };

                ToastManager.Instance.Show(testNotification);
                DebugLogger.Log("[IpsNotifModule] Тестовый Toast показан");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка тестового Toast", ex);
            }
        }

        /// <summary>
        /// Регистрация меню настроек
        /// </summary>
        private void RegisterSettingsMenu()
        {
            try
            {
                var barManager = _serviceProvider.GetService(typeof(BarManager)) as BarManager;
                if (barManager == null || barManager.MenuBar == null)
                {
                    DebugLogger.Log("[IpsNotifModule] BarManager не найден");
                    return;
                }

                // Ищем меню "Настройка" или "Модули"
                MenuBarItem targetMenu = null;
                foreach (MenuBarItem item in barManager.MenuBar.Items)
                {
                    if (item.Text.Contains("Настрой") || item.Text.Contains("Модули"))
                    {
                        targetMenu = item;
                        break;
                    }
                }

                if (targetMenu == null)
                {
                    DebugLogger.Log("[IpsNotifModule] Подходящее меню не найдено");
                    return;
                }

                var button = new MenuButtonItem("Настройки уведомлений (IPS-Notif)");
                button.Click += (sender, e) => ShowSettingsDialog();
                targetMenu.Items.Add(button);

                DebugLogger.Log($"[IpsNotifModule] Кнопка добавлена в меню '{targetMenu.Text}'");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка регистрации меню", ex);
            }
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
                    ApplySettings();
                    DebugLogger.Log("[IpsNotifModule] Настройки применены");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка открытия настроек", ex);
                MessageBox.Show($"Ошибка открытия настроек:\n{ex.Message}", "Ошибка",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>
        /// Применить настройки
        /// </summary>
        private void ApplySettings()
        {
            var settings = ServiceProviderManager.SettingsService;

            DebugLogger.IsEnabled = settings.DebugLoggingEnabled;

            ToastManager.Instance.UpdateSettings(
                enabled: settings.ToastEnabled,
                maxToasts: settings.MaxToastCount,
                durationSeconds: settings.ToastDurationSeconds,
                soundEnabled: settings.SoundEnabled,
                position: settings.ToastPosition,
                autoClose: settings.AutoCloseToast,
                targetMonitor: settings.TargetMonitor);

            var polling = ServiceProviderManager.MailPollingService;
            if (polling != null)
            {
                polling.IntervalSeconds = settings.PollingIntervalSeconds;
            }
        }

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
