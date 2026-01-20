using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using IPS_Notif.Data;
using IPS_Notif.Entities;
using IPS_Notif.Helpers;
using IPS_Notif.Services;

namespace IPS_Notif.UI.Panel
{
    /// <summary>
    /// ViewModel для панели уведомлений
    /// </summary>
    public class NotificationPanelViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        private readonly NotificationRepository _repository;
        private readonly ReadStateStore _readStateStore;
        private readonly SettingsService _settings;

        private List<NotificationItem> _allNotifications = new List<NotificationItem>();
        private bool _showOnlyUnread;

        public NotificationPanelViewModel()
        {
            _repository = new NotificationRepository();
            _readStateStore = new ReadStateStore();
            _settings = ServiceProviderManager.SettingsService ?? new SettingsService();

            Notifications = new ObservableCollection<NotificationItem>();
        }

        /// <summary>
        /// Коллекция уведомлений для отображения
        /// </summary>
        public ObservableCollection<NotificationItem> Notifications { get; }

        /// <summary>
        /// Показывать только непрочитанные
        /// </summary>
        public bool ShowOnlyUnread
        {
            get => _showOnlyUnread;
            set
            {
                if (_showOnlyUnread != value)
                {
                    _showOnlyUnread = value;
                    OnPropertyChanged(nameof(ShowOnlyUnread));
                    ApplyFilter();
                }
            }
        }

        /// <summary>
        /// Включены ли Toast-уведомления
        /// </summary>
        public bool ToastEnabled
        {
            get => _settings?.ToastEnabled ?? true;
            set
            {
                if (_settings != null && _settings.ToastEnabled != value)
                {
                    _settings.ToastEnabled = value;
                    OnPropertyChanged(nameof(ToastEnabled));
                }
            }
        }

        /// <summary>
        /// Общее количество уведомлений
        /// </summary>
        public int TotalCount => _allNotifications.Count;

        /// <summary>
        /// Количество непрочитанных
        /// </summary>
        public int UnreadCount => _allNotifications.Count(n => !n.IsRead);

        /// <summary>
        /// Пустой ли список
        /// </summary>
        public bool IsEmpty => Notifications.Count == 0;

        /// <summary>
        /// Загрузить уведомления
        /// </summary>
        public void Load()
        {
            try
            {
                DebugLogger.Log("[NotificationPanelViewModel] Загрузка уведомлений...");

                int days = _settings?.HistoryDays ?? 7;
                _allNotifications = _repository.GetRecent(days);

                // Применяем состояние прочитанности
                foreach (var item in _allNotifications)
                {
                    item.IsRead = _readStateStore.IsRead(item.ObjectId);
                }

                // Сортируем по дате (новые сверху)
                _allNotifications = _allNotifications
                    .OrderByDescending(n => n.CreatedDate)
                    .ToList();

                ApplyFilter();

                DebugLogger.Log($"[NotificationPanelViewModel] Загружено {_allNotifications.Count} уведомлений");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationPanelViewModel] Ошибка загрузки", ex);
            }
        }

        /// <summary>
        /// Применить фильтр
        /// </summary>
        private void ApplyFilter()
        {
            try
            {
                if (Application.Current?.Dispatcher != null)
                {
                    Application.Current.Dispatcher.Invoke(() => ApplyFilterInternal());
                }
                else
                {
                    ApplyFilterInternal();
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationPanelViewModel] Ошибка применения фильтра", ex);
            }
        }

        private void ApplyFilterInternal()
        {
            Notifications.Clear();

            var filtered = _showOnlyUnread
                ? _allNotifications.Where(n => !n.IsRead)
                : _allNotifications;

            foreach (var item in filtered)
            {
                Notifications.Add(item);
            }

            OnPropertyChanged(nameof(TotalCount));
            OnPropertyChanged(nameof(UnreadCount));
            OnPropertyChanged(nameof(IsEmpty));
        }

        /// <summary>
        /// Добавить новое уведомление
        /// </summary>
        public void AddNotification(NotificationItem notification)
        {
            try
            {
                // Проверяем, нет ли уже такого
                if (_allNotifications.Any(n => n.ObjectId == notification.ObjectId))
                    return;

                notification.IsRead = false;
                _allNotifications.Insert(0, notification);

                if (!_showOnlyUnread || !notification.IsRead)
                {
                    if (Application.Current?.Dispatcher != null)
                    {
                        Application.Current.Dispatcher.Invoke(() =>
                        {
                            Notifications.Insert(0, notification);
                        });
                    }
                    else
                    {
                        Notifications.Insert(0, notification);
                    }
                }

                OnPropertyChanged(nameof(TotalCount));
                OnPropertyChanged(nameof(UnreadCount));
                OnPropertyChanged(nameof(IsEmpty));
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationPanelViewModel] Ошибка добавления уведомления", ex);
            }
        }

        /// <summary>
        /// Отметить уведомление как прочитанное
        /// </summary>
        public void MarkAsRead(NotificationItem notification)
        {
            try
            {
                if (notification.IsRead)
                    return;

                notification.IsRead = true;
                _readStateStore.MarkAsRead(notification.ObjectId);

                // Если фильтр "только непрочитанные" - удаляем из списка
                if (_showOnlyUnread)
                {
                    ApplyFilter();
                }

                OnPropertyChanged(nameof(UnreadCount));
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationPanelViewModel] Ошибка отметки прочитанным", ex);
            }
        }

        /// <summary>
        /// Отметить все как прочитанные
        /// </summary>
        public void MarkAllAsRead()
        {
            try
            {
                var unreadIds = _allNotifications
                    .Where(n => !n.IsRead)
                    .Select(n => n.ObjectId)
                    .ToList();

                if (unreadIds.Count == 0)
                    return;

                _readStateStore.MarkAsRead(unreadIds);

                foreach (var item in _allNotifications)
                {
                    item.IsRead = true;
                }

                if (_showOnlyUnread)
                {
                    ApplyFilter();
                }

                OnPropertyChanged(nameof(UnreadCount));
                DebugLogger.Log($"[NotificationPanelViewModel] Отмечено прочитанными: {unreadIds.Count}");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationPanelViewModel] Ошибка отметки всех прочитанными", ex);
            }
        }

        protected void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    /// <summary>
    /// Конвертер для инвертированного bool -> Visibility
    /// </summary>
    public class InverseBoolToVisibilityConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            if (value is bool b && b)
                return Visibility.Collapsed;
            return Visibility.Visible;
        }

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
