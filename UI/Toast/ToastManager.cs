using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Media;
using System.Windows.Forms;
using IPS_Notif.Entities;
using IPS_Notif.Helpers;
using IPS_Notif.Services;

namespace IPS_Notif.UI.Toast
{
    internal sealed class ToastManager
    {
        private readonly List<ToastForm> _activeToasts = new List<ToastForm>();
        private readonly Queue<NotificationItem> _queue = new Queue<NotificationItem>();
        private readonly HashSet<long> _pendingIds = new HashSet<long>();

        private int _maxToasts = 3;
        private int _durationSeconds;
        private bool _soundEnabled;
        private bool _enabled;
        private ToastPosition _position;
        private MonitorSelection _targetMonitor;
        private ToastForm _preview;

        private const int ToastSpacing = 110;
        private const int Margin = 20;

        public event Action<NotificationItem> OnNotificationClick;
        public event Action OnSettingsRequested;

        // Все операции с очередью выполняются в UI-потоке IPS.
        public void UpdateSettings(bool enabled, int maxToasts, int durationSeconds, bool soundEnabled,
            ToastPosition position, bool autoClose, MonitorSelection targetMonitor)
        {
            _enabled = enabled;
            _maxToasts = maxToasts;
            _durationSeconds = autoClose ? durationSeconds : 0;
            _soundEnabled = soundEnabled;
            _position = position;
            _targetMonitor = targetMonitor;

            if (!_enabled)
            {
                CloseNotifications();
                return;
            }

            var screen = GetTargetScreen(_targetMonitor);
            int limit = GetWindowLimit(screen);
            while (_activeToasts.Count > limit)
            {
                var toast = _activeToasts[_activeToasts.Count - 1];
                _activeToasts.RemoveAt(_activeToasts.Count - 1);
                _pendingIds.Remove(toast.Notification.ObjectId);
                toast.ToastClosed -= OnToastClosed;
                toast.Close();
            }

            RepositionToasts(screen);
            ShowQueued(screen);
        }

        public void Show(NotificationItem notification)
        {
            if (!_enabled || notification == null || !_pendingIds.Add(notification.ObjectId))
                return;

            _queue.Enqueue(notification);
            ShowQueued(GetTargetScreen(_targetMonitor));
        }

        private void ShowQueued(Screen screen)
        {
            int limit = GetWindowLimit(screen);
            while (_enabled && _queue.Count > 0 && _activeToasts.Count < limit)
            {
                var notification = _queue.Dequeue();
                ToastForm toast = null;
                try
                {
                    toast = new ToastForm(notification, _durationSeconds);
                    toast.NotificationClicked += item => OnNotificationClick?.Invoke(item);
                    toast.SettingsRequested += () => OnSettingsRequested?.Invoke();
                    toast.ToastClosed += OnToastClosed;

                    PositionToast(toast, screen, _position, _activeToasts.Count);
                    _activeToasts.Add(toast);
                    toast.Show();
                    if (_soundEnabled)
                        PlayNotificationSound();
                }
                catch (Exception ex)
                {
                    if (toast != null)
                    {
                        toast.ToastClosed -= OnToastClosed;
                        _activeToasts.Remove(toast);
                        toast.Dispose();
                    }

                    _pendingIds.Remove(notification.ObjectId);
                    DebugLogger.LogError("[ToastManager] Ошибка показа уведомления", ex);
                }
            }
        }

        public void ShowPreview(NotificationItem notification, ToastPosition position, int durationSeconds,
            bool soundEnabled, MonitorSelection monitor)
        {
            _preview?.Close();
            var preview = new ToastForm(notification, durationSeconds);
            try
            {
                var screen = GetTargetScreen(monitor);
                int index = _position == position
                    ? _activeToasts.Count(toast => Screen.FromControl(toast).DeviceName == screen.DeviceName)
                    : 0;
                PositionToast(preview, screen, position, Math.Min(index, GetScreenSlots(screen) - 1));
                preview.ToastClosed += closed =>
                {
                    if (_preview == closed)
                        _preview = null;
                };
                _preview = preview;
                preview.Show();
                if (soundEnabled)
                    PlayNotificationSound();
            }
            catch
            {
                _preview = null;
                preview.Dispose();
                throw;
            }
        }

        private void OnToastClosed(ToastForm toast)
        {
            if (!_activeToasts.Remove(toast))
                return;

            _pendingIds.Remove(toast.Notification.ObjectId);
            var screen = GetTargetScreen(_targetMonitor);
            RepositionToasts(screen);
            ShowQueued(screen);
        }

        private static Screen GetTargetScreen(MonitorSelection monitor)
        {
            if (monitor == MonitorSelection.WithCursor)
                return Screen.FromPoint(Cursor.Position);

            if (monitor >= MonitorSelection.Monitor1 && monitor <= MonitorSelection.Monitor4)
            {
                int index = (int)monitor - (int)MonitorSelection.Monitor1;
                var screens = Screen.AllScreens;
                if (index < screens.Length)
                    return screens[index];
            }

            return Screen.PrimaryScreen;
        }

        private void RepositionToasts(Screen screen)
        {
            for (int i = 0; i < _activeToasts.Count; i++)
                PositionToast(_activeToasts[i], screen, _position, i);
        }

        private int GetWindowLimit(Screen screen)
        {
            return Math.Min(_maxToasts, GetScreenSlots(screen));
        }

        private static int GetScreenSlots(Screen screen)
        {
            return Math.Max(1, (screen.WorkingArea.Height - 2 * Margin) / ToastSpacing);
        }

        private static void PositionToast(ToastForm toast, Screen screen, ToastPosition position, int index)
        {
            var area = screen.WorkingArea;
            bool left = position == ToastPosition.TopLeft || position == ToastPosition.BottomLeft;
            bool top = position == ToastPosition.TopLeft || position == ToastPosition.TopRight;
            toast.Location = new Point(
                left ? area.Left + Margin : area.Right - toast.Width - Margin,
                top ? area.Top + Margin + index * ToastSpacing
                    : area.Bottom - Margin - (index + 1) * ToastSpacing);
        }

        private static void PlayNotificationSound()
        {
            try
            {
                SystemSounds.Asterisk.Play();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[ToastManager] Ошибка воспроизведения звука", ex);
            }
        }

        private void CloseNotifications()
        {
            _queue.Clear();
            _pendingIds.Clear();
            foreach (var toast in _activeToasts)
            {
                toast.ToastClosed -= OnToastClosed;
                toast.Close();
            }

            _activeToasts.Clear();
        }

        public void CloseAll()
        {
            _enabled = false;
            CloseNotifications();
            _preview?.Close();
            _preview = null;
        }
    }
}
