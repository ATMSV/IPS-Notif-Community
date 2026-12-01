using System;
using System.IO;
using IPS_Notif.Services;

internal static class Program
{
    [STAThread]
    public static int Main()
    {
        try
        {
            PollingChecks.Run();
            InboxNodeChecks.Run();
            ToastQueueChecks.Run();
            CheckSettings();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void CheckSettings()
    {
        var path = Path.Combine(Path.GetTempPath(), "ips-notif-check-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, "{\"SoundEnabled\":false,\"PollingIntervalSeconds\":900,\"ToastPosition\":99}");
            var service = new SettingsService(path);
            var settings = service.Current;

            if (!settings.ToastEnabled || !settings.PollingEnabled || settings.SoundEnabled
                || settings.ToastPosition != ToastPosition.BottomRight
                || settings.PollingIntervalSeconds != 600 || settings.MaxToastCount != 3)
                throw new InvalidOperationException("Legacy settings did not load with defaults and valid limits.");

            service.Save(new NotifSettings
            {
                MaxToastCount = 8,
                ToastDurationSeconds = 25,
                PollingIntervalSeconds = 500,
                TargetMonitor = MonitorSelection.Monitor2
            });

            var restored = new SettingsService(path).Current;
            if (restored.MaxToastCount != 8 || restored.ToastDurationSeconds != 25
                || restored.PollingIntervalSeconds != 500 || restored.TargetMonitor != MonitorSelection.Monitor2)
                throw new InvalidOperationException("Saving settings changed valid values.");

            Console.WriteLine("PASS legacy settings, validation and round-trip persistence");
        }
        finally
        {
            File.Delete(path);
        }
    }
}
