using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using IPS_Notif.Helpers;

namespace IPS_Notif.Services
{
    /// <summary>
    /// Позиция Toast на экране
    /// </summary>
    public enum ToastPosition
    {
        BottomRight = 0,
        BottomLeft = 1,
        TopRight = 2,
        TopLeft = 3
    }

    /// <summary>
    /// Выбор монитора для отображения Toast
    /// </summary>
    public enum MonitorSelection
    {
        /// <summary>Основной монитор</summary>
        Primary = 0,
        /// <summary>Монитор с курсором мыши</summary>
        WithCursor = 1,
        /// <summary>Монитор 1</summary>
        Monitor1 = 2,
        /// <summary>Монитор 2</summary>
        Monitor2 = 3,
        /// <summary>Монитор 3</summary>
        Monitor3 = 4,
        /// <summary>Монитор 4</summary>
        Monitor4 = 5
    }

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
        /// Включено ли отладочное логирование
        /// </summary>
        public bool DebugLoggingEnabled
        {
            get => _settings.DebugLoggingEnabled;
            set
            {
                if (_settings.DebugLoggingEnabled != value)
                {
                    _settings.DebugLoggingEnabled = value;
                    DebugLogger.IsEnabled = value;
                    Save();
                }
            }
        }

        /// <summary>
        /// Позиция Toast на экране
        /// </summary>
        public ToastPosition ToastPosition
        {
            get => _settings.ToastPosition;
            set
            {
                if (_settings.ToastPosition != value)
                {
                    _settings.ToastPosition = value;
                    Save();
                }
            }
        }

        /// <summary>
        /// Автозакрытие Toast (0 = только по клику)
        /// </summary>
        public bool AutoCloseToast
        {
            get => _settings.AutoCloseToast;
            set
            {
                if (_settings.AutoCloseToast != value)
                {
                    _settings.AutoCloseToast = value;
                    Save();
                }
            }
        }

        /// <summary>
        /// Выбор монитора для отображения Toast
        /// </summary>
        public MonitorSelection TargetMonitor
        {
            get => _settings.TargetMonitor;
            set
            {
                if (_settings.TargetMonitor != value)
                {
                    _settings.TargetMonitor = value;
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
        /// Перезагрузить настройки из файла
        /// </summary>
        public void Reload()
        {
            Load();
            DebugLogger.IsEnabled = _settings.DebugLoggingEnabled;
        }

        /// <summary>
        /// Сохранить настройки
        /// </summary>
        public void Save()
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
    [DataContract]
    internal class NotifSettings
    {
        [DataMember]
        public bool ToastEnabled { get; set; } = true;

        [DataMember]
        public int ToastDurationSeconds { get; set; } = 5;

        [DataMember]
        public bool SoundEnabled { get; set; } = true;

        [DataMember]
        public int MaxToastCount { get; set; } = 3;

        [DataMember]
        public int HistoryDays { get; set; } = 7;

        [DataMember]
        public int PollingIntervalSeconds { get; set; } = 60;

        [DataMember]
        public bool PollingEnabled { get; set; } = true;

        [DataMember]
        public bool DebugLoggingEnabled { get; set; } = false;

        [DataMember]
        public ToastPosition ToastPosition { get; set; } = ToastPosition.BottomRight;

        [DataMember]
        public bool AutoCloseToast { get; set; } = false; // По умолчанию закрывается только по клику

        [DataMember]
        public MonitorSelection TargetMonitor { get; set; } = MonitorSelection.Primary;
    }
}
