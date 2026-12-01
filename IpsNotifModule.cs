using System;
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
    [Guid("B7E3F4A1-2D5C-4E6F-8A9B-1C2D3E4F5A6B")]
    public class IpsNotifModule : IPackage
    {
        private IServiceProvider _serviceProvider;
        private SettingsService _settings;
        private MailPollingService _polling;
        private ToastManager _toasts;
        private MenuBarItem _settingsMenu;
        private MenuButtonItem _settingsButton;
        private SettingsForm _settingsForm;

        public string Name => "IPS-Notif";

        public void Load(IServiceProvider serviceProvider)
        {
            if (_serviceProvider != null)
                return;

            try
            {
                _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
                _settings = new SettingsService();
                _polling = new MailPollingService(serviceProvider);
                DebugLogger.IsEnabled = _settings.Current.DebugLoggingEnabled;
                _toasts = new ToastManager();
                _toasts.OnNotificationClick += OnToastClicked;
                _toasts.OnSettingsRequested += ShowSettingsDialog;
                _polling.NewMailDetected += _toasts.Show;

                RegisterSettingsMenu();
                ApplySettings();
                DebugLogger.Log("[IpsNotifModule] Модуль загружен");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка загрузки модуля", ex);
                Unload();
            }
        }

        public void Unload()
        {
            if (_serviceProvider == null)
                return;

            _serviceProvider = null;
            if (_polling != null)
            {
                if (_toasts != null)
                    _polling.NewMailDetected -= _toasts.Show;
                _polling.Dispose();
                _polling = null;
            }
            _settings = null;

            if (_settingsButton != null)
            {
                _settingsButton.Click -= OnSettingsClicked;
                try
                {
                    _settingsMenu.Items.Remove(_settingsButton);
                }
                catch (Exception ex)
                {
                    DebugLogger.LogError("[IpsNotifModule] Ошибка удаления пункта настроек", ex);
                }

                _settingsButton = null;
                _settingsMenu = null;
            }

            try
            {
                _settingsForm?.Close();
            }
            finally
            {
                if (_toasts != null)
                {
                    _toasts.OnNotificationClick -= OnToastClicked;
                    _toasts.OnSettingsRequested -= ShowSettingsDialog;
                    _toasts.CloseAll();
                    _toasts = null;
                }
            }

            DebugLogger.Log("[IpsNotifModule] Модуль выгружен");
            DebugLogger.IsEnabled = false;
        }

        private void OnToastClicked(NotificationItem notification)
        {
            _polling?.GoToMail();
        }

        private void RegisterSettingsMenu()
        {
            var barManager = _serviceProvider.GetService(typeof(BarManager)) as BarManager;
            if (barManager?.MenuBar == null)
            {
                DebugLogger.Log("[IpsNotifModule] BarManager не найден");
                return;
            }

            foreach (MenuBarItem item in barManager.MenuBar.Items)
            {
                if (item.Text?.Contains("Настрой") == true || item.Text?.Contains("Модули") == true)
                {
                    _settingsMenu = item;
                    _settingsButton = new MenuButtonItem("Настройки уведомлений (IPS-Notif)");
                    _settingsButton.Click += OnSettingsClicked;
                    _settingsMenu.Items.Add(_settingsButton);
                    return;
                }
            }

            DebugLogger.Log("[IpsNotifModule] Подходящее меню не найдено");
        }

        private void OnSettingsClicked(object sender, EventArgs e)
        {
            ShowSettingsDialog();
        }

        private void ShowSettingsDialog()
        {
            if (_serviceProvider == null || _settingsForm != null)
                return;

            try
            {
                using (var form = new SettingsForm(_settings))
                {
                    _settingsForm = form;
                    form.OnTestToastRequested += ShowTestToast;
                    if (form.ShowDialog() == DialogResult.OK && _serviceProvider != null)
                        ApplySettings();
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsNotifModule] Ошибка открытия настроек", ex);
                MessageBox.Show($"Ошибка открытия настроек:\n{ex.Message}", "Ошибка",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _settingsForm = null;
            }
        }

        private void ShowTestToast(ToastPosition position, int duration, bool sound, MonitorSelection monitor)
        {
            var notification = new NotificationItem
            {
                Subject = "Тестовое уведомление",
                Body = duration > 0 ? $"Автозакрытие через {duration} сек." : "Автозакрытие выключено",
                CreatedDate = DateTime.Now,
                SenderName = "IPS-Notif"
            };

            _toasts.ShowPreview(notification, position, duration, sound, monitor);
        }

        private void ApplySettings()
        {
            var settings = _settings.Current;
            DebugLogger.IsEnabled = settings.DebugLoggingEnabled;

            _toasts.UpdateSettings(
                settings.ToastEnabled,
                settings.MaxToastCount,
                settings.ToastDurationSeconds,
                settings.SoundEnabled,
                settings.ToastPosition,
                settings.AutoCloseToast,
                settings.TargetMonitor);

            _polling.IntervalSeconds = settings.PollingIntervalSeconds;
            if (settings.PollingEnabled)
                _polling.Start();
            else
                _polling.Stop();
        }
    }
}
