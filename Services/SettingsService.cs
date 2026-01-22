using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using IPS_Notif.Helpers;

namespace IPS_Notif.Services
{
    /// <summary>
    /// Сервис настроек модуля
    /// </summary>
    public class SettingsService
    {
        private static readonly object _lock = new object();
        private NotifSettings _settings;
        private string _filePath;

        public SettingsService()
        {
            var appDataPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "IPS-Notif");

            if (!Directory.Exists(appDataPath))
            {
                Directory.CreateDirectory(appDataPath);
            }

            _filePath = Path.Combine(appDataPath, "settings.json");
            Load();
        }

        /// <summary>
        /// Включены ли Toast-уведомления
        /// </summary>
        public bool ToastEnabled
        {
            get => _settings.ToastEnabled;
            set
            {
                if (_settings.ToastEnabled != value)
                {
                    _settings.ToastEnabled = value;
                    Save();
                }
            }
        }

        /// <summary>
        /// Время показа Toast (секунды)
        /// </summary>
        public int ToastDurationSeconds
        {
            get => _settings.ToastDurationSeconds;
            set
            {
                var clamped = Math.Max(3, Math.Min(15, value));
                if (_settings.ToastDurationSeconds != clamped)
                {
                    _settings.ToastDurationSeconds = clamped;
                    Save();
                }
            }
        }

        /// <summary>
        /// Включен ли звук
        /// </summary>
        public bool SoundEnabled
        {
            get => _settings.SoundEnabled;
            set
            {
                if (_settings.SoundEnabled != value)
                {
                    _settings.SoundEnabled = value;
                    Save();
                }
            }
        }

        /// <summary>
        /// Максимальное количество Toast на экране
        /// </summary>
        public int MaxToastCount
        {
            get => _settings.MaxToastCount;
            set
            {
                var clamped = Math.Max(1, Math.Min(5, value));
                if (_settings.MaxToastCount != clamped)
                {
                    _settings.MaxToastCount = clamped;
                    Save();
                }
            }
        }

        /// <summary>
        /// За сколько дней показывать историю
        /// </summary>
        public int HistoryDays
        {
            get => _settings.HistoryDays;
            set
            {
                var clamped = Math.Max(1, Math.Min(30, value));
                if (_settings.HistoryDays != clamped)
                {
                    _settings.HistoryDays = clamped;
                    Save();
                }
            }
        }

        /// <summary>
        /// Интервал polling почты (секунды)
        /// </summary>
        public int PollingIntervalSeconds
        {
            get => _settings.PollingIntervalSeconds;
            set
            {
                var clamped = Math.Max(10, Math.Min(600, value)); // 10 сек - 10 мин
                if (_settings.PollingIntervalSeconds != clamped)
                {
                    _settings.PollingIntervalSeconds = clamped;
                    Save();
                }
            }
        }

        /// <summary>
        /// Включен ли polling почты
        /// </summary>
        public bool PollingEnabled
        {
            get => _settings.PollingEnabled;
            set
            {
                if (_settings.PollingEnabled != value)
                {
                    _settings.PollingEnabled = value;
                    Save();
                }
            }
        }

        /// <summary>
        /// Загрузить настройки
        /// </summary>
        private void Load()
        {
            lock (_lock)
            {
                _settings = new NotifSettings();

                try
                {
                    if (!File.Exists(_filePath))
                        return;

                    var json = File.ReadAllText(_filePath, Encoding.UTF8);
                    if (string.IsNullOrWhiteSpace(json))
                        return;

                    var serializer = new DataContractJsonSerializer(typeof(NotifSettings));
                    using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                    {
                        _settings = serializer.ReadObject(ms) as NotifSettings ?? new NotifSettings();
                    }

                    DebugLogger.Log("[SettingsService] Настройки загружены");
                }
                catch (Exception ex)
                {
                    DebugLogger.LogError("[SettingsService] Ошибка загрузки настроек", ex);
                    _settings = new NotifSettings();
                }
            }
        }

        /// <summary>
        /// Сохранить настройки
        /// </summary>
        private void Save()
        {
            lock (_lock)
            {
                try
                {
                    var serializer = new DataContractJsonSerializer(typeof(NotifSettings));
                    using (var ms = new MemoryStream())
                    {
                        serializer.WriteObject(ms, _settings);
                        var json = Encoding.UTF8.GetString(ms.ToArray());
                        File.WriteAllText(_filePath, json, Encoding.UTF8);
                    }

                    DebugLogger.Log("[SettingsService] Настройки сохранены");
                }
                catch (Exception ex)
                {
                    DebugLogger.LogError("[SettingsService] Ошибка сохранения настроек", ex);
                }
            }
        }
    }

    /// <summary>
    /// Структура настроек
    /// </summary>
    [System.Runtime.Serialization.DataContract]
    internal class NotifSettings
    {
        [System.Runtime.Serialization.DataMember]
        public bool ToastEnabled { get; set; } = true;

        [System.Runtime.Serialization.DataMember]
        public int ToastDurationSeconds { get; set; } = 5;

        [System.Runtime.Serialization.DataMember]
        public bool SoundEnabled { get; set; } = true;

        [System.Runtime.Serialization.DataMember]
        public int MaxToastCount { get; set; } = 3;

        [System.Runtime.Serialization.DataMember]
        public int HistoryDays { get; set; } = 7;

        [System.Runtime.Serialization.DataMember]
        public int PollingIntervalSeconds { get; set; } = 60; // 1 минута по умолчанию

        [System.Runtime.Serialization.DataMember]
        public bool PollingEnabled { get; set; } = true;
    }
}
