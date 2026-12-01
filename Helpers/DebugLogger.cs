using System;
using System.IO;

namespace IPS_Notif.Helpers
{
    internal static class DebugLogger
    {
        public static volatile bool IsEnabled = false;

        private static readonly object WriteLock = new object();
        private const long MaxFileBytes = 1024 * 1024;

        public static void Log(string message)
        {
            if (!IsEnabled)
                return;

            try
            {
                lock (WriteLock)
                {
                    var path = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "IPS-Notif-Debug.log");
                    if (File.Exists(path) && new FileInfo(path).Length >= MaxFileBytes)
                    {
                        var previous = Path.ChangeExtension(path, ".previous.log");
                        File.Delete(previous);
                        File.Move(path, previous);
                    }

                    string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}";
                    File.AppendAllText(path, line + Environment.NewLine);
                    System.Diagnostics.Debug.WriteLine(line);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"IPS-Notif: ошибка записи журнала: {ex.Message}");
            }
        }

        public static void LogError(string message, Exception ex)
        {
            if (IsEnabled)
                Log($"ERROR: {message}{Environment.NewLine}{ex}");
        }
    }
}
