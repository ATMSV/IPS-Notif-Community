using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IPS_Notif.Helpers;

namespace IPS_Notif.Data
{
    /// <summary>
    /// Персистентный кэш ID показанных писем.
    /// Сохраняется в файл чтобы не показывать одни и те же письма после перезапуска IPS.
    /// </summary>
    public class ShownMailsCache
    {
        private static ShownMailsCache _instance;
        private static readonly object _lock = new object();

        private readonly HashSet<long> _shownIds = new HashSet<long>();
        private readonly string _filePath;
        private DateTime _moduleStartTime;

        // Максимум записей в кэше (старые удаляются при превышении)
        private const int MAX_CACHE_SIZE = 500;
        // Хранить записи не старше N дней
        private const int MAX_AGE_DAYS = 7;

        public static ShownMailsCache Instance
        {
            get
            {
                if (_instance == null)
                {
                    lock (_lock)
                    {
                        if (_instance == null)
                        {
                            _instance = new ShownMailsCache();
                        }
                    }
                }
                return _instance;
            }
        }

        private ShownMailsCache()
        {
            var appDataPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "IPS-Notif");

            if (!Directory.Exists(appDataPath))
            {
                Directory.CreateDirectory(appDataPath);
            }

            _filePath = Path.Combine(appDataPath, "shown_mails.txt");
            _moduleStartTime = DateTime.Now;

            Load();
        }

        /// <summary>
        /// Время запуска модуля
        /// </summary>
        public DateTime ModuleStartTime => _moduleStartTime;

        /// <summary>
        /// Проверить, было ли письмо уже показано
        /// </summary>
        public bool WasShown(long objectId)
        {
            lock (_lock)
            {
                return _shownIds.Contains(objectId);
            }
        }

        /// <summary>
        /// Отметить письмо как показанное
        /// </summary>
        public void MarkAsShown(long objectId)
        {
            lock (_lock)
            {
                if (_shownIds.Add(objectId))
                {
                    // Если кэш переполнен - очищаем половину старых записей
                    if (_shownIds.Count > MAX_CACHE_SIZE)
                    {
                        var toRemove = _shownIds.Take(_shownIds.Count / 2).ToList();
                        foreach (var id in toRemove)
                        {
                            _shownIds.Remove(id);
                        }
                        DebugLogger.Log($"[ShownMailsCache] Очищено {toRemove.Count} старых записей");
                    }

                    Save();
                }
            }
        }

        /// <summary>
        /// Проверить и отметить письмо (атомарная операция)
        /// Возвращает true если письмо НЕ было показано ранее
        /// </summary>
        public bool TryMarkAsShown(long objectId)
        {
            lock (_lock)
            {
                if (_shownIds.Contains(objectId))
                {
                    return false; // Уже было показано
                }

                _shownIds.Add(objectId);

                // Если кэш переполнен - очищаем
                if (_shownIds.Count > MAX_CACHE_SIZE)
                {
                    var toRemove = _shownIds.Take(_shownIds.Count / 2).ToList();
                    foreach (var id in toRemove)
                    {
                        _shownIds.Remove(id);
                    }
                }

                Save();
                return true;
            }
        }

        /// <summary>
        /// Количество записей в кэше
        /// </summary>
        public int Count
        {
            get
            {
                lock (_lock)
                {
                    return _shownIds.Count;
                }
            }
        }

        /// <summary>
        /// Очистить кэш
        /// </summary>
        public void Clear()
        {
            lock (_lock)
            {
                _shownIds.Clear();
                Save();
                DebugLogger.Log("[ShownMailsCache] Кэш очищен");
            }
        }

        /// <summary>
        /// Загрузить кэш из файла
        /// </summary>
        private void Load()
        {
            try
            {
                if (!File.Exists(_filePath))
                {
                    DebugLogger.Log("[ShownMailsCache] Файл кэша не существует, создаём новый");
                    return;
                }

                var lines = File.ReadAllLines(_filePath);
                int loaded = 0;
                DateTime cutoffDate = DateTime.Now.AddDays(-MAX_AGE_DAYS);

                foreach (var line in lines)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    // Формат: objectId|timestamp
                    var parts = line.Split('|');
                    if (parts.Length >= 1 && long.TryParse(parts[0], out long id))
                    {
                        // Проверяем дату если есть
                        if (parts.Length >= 2 && DateTime.TryParse(parts[1], out DateTime timestamp))
                        {
                            // Пропускаем слишком старые записи
                            if (timestamp < cutoffDate)
                                continue;
                        }

                        _shownIds.Add(id);
                        loaded++;
                    }
                }

                DebugLogger.Log($"[ShownMailsCache] Загружено {loaded} записей из файла");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[ShownMailsCache] Ошибка загрузки", ex);
            }
        }

        /// <summary>
        /// Сохранить кэш в файл
        /// </summary>
        private void Save()
        {
            try
            {
                var timestamp = DateTime.Now.ToString("o");
                var lines = _shownIds.Select(id => $"{id}|{timestamp}").ToArray();
                File.WriteAllLines(_filePath, lines);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[ShownMailsCache] Ошибка сохранения", ex);
            }
        }
    }
}
