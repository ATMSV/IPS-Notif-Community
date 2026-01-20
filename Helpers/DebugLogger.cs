using System;
using System.IO;

namespace IPS_Notif.Helpers
{
    /// <summary>
    /// Логгер для отладки модуля
    /// </summary>
    public static class DebugLogger
    {
        /// <summary>
        /// Включить/выключить логирование
        /// </summary>
        public static bool IsEnabled { get; set; } = false;

        private static readonly object _lock = new object();

        private static string LogPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            "IPS-Notif-Debug.log");

        /// <summary>
        /// Записать сообщение в лог
        /// </summary>
        public static void Log(string message)
        {
            if (!IsEnabled) return;

            try
            {
                lock (_lock)
                {
                    string line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
                    File.AppendAllText(LogPath, line + Environment.NewLine);
                    System.Diagnostics.Debug.WriteLine(line);
                }
            }
            catch
            {
                // Игнорируем ошибки логирования
            }
        }

        /// <summary>
        /// Записать ошибку в лог
        /// </summary>
        public static void LogError(string message, Exception ex)
        {
            Log($"ERROR: {message}");
            Log($"  Exception: {ex.Message}");
            Log($"  StackTrace: {ex.StackTrace}");
            if (ex.InnerException != null)
            {
                Log($"  InnerException: {ex.InnerException.Message}");
            }
        }

        /// <summary>
        /// Очистить лог-файл
        /// </summary>
        public static void Clear()
        {
            try
            {
                if (File.Exists(LogPath))
                    File.Delete(LogPath);
            }
            catch
            {
                // Игнорируем
            }
        }
    }
}
