using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Media;
using System.Threading;
using System.Windows.Forms;
using IPS_Notif.Entities;
using IPS_Notif.Helpers;
using IPS_Notif.Services;

namespace IPS_Notif.UI.Toast
{
    /// <summary>
    /// Менеджер Toast-уведомлений (WinForms)
    /// Управляет очередью, позиционированием и отображением Toast-окон
    /// </summary>
    public class ToastManager
    {
        private static ToastManager _instance;
        private static readonly object _lock = new object();

        private readonly List<ToastForm> _activeToasts = new List<ToastForm>();
        private readonly Queue<NotificationItem> _queue = new Queue<NotificationItem>();

        private int _maxToasts = 3;
        private int _durationSeconds = 0; // 0 = без автозакрытия
        private bool _soundEnabled = true;
        private bool _enabled = true;
        private ToastPosition _position = ToastPosition.BottomRight;
        private MonitorSelection _targetMonitor = MonitorSelection.Primary;

        // Для маршалирования в UI поток
        private SynchronizationContext _syncContext;
        private Control _invokeControl;

        private const int TOAST_HEIGHT = 110; // Высота Toast + отступ
        private const int MARGIN = 20;

        /// <summary>
        /// Событие клика по уведомлению
        /// </summary>
        public event Action<NotificationItem> OnNotificationClick;

        /// <summary>
        /// Событие запроса открытия настроек (правый клик по Toast)
        /// </summary>
        public event Action OnSettingsRequested;

        /// <summary>
        /// Singleton instance
        /// </summary>
        public static ToastManager Instance
        {
            get
            {
                if (_instance == null)
                {
                    lock (_lock)
                    {
                        if (_instance == null)
                        {
                            _instance = new ToastManager();
                        }
                    }
                }
                return _instance;
            }
        }

        private ToastManager()
        {
        }

        /// <summary>
        /// Настроить менеджер
        /// </summary>
        public void Configure(bool enabled, int maxToasts, int durationSeconds, bool soundEnabled,
            ToastPosition position = ToastPosition.BottomRight, bool autoClose = false,
            MonitorSelection targetMonitor = MonitorSelection.Primary)
        {
            _enabled = enabled;
            _maxToasts = Math.Max(1, Math.Min(10, maxToasts));
            _durationSeconds = autoClose ? Math.Max(3, Math.Min(30, durationSeconds)) : 0;
            _soundEnabled = soundEnabled;
            _position = position;
            _targetMonitor = targetMonitor;

            // Захватываем контекст синхронизации UI потока
            _syncContext = SynchronizationContext.Current;

            // Создаём скрытый контрол для Invoke (работает надёжнее чем SyncContext)
            if (_invokeControl == null || _invokeControl.IsDisposed)
            {
                _invokeControl = new Control();
                _invokeControl.CreateControl(); // Создаём Handle
            }

            DebugLogger.Log($"[ToastManager] Configured: enabled={enabled}, max={maxToasts}, duration={_durationSeconds}s, sound={soundEnabled}, position={position}, monitor={targetMonitor}");
            DebugLogger.Log($"[ToastManager] SyncContext: {_syncContext?.GetType().Name ?? "null"}, InvokeControl.IsHandleCreated: {_invokeControl?.IsHandleCreated}");
        }

        /// <summary>
        /// Обновить настройки (без пересоздания контрола)
        /// </summary>
        public void UpdateSettings(bool enabled, int maxToasts, int durationSeconds, bool soundEnabled,
            ToastPosition position, bool autoClose, MonitorSelection targetMonitor = MonitorSelection.Primary)
        {
            _enabled = enabled;
            _maxToasts = Math.Max(1, Math.Min(10, maxToasts));
            _durationSeconds = autoClose ? Math.Max(3, Math.Min(30, durationSeconds)) : 0;
            _soundEnabled = soundEnabled;
            _position = position;
            _targetMonitor = targetMonitor;

            DebugLogger.Log($"[ToastManager] Settings updated: enabled={enabled}, max={maxToasts}, duration={_durationSeconds}s, position={position}, monitor={targetMonitor}");
        }

        /// <summary>
        /// Показать уведомление
        /// </summary>
        public void Show(NotificationItem notification)
        {
            DebugLogger.Log($"[ToastManager] Show вызван: {notification?.Subject ?? "null"}");

            if (!_enabled || notification == null)
            {
                DebugLogger.Log($"[ToastManager] Уведомление пропущено (enabled={_enabled}, notification={notification != null})");
                return;
            }

            try
            {
                // Проверяем, не показано ли уже это уведомление
                lock (_lock)
                {
                    if (_activeToasts.Any(t => t.Notification.ObjectId == notification.ObjectId))
                    {
                        DebugLogger.Log($"[ToastManager] Уведомление {notification.ObjectId} уже показано");
                        return;
                    }

                    // Если много активных Toast - добавляем в очередь
                    if (_activeToasts.Count >= _maxToasts)
                    {
                        _queue.Enqueue(notification);
                        DebugLogger.Log($"[ToastManager] Добавлено в очередь: {notification.Subject}");
                        return;
                    }
                }

                DebugLogger.Log($"[ToastManager] Создаём Toast... (активных: {_activeToasts.Count}, в очереди: {_queue.Count})");
                ShowToast(notification);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[ToastManager] Ошибка показа уведомления", ex);
            }
        }

        /// <summary>
        /// Создать и показать Toast-окно
        /// </summary>
        private void ShowToast(NotificationItem notification)
        {
            try
            {
                // Проверяем, нужно ли маршалировать в UI поток
                if (_invokeControl != null && _invokeControl.IsHandleCreated && _invokeControl.InvokeRequired)
                {
                    DebugLogger.Log("[ToastManager] Маршалируем в UI поток через Invoke...");
                    _invokeControl.BeginInvoke(new Action(() => CreateAndShowToast(notification)));
                }
                else if (_syncContext != null && SynchronizationContext.Current != _syncContext)
                {
                    DebugLogger.Log("[ToastManager] Маршалируем в UI поток через SyncContext...");
                    _syncContext.Post(_ => CreateAndShowToast(notification), null);
                }
                else
                {
                    // Уже в UI потоке
                    CreateAndShowToast(notification);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[ToastManager] Ошибка создания Toast", ex);
            }
        }

        private void CreateAndShowToast(NotificationItem notification)
        {
            var toast = new ToastForm(notification, _durationSeconds);

            toast.NotificationClicked += (item) =>
            {
                OnNotificationClick?.Invoke(item);
            };

            toast.SettingsRequested += () =>
            {
                OnSettingsRequested?.Invoke();
            };

            toast.ToastClosed += OnToastClosed;

            lock (_lock)
            {
                _activeToasts.Add(toast);
            }

            // Позиционируем окно
            PositionToast(toast);

            // Звук
            if (_soundEnabled)
            {
                PlayNotificationSound();
            }

            toast.Show();
            DebugLogger.Log($"[ToastManager] Toast показан: {notification.Subject}");
        }

        /// <summary>
        /// Обработчик закрытия Toast
        /// </summary>
        private void OnToastClosed(ToastForm toast)
        {
            lock (_lock)
            {
                _activeToasts.Remove(toast);

                // Репозиционируем оставшиеся
                RepositionToasts();

                // Показываем следующее из очереди
                if (_queue.Count > 0 && _activeToasts.Count < _maxToasts)
                {
                    var next = _queue.Dequeue();
                    ShowToast(next);
                }
            }
        }

        /// <summary>
        /// Получить целевой монитор для отображения Toast
        /// </summary>
        private Screen GetTargetScreen()
        {
            var screens = Screen.AllScreens;

            switch (_targetMonitor)
            {
                case MonitorSelection.Primary:
                    return Screen.PrimaryScreen;

                case MonitorSelection.WithCursor:
                    // Монитор, где находится курсор мыши
                    return Screen.FromPoint(Cursor.Position);

                case MonitorSelection.Monitor1:
                    return screens.Length > 0 ? screens[0] : Screen.PrimaryScreen;

                case MonitorSelection.Monitor2:
                    return screens.Length > 1 ? screens[1] : Screen.PrimaryScreen;

                case MonitorSelection.Monitor3:
                    return screens.Length > 2 ? screens[2] : Screen.PrimaryScreen;

                case MonitorSelection.Monitor4:
                    return screens.Length > 3 ? screens[3] : Screen.PrimaryScreen;

                default:
                    return Screen.PrimaryScreen;
            }
        }

        /// <summary>
        /// Позиционировать Toast
        /// </summary>
        private void PositionToast(ToastForm toast)
        {
            try
            {
                var screen = GetTargetScreen();
                var workArea = screen.WorkingArea;
                int index;

                lock (_lock)
                {
                    index = _activeToasts.IndexOf(toast);
                }

                var pos = CalculatePosition(workArea, toast.Width, index);
                toast.Left = pos.X;
                toast.Top = pos.Y;
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[ToastManager] Ошибка позиционирования", ex);
            }
        }

        /// <summary>
        /// Репозиционировать все активные Toast
        /// </summary>
        private void RepositionToasts()
        {
            try
            {
                var screen = GetTargetScreen();
                var workArea = screen.WorkingArea;

                for (int i = 0; i < _activeToasts.Count; i++)
                {
                    var toast = _activeToasts[i];
                    var pos = CalculatePosition(workArea, toast.Width, i);
                    toast.Left = pos.X;
                    toast.Top = pos.Y;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[ToastManager] Ошибка репозиционирования", ex);
            }
        }

        /// <summary>
        /// Вычислить позицию Toast на экране
        /// </summary>
        private Point CalculatePosition(Rectangle workArea, int toastWidth, int index)
        {
            int x, y;

            switch (_position)
            {
                case ToastPosition.TopLeft:
                    x = workArea.Left + MARGIN;
                    y = workArea.Top + MARGIN + (index * TOAST_HEIGHT);
                    break;

                case ToastPosition.TopRight:
                    x = workArea.Right - toastWidth - MARGIN;
                    y = workArea.Top + MARGIN + (index * TOAST_HEIGHT);
                    break;

                case ToastPosition.BottomLeft:
                    x = workArea.Left + MARGIN;
                    y = workArea.Bottom - TOAST_HEIGHT - (index * TOAST_HEIGHT) - MARGIN;
                    break;

                case ToastPosition.BottomRight:
                default:
                    x = workArea.Right - toastWidth - MARGIN;
                    y = workArea.Bottom - TOAST_HEIGHT - (index * TOAST_HEIGHT) - MARGIN;
                    break;
            }

            return new Point(x, y);
        }

        /// <summary>
        /// Воспроизвести звук уведомления
        /// </summary>
        private void PlayNotificationSound()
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

        /// <summary>
        /// Закрыть все Toast
        /// </summary>
        public void CloseAll()
        {
            lock (_lock)
            {
                foreach (var toast in _activeToasts.ToList())
                {
                    try
                    {
                        toast.CloseWithAnimation();
                    }
                    catch { }
                }
                _activeToasts.Clear();
                _queue.Clear();
            }

            // Освобождаем invoke control
            if (_invokeControl != null && !_invokeControl.IsDisposed)
            {
                try
                {
                    _invokeControl.Dispose();
                }
                catch { }
                _invokeControl = null;
            }
        }
    }
}
