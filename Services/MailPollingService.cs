using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using IPS_Notif.Entities;
using IPS_Notif.Helpers;

namespace IPS_Notif.Services
{
    internal sealed class MailPollingService : IDisposable
    {
        private readonly IpsMailApi _mailApi;
        private readonly DispatcherTimer _timer;
        private readonly HashSet<long> _knownIds = new HashSet<long>();
        private CancellationTokenSource _run;
        private bool _hasBaseline;
        private bool _checking;
        private int _intervalSeconds = NotifSettings.DefaultPollingSeconds;

        public event Action<NotificationItem> NewMailDetected;

        public MailPollingService(IServiceProvider serviceProvider)
        {
            _mailApi = new IpsMailApi(serviceProvider);
            _timer = new DispatcherTimer(DispatcherPriority.Background);
            _timer.Tick += CheckInbox;
        }

        public int IntervalSeconds
        {
            get => _intervalSeconds;
            set
            {
                _intervalSeconds = value;
                if (_timer.IsEnabled)
                    _timer.Interval = TimeSpan.FromSeconds(_intervalSeconds);
            }
        }

        public void Start()
        {
            if (_run != null)
                return;

            _run = new CancellationTokenSource();
            _knownIds.Clear();
            _hasBaseline = false;
            if (!_checking)
                Schedule(TimeSpan.FromSeconds(5));
        }

        public void Stop()
        {
            _timer.Stop();
            _run?.Cancel();
            _run?.Dispose();
            _run = null;
        }

        private void Schedule(TimeSpan delay)
        {
            _timer.Interval = delay;
            _timer.Start();
        }

        private async void CheckInbox(object sender, EventArgs e)
        {
            _timer.Stop();
            if (_run == null || _checking)
                return;

            var token = _run.Token;
            var hasBaseline = _hasBaseline;
            _checking = true;

            try
            {
                var inbox = await Task.Run(() => _mailApi.ReadInbox(token), token);
                if (token.IsCancellationRequested)
                    return;

                if (hasBaseline)
                {
                    var newEntries = new List<InboxEntry>();
                    foreach (var entry in inbox.Values)
                    {
                        if (entry.IsUnread && !_knownIds.Contains(entry.ObjectId))
                            newEntries.Add(entry);
                    }

                    if (newEntries.Count > 0)
                    {
                        var notifications = await Task.Run(
                            () => _mailApi.ReadNotifications(newEntries, token), token);
                        foreach (var notification in notifications)
                        {
                            if (token.IsCancellationRequested)
                                return;

                            NewMailDetected?.Invoke(notification);
                            if (token.IsCancellationRequested)
                                return;

                            _knownIds.Add(notification.ObjectId);
                        }
                    }
                }

                _knownIds.UnionWith(inbox.Keys);
                _hasBaseline = true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[MailPollingService] Ошибка чтения входящих", ex);
            }
            finally
            {
                _checking = false;
                if (_run != null)
                    Schedule(TimeSpan.FromSeconds(_intervalSeconds));
            }
        }

        public void GoToMail()
        {
            _mailApi.GoToMail();
        }

        public void Dispose()
        {
            Stop();
            _timer.Tick -= CheckInbox;
            _mailApi.Dispose();
        }
    }

    internal readonly struct InboxEntry
    {
        public InboxEntry(long objectId, string caption, bool isUnread, InboxKind kind = InboxKind.Unknown,
            long objectVersionId = 0)
        {
            ObjectId = objectId;
            ObjectVersionId = objectVersionId > 0 ? objectVersionId : objectId;
            Caption = caption;
            IsUnread = isUnread;
            Kind = kind;
        }

        public long ObjectId { get; }
        public long ObjectVersionId { get; }
        public string Caption { get; }
        public bool IsUnread { get; }
        public InboxKind Kind { get; }
    }
}
