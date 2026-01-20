using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using IPS_Notif.Entities;
using IPS_Notif.Helpers;

namespace IPS_Notif.UI.Panel
{
    /// <summary>
    /// Панель истории уведомлений
    /// </summary>
    public partial class NotificationPanel : UserControl
    {
        private NotificationPanelViewModel _viewModel;

        /// <summary>
        /// Событие запроса открытия объекта в IPS
        /// </summary>
        public event Action<long> OnOpenObject;

        public NotificationPanel()
        {
            InitializeComponent();

            _viewModel = new NotificationPanelViewModel();
            DataContext = _viewModel;

            Loaded += NotificationPanel_Loaded;
        }

        private void NotificationPanel_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                _viewModel.Load();
                DebugLogger.Log("[NotificationPanel] Загружена");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationPanel] Ошибка загрузки", ex);
            }
        }

        /// <summary>
        /// Добавить новое уведомление
        /// </summary>
        public void AddNotification(NotificationItem notification)
        {
            _viewModel?.AddNotification(notification);
        }

        /// <summary>
        /// Обновить список
        /// </summary>
        public void Refresh()
        {
            _viewModel?.Load();
        }

        private void FilterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_viewModel == null)
                return;

            _viewModel.ShowOnlyUnread = FilterCombo.SelectedIndex == 1;
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _viewModel?.Load();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationPanel] Ошибка обновления", ex);
            }
        }

        private void MarkAllReadButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _viewModel?.MarkAllAsRead();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationPanel] Ошибка отметки всех прочитанными", ex);
            }
        }

        private void ToastEnabledCheck_Changed(object sender, RoutedEventArgs e)
        {
            // ViewModel уже обновлен через binding
        }

        private void NotificationItem_Click(object sender, MouseButtonEventArgs e)
        {
            try
            {
                if (e.ClickCount == 1)
                {
                    // Одиночный клик - отметить как прочитанное
                    var border = sender as Border;
                    var notification = border?.DataContext as NotificationItem;
                    if (notification != null)
                    {
                        _viewModel?.MarkAsRead(notification);
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationPanel] Ошибка обработки клика", ex);
            }
        }

        private void NotificationList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            try
            {
                var notification = NotificationList.SelectedItem as NotificationItem;
                if (notification != null)
                {
                    DebugLogger.Log($"[NotificationPanel] Двойной клик: {notification.ObjectId}");

                    // Отмечаем как прочитанное
                    _viewModel?.MarkAsRead(notification);

                    // Открываем объект
                    OnOpenObject?.Invoke(notification.ObjectId);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationPanel] Ошибка двойного клика", ex);
            }
        }
    }
}
