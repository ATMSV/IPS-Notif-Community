using System;
using System.Drawing;
using System.Windows.Forms;
using IPS_Notif.Helpers;
using IPS_Notif.Services;

namespace IPS_Notif.UI.Settings
{
    /// <summary>
    /// Форма настроек IPS-Notif
    /// </summary>
    internal sealed class SettingsForm : Form
    {
        private readonly SettingsService _settings;

        // Контролы
        private CheckBox _chkToastEnabled;
        private CheckBox _chkSoundEnabled;
        private CheckBox _chkAutoClose;
        private NumericUpDown _numDuration;
        private ComboBox _cmbPosition;
        private ComboBox _cmbMonitor;
        private NumericUpDown _numPollingInterval;
        private NumericUpDown _numMaxToasts;
        private CheckBox _chkDebugLogging;
        private Button _btnSave;
        private Button _btnCancel;
        private Button _btnTestToast;

        public SettingsForm(SettingsService settings)
        {
            _settings = settings;
            InitializeForm();
            InitializeControls();
            LoadSettings();
        }

        private void InitializeForm()
        {
            Text = "Настройки уведомлений IPS-Notif";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(420, 440);
            BackColor = Color.FromArgb(240, 240, 240);
            Font = new Font("Segoe UI", 9);
        }

        private void InitializeControls()
        {
            int y = 20;
            int rowHeight = 32;

            // === Группа: Уведомления ===
            var grpNotifications = new GroupBox
            {
                Text = "Уведомления",
                Location = new Point(10, y),
                Size = new Size(385, 175)
            };
            Controls.Add(grpNotifications);

            int gy = 25;

            // Включить уведомления
            _chkToastEnabled = new CheckBox
            {
                Text = "Включить уведомления",
                Location = new Point(15, gy),
                Size = new Size(200, 24),
                Checked = true
            };
            grpNotifications.Controls.Add(_chkToastEnabled);
            gy += rowHeight;

            // Звук
            _chkSoundEnabled = new CheckBox
            {
                Text = "Звук уведомления",
                Location = new Point(15, gy),
                Size = new Size(200, 24),
                Checked = true
            };
            grpNotifications.Controls.Add(_chkSoundEnabled);
            gy += rowHeight;

            // Автозакрытие
            _chkAutoClose = new CheckBox
            {
                Text = "Автозакрытие через:",
                Location = new Point(15, gy),
                Size = new Size(160, 24),
                Checked = false
            };
            _chkAutoClose.CheckedChanged += ChkAutoClose_CheckedChanged;
            grpNotifications.Controls.Add(_chkAutoClose);

            _numDuration = new NumericUpDown
            {
                Location = new Point(180, gy),
                Size = new Size(60, 24),
                Minimum = NotifSettings.MinDurationSeconds,
                Maximum = NotifSettings.MaxDurationSeconds,
                Value = 5,
                Enabled = false
            };
            grpNotifications.Controls.Add(_numDuration);

            var lblSec = new Label
            {
                Text = "сек",
                Location = new Point(245, gy + 3),
                Size = new Size(30, 20)
            };
            grpNotifications.Controls.Add(lblSec);
            gy += rowHeight;

            // Позиция
            var lblPosition = new Label
            {
                Text = "Позиция на экране:",
                Location = new Point(15, gy + 3),
                Size = new Size(140, 20)
            };
            grpNotifications.Controls.Add(lblPosition);

            _cmbPosition = new ComboBox
            {
                Location = new Point(180, gy),
                Size = new Size(180, 24),
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            _cmbPosition.Items.AddRange(new object[]
            {
                "Справа снизу",
                "Слева снизу",
                "Справа сверху",
                "Слева сверху"
            });
            _cmbPosition.SelectedIndex = 0;
            grpNotifications.Controls.Add(_cmbPosition);
            gy += rowHeight;

            // Выбор монитора
            var lblMonitor = new Label
            {
                Text = "Монитор:",
                Location = new Point(15, gy + 3),
                Size = new Size(140, 20)
            };
            grpNotifications.Controls.Add(lblMonitor);

            _cmbMonitor = new ComboBox
            {
                Location = new Point(180, gy),
                Size = new Size(180, 24),
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            PopulateMonitorComboBox();
            grpNotifications.Controls.Add(_cmbMonitor);

            y += 185;

            // === Группа: Проверка почты ===
            var grpPolling = new GroupBox
            {
                Text = "Проверка почты",
                Location = new Point(10, y),
                Size = new Size(385, 75)
            };
            Controls.Add(grpPolling);

            gy = 25;

            // Интервал проверки
            var lblInterval = new Label
            {
                Text = "Интервал проверки:",
                Location = new Point(15, gy + 3),
                Size = new Size(140, 20)
            };
            grpPolling.Controls.Add(lblInterval);

            _numPollingInterval = new NumericUpDown
            {
                Location = new Point(180, gy),
                Size = new Size(60, 24),
                Minimum = NotifSettings.MinPollingSeconds,
                Maximum = NotifSettings.MaxPollingSeconds,
                Value = NotifSettings.DefaultPollingSeconds
            };
            grpPolling.Controls.Add(_numPollingInterval);

            var lblSecInterval = new Label
            {
                Text = $"сек ({NotifSettings.MinPollingSeconds}–{NotifSettings.MaxPollingSeconds})",
                Location = new Point(245, gy + 3),
                Size = new Size(100, 20)
            };
            grpPolling.Controls.Add(lblSecInterval);
            gy += rowHeight;

            // Макс. Toast
            var lblMaxToasts = new Label
            {
                Text = "Макс. уведомлений:",
                Location = new Point(15, gy + 3),
                Size = new Size(140, 20)
            };
            grpPolling.Controls.Add(lblMaxToasts);

            _numMaxToasts = new NumericUpDown
            {
                Location = new Point(180, gy),
                Size = new Size(60, 24),
                Minimum = NotifSettings.MinToastCount,
                Maximum = NotifSettings.MaxAllowedToastCount,
                Value = 3
            };
            grpPolling.Controls.Add(_numMaxToasts);

            y += 85;

            // === Группа: Отладка ===
            var grpDebug = new GroupBox
            {
                Text = "Отладка",
                Location = new Point(10, y),
                Size = new Size(385, 55)
            };
            Controls.Add(grpDebug);

            _chkDebugLogging = new CheckBox
            {
                Text = "Включить логирование (файл на рабочем столе)",
                Location = new Point(15, 22),
                Size = new Size(350, 24),
                Checked = false
            };
            grpDebug.Controls.Add(_chkDebugLogging);

            y += 65;

            // === Кнопки ===
            _btnTestToast = new Button
            {
                Text = "Тестовое уведомление",
                Location = new Point(10, y + 10),
                Size = new Size(150, 30)
            };
            _btnTestToast.Click += BtnTestToast_Click;
            Controls.Add(_btnTestToast);

            _btnSave = new Button
            {
                Text = "Сохранить",
                Location = new Point(205, y + 10),
                Size = new Size(90, 30),
                DialogResult = DialogResult.OK
            };
            _btnSave.Click += BtnSave_Click;
            Controls.Add(_btnSave);

            _btnCancel = new Button
            {
                Text = "Отмена",
                Location = new Point(305, y + 10),
                Size = new Size(90, 30),
                DialogResult = DialogResult.Cancel
            };
            Controls.Add(_btnCancel);

            AcceptButton = _btnSave;
            CancelButton = _btnCancel;
        }

        private void ChkAutoClose_CheckedChanged(object sender, EventArgs e)
        {
            _numDuration.Enabled = _chkAutoClose.Checked;
        }

        private void PopulateMonitorComboBox()
        {
            _cmbMonitor.Items.Clear();
            _cmbMonitor.Items.Add("Основной монитор");
            _cmbMonitor.Items.Add("Монитор с курсором");

            // Добавляем конкретные мониторы
            var screens = Screen.AllScreens;
            for (int i = 0; i < screens.Length && i < 4; i++)
            {
                var screen = screens[i];
                string name = screen.Primary ? $"Монитор {i + 1} (основной)" : $"Монитор {i + 1}";
                name += $" [{screen.Bounds.Width}x{screen.Bounds.Height}]";
                _cmbMonitor.Items.Add(name);
            }

            _cmbMonitor.SelectedIndex = 0;
        }

        private void LoadSettings()
        {
            var settings = _settings.Current;
            _chkToastEnabled.Checked = settings.ToastEnabled;
            _chkSoundEnabled.Checked = settings.SoundEnabled;
            _chkAutoClose.Checked = settings.AutoCloseToast;
            _numDuration.Value = settings.ToastDurationSeconds;
            _numDuration.Enabled = _chkAutoClose.Checked;
            _cmbPosition.SelectedIndex = (int)settings.ToastPosition;
            _numPollingInterval.Value = settings.PollingIntervalSeconds;
            _numMaxToasts.Value = settings.MaxToastCount;
            _chkDebugLogging.Checked = settings.DebugLoggingEnabled;

            // Монитор
            int monitorIndex = (int)settings.TargetMonitor;
            if (monitorIndex >= 0 && monitorIndex < _cmbMonitor.Items.Count)
            {
                _cmbMonitor.SelectedIndex = monitorIndex;
            }
            else
            {
                _cmbMonitor.SelectedIndex = 0;
            }
        }

        private void BtnSave_Click(object sender, EventArgs e)
        {
            try
            {
                _settings.Save(new NotifSettings
                {
                    ToastEnabled = _chkToastEnabled.Checked,
                    SoundEnabled = _chkSoundEnabled.Checked,
                    AutoCloseToast = _chkAutoClose.Checked,
                    ToastDurationSeconds = (int)_numDuration.Value,
                    ToastPosition = (ToastPosition)_cmbPosition.SelectedIndex,
                    TargetMonitor = (MonitorSelection)_cmbMonitor.SelectedIndex,
                    PollingIntervalSeconds = (int)_numPollingInterval.Value,
                    MaxToastCount = (int)_numMaxToasts.Value,
                    DebugLoggingEnabled = _chkDebugLogging.Checked,
                    HistoryDays = _settings.Current.HistoryDays,
                    PollingEnabled = _settings.Current.PollingEnabled
                });

                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[SettingsForm] Ошибка сохранения", ex);
                MessageBox.Show(
                    $"Ошибка сохранения настроек:\n{ex.Message}",
                    "Ошибка",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        private void BtnTestToast_Click(object sender, EventArgs e)
        {
            try
            {
                // Применяем текущие настройки для теста
                var position = (ToastPosition)_cmbPosition.SelectedIndex;
                var autoClose = _chkAutoClose.Checked;
                var duration = (int)_numDuration.Value;
                var sound = _chkSoundEnabled.Checked;

                // Вызываем событие для показа тестового Toast
                var monitor = (MonitorSelection)_cmbMonitor.SelectedIndex;
                OnTestToastRequested?.Invoke(position, autoClose ? duration : 0, sound, monitor);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[SettingsForm] Ошибка тестового уведомления", ex);
            }
        }

        /// <summary>
        /// Событие для запроса тестового Toast
        /// </summary>
        public event Action<ToastPosition, int, bool, MonitorSelection> OnTestToastRequested;
    }
}
