using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Threading;
using IPS_Notif.Entities;
using IPS_Notif.Services;

namespace IPS_Notif.Services
{
    internal sealed class IpsMailApi
    {
        public static readonly ConcurrentQueue<Func<Dictionary<long, InboxEntry>>> Results =
            new ConcurrentQueue<Func<Dictionary<long, InboxEntry>>>();

        public IpsMailApi(IServiceProvider services) { }
        public Dictionary<long, InboxEntry> ReadInbox(CancellationToken token)
        {
            if (!Results.TryDequeue(out var result))
                throw new InvalidOperationException("Unexpected poll");
            return result();
        }
        public List<NotificationItem> ReadNotifications(List<InboxEntry> entries, CancellationToken token)
        {
            return entries.Select(e => new NotificationItem { ObjectId = e.ObjectId }).ToList();
        }
        public void GoToMail() { }
        public void Dispose() { }
    }

}

internal static class PollingChecks
{
    private static readonly FieldInfo Checking = typeof(MailPollingService)
        .GetField("_checking", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo Timer = typeof(MailPollingService)
        .GetField("_timer", BindingFlags.Instance | BindingFlags.NonPublic);

    private static void PumpUntil(Func<bool> done)
    {
        var frame = new DispatcherFrame();
        var timeout = DateTime.UtcNow.AddSeconds(4);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (s, e) =>
        {
            if (done() || DateTime.UtcNow >= timeout)
                frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        if (!done())
            throw new Exception("Timed out while waiting for the dispatcher");
    }

    private static void BeginPoll(MailPollingService polling, Func<Dictionary<long, InboxEntry>> next)
    {
        IpsMailApi.Results.Enqueue(next);
        ((DispatcherTimer)Timer.GetValue(polling)).Interval = TimeSpan.FromMilliseconds(1);
    }

    private static void WaitForPoll(MailPollingService polling)
    {
        PumpUntil(() => IpsMailApi.Results.IsEmpty && !(bool)Checking.GetValue(polling));
    }

    private static Dictionary<long, InboxEntry> Snapshot(long[] unread, params long[] read)
    {
        return unread.Select(id => new InboxEntry(id, "", true))
            .Concat(read.Select(id => new InboxEntry(id, "", false))).ToDictionary(e => e.ObjectId);
    }

    private static void AssertIds(List<long> actual, params long[] expected)
    {
        if (!actual.SequenceEqual(expected))
            throw new Exception("Unexpected notifications: " + string.Join(", ", actual));
    }

    public static void Run()
    {
        int uiThread = Thread.CurrentThread.ManagedThreadId;
        var notified = new List<long>();
        using (var polling = new MailPollingService(null))
        using (var blocked = new ManualResetEventSlim())
        using (var started = new ManualResetEventSlim())
        {
            polling.IntervalSeconds = 500;
            polling.NewMailDetected += notification =>
            {
                if (Thread.CurrentThread.ManagedThreadId != uiThread)
                    throw new Exception("Notification delivered outside the UI thread");
                notified.Add(notification.ObjectId);
            };
            polling.Start();
            BeginPoll(polling, () => throw new InvalidOperationException("IPS unavailable"));
            WaitForPoll(polling);
            BeginPoll(polling, () => Snapshot(new long[] { 1 }, 2));
            WaitForPoll(polling);
            AssertIds(notified);
            if (((DispatcherTimer)Timer.GetValue(polling)).Interval != TimeSpan.FromSeconds(500))
                throw new Exception("Polling interval was limited below the value accepted by settings");
            Console.WriteLine("PASS failed startup, then baseline without old notifications");

            BeginPoll(polling, () => Snapshot(new long[] { 3 }, 1, 2));
            WaitForPoll(polling);
            AssertIds(notified, 3);
            Console.WriteLine("PASS one arrival and one read with unchanged unread count");

            BeginPoll(polling, () => Snapshot(new long[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }));
            WaitForPoll(polling);
            AssertIds(notified, 3, 4, 5, 6, 7, 8, 9);
            Console.WriteLine("PASS duplicates suppressed and burst delivered");

            BeginPoll(polling, () => throw new InvalidOperationException("IPS unavailable"));
            WaitForPoll(polling);
            BeginPoll(polling, () => Snapshot(new long[] { 3, 10 }));
            WaitForPoll(polling);
            AssertIds(notified, 3, 4, 5, 6, 7, 8, 9, 10);
            Console.WriteLine("PASS recovery preserves notification history");

            BeginPoll(polling, () =>
            {
                started.Set();
                if (!blocked.Wait(TimeSpan.FromSeconds(4)))
                    throw new Exception("Poll not released");
                return Snapshot(new long[] { 11 });
            });
            PumpUntil(() => started.IsSet);
            polling.Stop();
            polling.Start();
            if (((DispatcherTimer)Timer.GetValue(polling)).IsEnabled)
                throw new Exception("Poll scheduled while earlier request is running");
            blocked.Set();
            WaitForPoll(polling);
            AssertIds(notified, 3, 4, 5, 6, 7, 8, 9, 10);
            BeginPoll(polling, () => Snapshot(new long[] { 11 }));
            WaitForPoll(polling);
            AssertIds(notified, 3, 4, 5, 6, 7, 8, 9, 10);
            Console.WriteLine("PASS canceled request after stop/restart and fresh baseline");

            started.Reset();
            blocked.Reset();
            BeginPoll(polling, () =>
            {
                started.Set();
                if (!blocked.Wait(TimeSpan.FromSeconds(4)))
                    throw new Exception("Poll not released");
                return Snapshot(new long[] { 12 });
            });
            PumpUntil(() => started.IsSet);
            polling.Dispose();
            blocked.Set();
            WaitForPoll(polling);
            AssertIds(notified, 3, 4, 5, 6, 7, 8, 9, 10);
            if (((DispatcherTimer)Timer.GetValue(polling)).IsEnabled)
                throw new Exception("Poll rescheduled after unload");
            Console.WriteLine("PASS unload with in-flight poll");
        }
    }
}
