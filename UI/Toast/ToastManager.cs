using System;
using System.Collections.Generic;
using System.Linq;
using System.Media;
using System.Windows;
using IPS_Notif.Entities;
using IPS_Notif.Helpers;

namespace IPS_Notif.UI.Toast
{
    /// <summary>
    /// Менеджер Toast-уведомлений
    /// Управляет очередью, позиционированием и отображением Toast-окон
    /// </summary>
    public class ToastManager
    {
        private static ToastManager _instance;
        private static readonly object _lock = new object();

        private readonly List<ToastWindow> _activeToasts = new List<ToastWindow>();
        private readonly Queue<NotificationItem> _queue = new Queue<NotificationItem>();

        private int _maxToasts = 3;
        private int _durationSeconds = 5;
        private bool _soundEnabled = true;
        private bool _enabled = true;

        private const int TOAST_HEIGHT = 110; // Высота Toast + отступ
        private const int MARGIN_RIGHT = 20;
        private const int MARGIN_BOTTOM = 20;

        /// <summary>
        /// Событие клика по уведомлению
        /// </summary>
        public event Action<NotificationItem> OnNotificationClick;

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
        public void Configure(bool enabled, int maxToasts, int durationSeconds, bool soundEnabled)
        {
            _enabled = enabled;
            _maxToasts = Math.Max(1, Math.Min(5, maxToasts));
            _durationSeconds = Math.Max(3, Math.Min(15, durationSeconds));
            _soundEnabled = soundEnabled;

            DebugLogger.Log($"[ToastManager] Configured: enabled={enabled}, max={maxToasts}, duration={durationSeconds}s, sound={soundEnabled}");
        }

        /// <summary>
        /// Показать уведомление
        /// </summary>
        public void Show(NotificationItem notification)
        {
            // ВРЕМЕННО ОТКЛЮЧЕНО: Toast окна вызывают конфликт с IPS WPF/WinForms interop
            // TODO: Найти безопасный способ показа Toast в среде IPS
            DebugLogger.Log($"[ToastManager] Show вызван (ОТКЛЮЧЕНО): {notification?.Subject ?? "null"}");
            return;

            /*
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

                DebugLogger.Log("[ToastManager] Вызываем ShowToast...");
                ShowToast(notification);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[ToastManager] Ошибка показа уведомления", ex);
            }
            */
        }

        /// <summary>
        /// Создать и показать Toast-окно
        /// </summary>
        private void ShowToast(NotificationItem notification)
        {
            try
            {
                DebugLogger.Log($"[ToastManager] ShowToast: Application.Current = {(Application.Current != null ? "есть" : "null")}");

                // Создаем окно в UI-потоке
                if (Application.Current?.Dispatcher != null)
                {
                    DebugLogger.Log("[ToastManager] Используем Dispatcher.Invoke");
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        CreateAndShowToast(notification);
                    });
                }
                else
                {
                    // Проверяем, находимся ли мы в STA потоке
                    if (System.Threading.Thread.CurrentThread.GetApartmentState() == System.Threading.ApartmentState.STA)
                    {
                        DebugLogger.Log("[ToastManager] Создаем Toast напрямую (STA поток)");
                        CreateAndShowToast(notification);
                    }
                    else
                    {
                        // Создаем STA поток для WPF окна
                        DebugLogger.Log("[ToastManager] Создаем STA поток для Toast");
                        var staThread = new System.Threading.Thread(() =>
                        {
                            try
                            {
                                CreateAndShowToast(notification);
                                // Запускаем Dispatcher для обработки событий окна
                                System.Windows.Threading.Dispatcher.Run();
                            }
                            catch (Exception ex)
                            {
                                DebugLogger.LogError("[ToastManager] Ошибка в STA потоке", ex);
                            }
                        });
                        staThread.SetApartmentState(System.Threading.ApartmentState.STA);
                        staThread.IsBackground = true;
                        staThread.Start();
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[ToastManager] Ошибка создания Toast", ex);
            }
        }

        private void CreateAndShowToast(NotificationItem notification)
        {
            var toast = new ToastWindow(notification, _durationSeconds);

            toast.OnClick += (item) =>
            {
                OnNotificationClick?.Invoke(item);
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
        private void OnToastClosed(ToastWindow toast)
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
        /// Позиционировать Toast (правый нижний угол)
        /// </summary>
        private void PositionToast(ToastWindow toast)
        {
            try
            {
                var workArea = SystemParameters.WorkArea;
                int index;

                lock (_lock)
                {
                    index = _activeToasts.IndexOf(toast);
                }

                // Позиция справа снизу, стек вверх
                toast.Left = workArea.Right - toast.Width - MARGIN_RIGHT;
                toast.Top = workArea.Bottom - TOAST_HEIGHT - (index * TOAST_HEIGHT) - MARGIN_BOTTOM;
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
                var workArea = SystemParameters.WorkArea;

                for (int i = 0; i < _activeToasts.Count; i++)
                {
                    var toast = _activeToasts[i];
                    toast.Left = workArea.Right - toast.Width - MARGIN_RIGHT;
                    toast.Top = workArea.Bottom - TOAST_HEIGHT - (i * TOAST_HEIGHT) - MARGIN_BOTTOM;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[ToastManager] Ошибка репозиционирования", ex);
            }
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
        }
    }
}
