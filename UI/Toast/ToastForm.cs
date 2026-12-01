using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using IPS_Notif.Entities;
using IPS_Notif.Helpers;

namespace IPS_Notif.UI.Toast
{
    /// <summary>
    /// WinForms Toast-уведомление
    /// Неблокирующее окно в правом нижнем углу экрана
    /// </summary>
    public class ToastForm : Form
    {
        private Timer _autoCloseTimer;
        private Timer _fadeTimer;
        private int _durationMs;
        private bool _isClosing;
        private double _opacity = 0;

        private Label _subjectLabel;
        private Label _bodyLabel;
        private Label _senderLabel;
        private Label _closeButton;
        private Panel _accentBar;

        /// <summary>
        /// Уведомление
        /// </summary>
        public NotificationItem Notification { get; private set; }

        /// <summary>
        /// Событие клика по уведомлению
        /// </summary>
        public event Action<NotificationItem> NotificationClicked;

        /// <summary>
        /// Событие закрытия
        /// </summary>
        public event Action<ToastForm> ToastClosed;

        /// <summary>
        /// Событие запроса открытия настроек (правый клик)
        /// </summary>
        public event Action SettingsRequested;

        public ToastForm(NotificationItem notification, int durationSeconds = 5)
        {
            Notification = notification;
            _durationMs = durationSeconds * 1000;

            InitializeForm();
            InitializeControls();
            SetupTimers();
        }

        private void InitializeForm()
        {
            // Основные свойства формы
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.FromArgb(45, 45, 48); // Тёмный фон
            Size = new Size(350, 100);
            Opacity = 0; // Начинаем с полной прозрачности

            // Скруглённые углы (Windows 11 style)
            Region = CreateRoundedRegion(Width, Height, 8);

            // События мыши
            MouseEnter += ToastForm_MouseEnter;
            MouseLeave += ToastForm_MouseLeave;
            MouseClick += ToastForm_MouseClick;
        }

        private void InitializeControls()
        {
            // Акцентная полоса слева
            _accentBar = new Panel
            {
                BackColor = Color.FromArgb(0, 122, 204), // Синий акцент
                Location = new Point(0, 0),
                Size = new Size(4, Height)
            };
            _accentBar.MouseClick += ToastForm_MouseClick;
            Controls.Add(_accentBar);

            // Кнопка закрытия
            _closeButton = new Label
            {
                Text = "×",
                Font = new Font("Segoe UI", 14, FontStyle.Regular),
                ForeColor = Color.FromArgb(180, 180, 180),
                BackColor = Color.Transparent,
                Location = new Point(Width - 30, 5),
                Size = new Size(25, 25),
                TextAlign = ContentAlignment.MiddleCenter,
                Cursor = Cursors.Hand
            };
            _closeButton.MouseEnter += (s, e) => _closeButton.ForeColor = Color.White;
            _closeButton.MouseLeave += (s, e) => _closeButton.ForeColor = Color.FromArgb(180, 180, 180);
            _closeButton.Click += (s, e) => CloseWithAnimation();
            Controls.Add(_closeButton);

            // Заголовок (тема)
            _subjectLabel = new Label
            {
                Text = Notification.Subject ?? "Уведомление",
                Font = new Font("Segoe UI Semibold", 11, FontStyle.Bold),
                ForeColor = Color.White,
                BackColor = Color.Transparent,
                Location = new Point(15, 12),
                Size = new Size(Width - 50, 22),
                AutoEllipsis = true
            };
            _subjectLabel.MouseClick += ToastForm_MouseClick;
            Controls.Add(_subjectLabel);

            // Текст сообщения
            _bodyLabel = new Label
            {
                Text = Notification.Body ?? "",
                Font = new Font("Segoe UI", 9),
                ForeColor = Color.FromArgb(200, 200, 200),
                BackColor = Color.Transparent,
                Location = new Point(15, 38),
                Size = new Size(Width - 30, 36),
                AutoEllipsis = true
            };
            _bodyLabel.MouseClick += ToastForm_MouseClick;
            Controls.Add(_bodyLabel);

            // Отправитель и время
            string senderTime = "";
            if (!string.IsNullOrEmpty(Notification.SenderName))
                senderTime = Notification.SenderName;
            if (Notification.CreatedDate != default)
            {
                if (!string.IsNullOrEmpty(senderTime))
                    senderTime += " • ";
                senderTime += Notification.CreatedDate.ToString("HH:mm");
            }

            _senderLabel = new Label
            {
                Text = senderTime,
                Font = new Font("Segoe UI", 8),
                ForeColor = Color.FromArgb(140, 140, 140),
                BackColor = Color.Transparent,
                Location = new Point(15, Height - 22),
                Size = new Size(Width - 30, 16),
                AutoEllipsis = true
            };
            _senderLabel.MouseClick += ToastForm_MouseClick;
            Controls.Add(_senderLabel);
        }

        private void SetupTimers()
        {
            // Таймер автозакрытия (если _durationMs > 0)
            _autoCloseTimer = new Timer();
            if (_durationMs > 0)
            {
                _autoCloseTimer.Interval = _durationMs;
                _autoCloseTimer.Tick += (s, e) =>
                {
                    _autoCloseTimer.Stop();
                    CloseWithAnimation();
                };
            }

            // Таймер анимации
            _fadeTimer = new Timer
            {
                Interval = 15 // ~60 FPS
            };
            _fadeTimer.Tick += FadeTimer_Tick;
        }

        /// <summary>
        /// Показать с анимацией появления
        /// </summary>
        public new void Show()
        {
            base.Show();

            // Запускаем анимацию появления
            _opacity = 0;
            Opacity = 0;
            _isClosing = false;
            _fadeTimer.Start();
        }

        private void FadeTimer_Tick(object sender, EventArgs e)
        {
            if (_isClosing)
            {
                // Анимация исчезновения
                _opacity -= 0.08;
                if (_opacity <= 0)
                {
                    _opacity = 0;
                    _fadeTimer.Stop();
                    Close();
                    return;
                }
            }
            else
            {
                // Анимация появления
                _opacity += 0.1;
                if (_opacity >= 1)
                {
                    _opacity = 1;
                    _fadeTimer.Stop();
                    // Запускаем таймер автозакрытия если настроено
                    if (_durationMs > 0)
                    {
                        _autoCloseTimer.Start();
                    }
                }
            }

            try
            {
                Opacity = _opacity;
            }
            catch
            {
                // Форма уже закрыта
                _fadeTimer.Stop();
            }
        }

        /// <summary>
        /// Закрыть с анимацией
        /// </summary>
        public void CloseWithAnimation()
        {
            if (_isClosing)
                return;

            _isClosing = true;
            _autoCloseTimer.Stop();
            _fadeTimer.Start();
        }

        private void ToastForm_MouseEnter(object sender, EventArgs e)
        {
            // Подсветка при наведении и пауза автозакрытия
            BackColor = Color.FromArgb(55, 55, 58);
            if (_durationMs > 0)
            {
                _autoCloseTimer.Stop();
            }
        }

        private void ToastForm_MouseLeave(object sender, EventArgs e)
        {
            // Убираем подсветку
            BackColor = Color.FromArgb(45, 45, 48);

            // Возобновляем автозакрытие если мышь покинула форму
            if (_durationMs > 0 && !_isClosing)
            {
                Point cursorPos = PointToClient(Cursor.Position);
                if (!ClientRectangle.Contains(cursorPos))
                {
                    _autoCloseTimer.Interval = 2000; // Короткая задержка после ухода мыши
                    _autoCloseTimer.Start();
                }
            }
        }

        private void ToastForm_MouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                DebugLogger.Log("[ToastForm] Клик по уведомлению");
                NotificationClicked?.Invoke(Notification);
                CloseWithAnimation();
            }
            else if (e.Button == MouseButtons.Right)
            {
                DebugLogger.Log("[ToastForm] Правый клик - открытие настроек");
                SettingsRequested?.Invoke();
            }
        }

        /// <summary>
        /// Создать регион со скруглёнными углами
        /// </summary>
        private Region CreateRoundedRegion(int width, int height, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            path.AddArc(0, 0, radius * 2, radius * 2, 180, 90);
            path.AddArc(width - radius * 2, 0, radius * 2, radius * 2, 270, 90);
            path.AddArc(width - radius * 2, height - radius * 2, radius * 2, radius * 2, 0, 90);
            path.AddArc(0, height - radius * 2, radius * 2, radius * 2, 90, 90);
            path.CloseAllFigures();
            return new Region(path);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _autoCloseTimer?.Stop();
            _autoCloseTimer?.Dispose();
            _fadeTimer?.Stop();
            _fadeTimer?.Dispose();
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            ToastClosed?.Invoke(this);
        }

        /// <summary>
        /// Предотвращаем активацию окна (не отбирает фокус)
        /// </summary>
        protected override bool ShowWithoutActivation => true;

        /// <summary>
        /// Делаем окно "прозрачным" для кликов (WS_EX_NOACTIVATE)
        /// </summary>
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                return cp;
            }
        }
    }
}
