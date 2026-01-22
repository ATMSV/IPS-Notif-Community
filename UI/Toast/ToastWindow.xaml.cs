using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using IPS_Notif.Entities;
using IPS_Notif.Helpers;

namespace IPS_Notif.UI.Toast
{
    /// <summary>
    /// Toast-окно уведомления (неблокирующее, Topmost)
    /// </summary>
    public partial class ToastWindow : Window
    {
        private DispatcherTimer _autoCloseTimer;
        private bool _isMouseOver;
        private int _durationSeconds;

        /// <summary>
        /// Событие клика по уведомлению
        /// </summary>
        public event Action<NotificationItem> OnClick;

        /// <summary>
        /// Событие закрытия окна
        /// </summary>
        public event Action<ToastWindow> ToastClosed;

        /// <summary>
        /// Уведомление, отображаемое в окне
        /// </summary>
        public NotificationItem Notification { get; private set; }

        public ToastWindow(NotificationItem notification, int durationSeconds = 5)
        {
            InitializeComponent();

            Notification = notification;
            _durationSeconds = durationSeconds;
            DataContext = notification;

            // Начальная прозрачность
            Opacity = 0;

            Loaded += ToastWindow_Loaded;
            Closing += ToastWindow_Closing;
        }

        private void ToastWindow_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                // Анимация появления
                var fadeIn = (Storyboard)FindResource("FadeIn");
                fadeIn.Begin(this);

                // Таймер автоскрытия
                _autoCloseTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(_durationSeconds)
                };
                _autoCloseTimer.Tick += AutoCloseTimer_Tick;
                _autoCloseTimer.Start();

                DebugLogger.Log($"[ToastWindow] Показано: {Notification.Subject}");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[ToastWindow] Ошибка в Loaded", ex);
            }
        }

        private void ToastWindow_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            _autoCloseTimer?.Stop();

            // Если окно было создано в отдельном STA потоке - останавливаем Dispatcher
            if (Application.Current == null)
            {
                Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
            }
        }

        private void AutoCloseTimer_Tick(object sender, EventArgs e)
        {
            if (_isMouseOver)
            {
                // Если мышь над окном - не закрываем
                return;
            }

            CloseWithAnimation();
        }

        private void Window_MouseEnter(object sender, MouseEventArgs e)
        {
            _isMouseOver = true;
            // Останавливаем таймер при наведении
            _autoCloseTimer?.Stop();
        }

        private void Window_MouseLeave(object sender, MouseEventArgs e)
        {
            _isMouseOver = false;
            // Возобновляем таймер
            if (_autoCloseTimer != null)
            {
                _autoCloseTimer.Interval = TimeSpan.FromSeconds(2); // Короткая задержка после ухода мыши
                _autoCloseTimer.Start();
            }
        }

        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            try
            {
                DebugLogger.Log($"[ToastWindow] Клик по уведомлению: {Notification.Subject}");
                OnClick?.Invoke(Notification);
                CloseWithAnimation();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[ToastWindow] Ошибка обработки клика", ex);
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true; // Чтобы не срабатывал клик по окну
            CloseWithAnimation();
        }

        /// <summary>
        /// Закрыть окно с анимацией
        /// </summary>
        public void CloseWithAnimation()
        {
            try
            {
                _autoCloseTimer?.Stop();

                var fadeOut = (Storyboard)FindResource("FadeOut");
                fadeOut.Completed += (s, e) =>
                {
                    ToastClosed?.Invoke(this);
                    Close();
                };
                fadeOut.Begin(this);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[ToastWindow] Ошибка анимации закрытия", ex);
                ToastClosed?.Invoke(this);
                Close();
            }
        }
    }

    /// <summary>
    /// Конвертер bool в Visibility
    /// </summary>
    public class BoolToVisibilityConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            if (value is bool b && b)
                return Visibility.Visible;
            return Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
