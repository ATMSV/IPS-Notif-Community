using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using IPS_Notif.Helpers;

namespace IPS_Notif.Services
{
    public enum ToastPosition
    {
        BottomRight = 0,
        BottomLeft = 1,
        TopRight = 2,
        TopLeft = 3
    }

    public enum MonitorSelection
    {
        Primary = 0,
        WithCursor = 1,
        Monitor1 = 2,
        Monitor2 = 3,
        Monitor3 = 4,
        Monitor4 = 5
    }

    internal sealed class SettingsService
    {
        private static readonly object FileLock = new object();
        private static readonly DataContractJsonSerializer Serializer =
            new DataContractJsonSerializer(typeof(NotifSettings));

        private readonly string _filePath;
        public NotifSettings Current { get; private set; }

        public SettingsService()
            : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "IPS-Notif", "settings.json"))
        {
        }

        internal SettingsService(string filePath)
        {
            _filePath = filePath;
            Current = Load();
        }

        private NotifSettings Load()
        {
            lock (FileLock)
            {
                try
                {
                    if (File.Exists(_filePath))
                    {
                        using (var stream = File.OpenRead(_filePath))
                        {
                            if (Serializer.ReadObject(stream) is NotifSettings settings)
                            {
                                settings.Normalize();
                                return settings;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    DebugLogger.LogError("[SettingsService] Ошибка загрузки настроек", ex);
                }

                return new NotifSettings();
            }
        }

        public void Save(NotifSettings settings)
        {
            settings.Normalize();
            lock (FileLock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_filePath));
                var temporaryPath = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var stream = File.Create(temporaryPath))
                        Serializer.WriteObject(stream, settings);

                    if (File.Exists(_filePath))
                        File.Replace(temporaryPath, _filePath, null);
                    else
                        File.Move(temporaryPath, _filePath);

                    Current = settings;
                }
                finally
                {
                    if (File.Exists(temporaryPath))
                        File.Delete(temporaryPath);
                }
            }
        }
    }

    [DataContract]
    internal sealed class NotifSettings
    {
        public const int MinDurationSeconds = 3;
        public const int MaxDurationSeconds = 30;
        public const int MinPollingSeconds = 10;
        public const int MaxPollingSeconds = 600;
        public const int MinToastCount = 1;
        public const int MaxAllowedToastCount = 10;
        public const int DefaultPollingSeconds = 60;

        public NotifSettings()
        {
            SetDefaults();
        }

        [DataMember]
        public bool ToastEnabled { get; set; }
        [DataMember]
        public int ToastDurationSeconds { get; set; }
        [DataMember]
        public bool SoundEnabled { get; set; }
        [DataMember]
        public int MaxToastCount { get; set; }
        [DataMember]
        public int HistoryDays { get; set; }
        [DataMember]
        public int PollingIntervalSeconds { get; set; }
        [DataMember]
        public bool PollingEnabled { get; set; }
        [DataMember]
        public bool DebugLoggingEnabled { get; set; }
        [DataMember]
        public ToastPosition ToastPosition { get; set; }
        [DataMember]
        public bool AutoCloseToast { get; set; }
        [DataMember]
        public MonitorSelection TargetMonitor { get; set; }

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            SetDefaults();
        }

        private void SetDefaults()
        {
            ToastEnabled = true;
            ToastDurationSeconds = 5;
            SoundEnabled = true;
            MaxToastCount = 3;
            HistoryDays = 7;
            PollingIntervalSeconds = DefaultPollingSeconds;
            PollingEnabled = true;
        }

        public void Normalize()
        {
            ToastDurationSeconds = Math.Max(MinDurationSeconds, Math.Min(MaxDurationSeconds, ToastDurationSeconds));
            PollingIntervalSeconds = Math.Max(MinPollingSeconds, Math.Min(MaxPollingSeconds, PollingIntervalSeconds));
            MaxToastCount = Math.Max(MinToastCount, Math.Min(MaxAllowedToastCount, MaxToastCount));
            if (!Enum.IsDefined(typeof(ToastPosition), ToastPosition))
                ToastPosition = ToastPosition.BottomRight;
            if (!Enum.IsDefined(typeof(MonitorSelection), TargetMonitor))
                TargetMonitor = MonitorSelection.Primary;
        }
    }
}
