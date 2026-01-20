using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using IPS_Notif.Helpers;

namespace IPS_Notif.Data
{
    /// <summary>
    /// Хранилище состояния прочитанных уведомлений (JSON в %APPDATA%)
    /// </summary>
    public class ReadStateStore
    {
        private static readonly object _lock = new object();
        private HashSet<long> _readIds;
        private string _filePath;

        public ReadStateStore()
        {
            var appDataPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "IPS-Notif");

            if (!Directory.Exists(appDataPath))
            {
                Directory.CreateDirectory(appDataPath);
            }

            _filePath = Path.Combine(appDataPath, "read_state.json");
            Load();
        }

        /// <summary>
        /// Проверить, прочитано ли уведомление
        /// </summary>
        public bool IsRead(long objectId)
        {
            lock (_lock)
            {
                return _readIds.Contains(objectId);
            }
        }

        /// <summary>
        /// Отметить уведомление как прочитанное
        /// </summary>
        public void MarkAsRead(long objectId)
        {
            lock (_lock)
            {
                if (_readIds.Add(objectId))
                {
                    Save();
                }
            }
        }

        /// <summary>
        /// Отметить несколько уведомлений как прочитанные
        /// </summary>
        public void MarkAsRead(IEnumerable<long> objectIds)
        {
            lock (_lock)
            {
                bool changed = false;
                foreach (var id in objectIds)
                {
                    if (_readIds.Add(id))
                    {
                        changed = true;
                    }
                }
                if (changed)
                {
                    Save();
                }
            }
        }

        /// <summary>
        /// Отметить уведомление как непрочитанное
        /// </summary>
        public void MarkAsUnread(long objectId)
        {
            lock (_lock)
            {
                if (_readIds.Remove(objectId))
                {
                    Save();
                }
            }
        }

        /// <summary>
        /// Очистить все состояния (удалить старые записи)
        /// </summary>
        public void Cleanup(int keepDays = 30)
        {
            // В текущей реализации нет информации о дате прочтения
            // Можно реализовать позже с хранением даты
        }

        /// <summary>
        /// Загрузить состояние из файла
        /// </summary>
        private void Load()
        {
            _readIds = new HashSet<long>();

            try
            {
                if (!File.Exists(_filePath))
                    return;

                var json = File.ReadAllText(_filePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                    return;

                var serializer = new DataContractJsonSerializer(typeof(ReadStateData));
                using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                {
                    var data = serializer.ReadObject(ms) as ReadStateData;
                    if (data?.ReadIds != null)
                    {
                        _readIds = new HashSet<long>(data.ReadIds);
                    }
                }

                DebugLogger.Log($"[ReadStateStore] Loaded {_readIds.Count} read IDs");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[ReadStateStore] Ошибка загрузки", ex);
                _readIds = new HashSet<long>();
            }
        }

        /// <summary>
        /// Сохранить состояние в файл
        /// </summary>
        private void Save()
        {
            try
            {
                var data = new ReadStateData
                {
                    ReadIds = new List<long>(_readIds),
                    LastUpdated = DateTime.Now
                };

                var serializer = new DataContractJsonSerializer(typeof(ReadStateData));
                using (var ms = new MemoryStream())
                {
                    serializer.WriteObject(ms, data);
                    var json = Encoding.UTF8.GetString(ms.ToArray());
                    File.WriteAllText(_filePath, json, Encoding.UTF8);
                }

                DebugLogger.Log($"[ReadStateStore] Saved {_readIds.Count} read IDs");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[ReadStateStore] Ошибка сохранения", ex);
            }
        }
    }

    /// <summary>
    /// Структура данных для сериализации
    /// </summary>
    [System.Runtime.Serialization.DataContract]
    internal class ReadStateData
    {
        [System.Runtime.Serialization.DataMember]
        public List<long> ReadIds { get; set; }

        [System.Runtime.Serialization.DataMember]
        public DateTime LastUpdated { get; set; }
    }
}
