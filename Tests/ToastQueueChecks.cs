using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using IPS_Notif.Entities;
using IPS_Notif.Services;
using IPS_Notif.UI.Toast;

namespace System.Windows.Forms
{
    internal static class Cursor
    {
        public static System.Drawing.Point Position => System.Drawing.Point.Empty;
    }

    internal sealed class Screen
    {
        public static Screen PrimaryScreen { get; } = new Screen();
        public static Screen[] AllScreens => new[] { PrimaryScreen };
        public static Screen FromPoint(System.Drawing.Point point) => PrimaryScreen;
        public static Screen FromControl(object control) => PrimaryScreen;
        public Rectangle WorkingArea { get; set; } = new Rectangle(0, 0, 1800, 1200);
        public string DeviceName => "Test";
    }
}

namespace IPS_Notif.UI.Toast
{
    internal sealed class ToastForm : IDisposable
    {
        public static readonly List<ToastForm> Visible = new List<ToastForm>();
        public NotificationItem Notification { get; }
        public Point Location { get; set; }
        public int Width => 350;

        public event Action<NotificationItem> NotificationClicked;
        public event Action SettingsRequested;
        public event Action<ToastForm> ToastClosed;

        public ToastForm(NotificationItem notification, int duration) { Notification = notification; }
        public void Show() { Visible.Add(this); }
        public void Close() { Visible.Remove(this); ToastClosed?.Invoke(this); }
        public void Dispose() { Visible.Remove(this); }
        public void Click() { NotificationClicked?.Invoke(Notification); }
        public void RequestSettings() { SettingsRequested?.Invoke(); }
    }
}

internal static class ToastQueueChecks
{
    private static void Configure(ToastManager manager, int max, bool enabled = true)
    {
        manager.UpdateSettings(enabled, max, 5, false, ToastPosition.BottomRight, true, MonitorSelection.Primary);
    }

    private static void Show(ToastManager manager, params long[] ids)
    {
        foreach (var id in ids)
            manager.Show(new NotificationItem { ObjectId = id });
    }

    private static void AssertVisible(params long[] expected)
    {
        if (!ToastForm.Visible.Select(t => t.Notification.ObjectId).SequenceEqual(expected))
            throw new Exception("Unexpected toast order: " +
                string.Join(", ", ToastForm.Visible.Select(t => t.Notification.ObjectId)));
    }

    public static void Run()
    {
        var manager = new ToastManager();
        Configure(manager, 2);
        Show(manager, 1, 2, 1, 3, 3, 4);
        AssertVisible(1, 2);
        ToastForm.Visible[0].Close();
        AssertVisible(2, 3);
        ToastForm.Visible[0].Close();
        AssertVisible(3, 4);
        ToastForm.Visible[0].Close();
        AssertVisible(4);
        Console.WriteLine("PASS FIFO, active limit and duplicate suppression");

        Show(manager, 5, 6, 7);
        Configure(manager, 3);
        AssertVisible(4, 5, 6);
        Configure(manager, 1);
        AssertVisible(4);
        ToastForm.Visible[0].Close();
        AssertVisible(7);
        Console.WriteLine("PASS increasing and decreasing the active limit");

        Configure(manager, 1, false);
        AssertVisible();
        Show(manager, 8);
        AssertVisible();
        manager.ShowPreview(new NotificationItem(), ToastPosition.TopLeft, 5, false, MonitorSelection.Primary);
        AssertVisible(0);
        Show(manager, 9);
        AssertVisible(0);
        Console.WriteLine("PASS preview does not enable mail notifications");

        Configure(manager, 1);
        Show(manager, 10, 11);
        AssertVisible(0, 10);
        manager.CloseAll();
        AssertVisible();
        Configure(manager, 1);
        AssertVisible();
        Console.WriteLine("PASS unload clears active windows, preview and queued items");

        System.Windows.Forms.Screen.PrimaryScreen.WorkingArea = new Rectangle(0, 0, 1800, 260);
        Configure(manager, 5);
        Show(manager, 1, 2, 3);
        AssertVisible(1, 2);
        ToastForm.Visible[0].Close();
        AssertVisible(2, 3);
        manager.CloseAll();
        Console.WriteLine("PASS notification capacity adapts to screen height");
    }
}
