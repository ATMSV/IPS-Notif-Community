using System;
using System.Reflection;
using System.Threading;
using System.Windows;
using IPS_Notif.Entities;
using IPS_Notif.Helpers;

namespace IPS_Notif.Services
{
    /// <summary>
    /// Сервис polling для проверки почты
    /// Независим от стандартных настроек IPS - работает всегда
    /// </summary>
    public class MailPollingService : IDisposable
    {
        private Timer _timer;
        private long _lastUnreadCount = -1;
        private bool _isRunning;
        private int _intervalSeconds = 60; // По умолчанию 1 минута
        private readonly object _lock = new object();

        // Кэшированные типы и методы для рефлексии
        private Type _mailViewType;
        private Type _mailTypeEnum;
        private MethodInfo _countMailMethod;
        private object _mailTypeInbox; // MailType.Inbox enum value
        private bool _reflectionInitialized;

        /// <summary>
        /// Событие при обнаружении новой почты
        /// </summary>
        public event Action<int> OnNewMailDetected;

        /// <summary>
        /// Событие при изменении количества непрочитанных
        /// </summary>
        public event Action<long, long> OnUnreadCountChanged;

        /// <summary>
        /// Интервал проверки в секундах
        /// </summary>
        public int IntervalSeconds
        {
            get => _intervalSeconds;
            set
            {
                _intervalSeconds = Math.Max(10, Math.Min(600, value)); // 10 сек - 10 мин
                if (_isRunning)
                {
                    // Перезапускаем таймер с новым интервалом
                    _timer?.Change(_intervalSeconds * 1000, _intervalSeconds * 1000);
                }
            }
        }

        /// <summary>
        /// Текущее количество непрочитанных
        /// </summary>
        public long LastUnreadCount => _lastUnreadCount;

        /// <summary>
        /// Запустить polling
        /// </summary>
        public void Start()
        {
            if (_isRunning)
            {
                DebugLogger.Log("[MailPollingService] Уже запущен");
                return;
            }

            try
            {
                DebugLogger.Log($"[MailPollingService] Запуск с интервалом {_intervalSeconds} сек...");

                // Инициализируем рефлексию
                InitializeReflection();

                // Первая проверка сразу
                _lastUnreadCount = GetUnreadCount();
                DebugLogger.Log($"[MailPollingService] Начальное количество непрочитанных: {_lastUnreadCount}");

                // Запускаем таймер
                _timer = new Timer(TimerCallback, null, _intervalSeconds * 1000, _intervalSeconds * 1000);
                _isRunning = true;

                DebugLogger.Log("[MailPollingService] Запущен успешно");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[MailPollingService] Ошибка запуска", ex);
            }
        }

        /// <summary>
        /// Остановить polling
        /// </summary>
        public void Stop()
        {
            if (!_isRunning)
                return;

            try
            {
                _timer?.Dispose();
                _timer = null;
                _isRunning = false;
                DebugLogger.Log("[MailPollingService] Остановлен");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[MailPollingService] Ошибка остановки", ex);
            }
        }

        /// <summary>
        /// Принудительная проверка почты
        /// </summary>
        public void CheckNow()
        {
            ThreadPool.QueueUserWorkItem(_ => TimerCallback(null));
        }

        /// <summary>
        /// Callback таймера
        /// </summary>
        private void TimerCallback(object state)
        {
            lock (_lock)
            {
                try
                {
                    DebugLogger.Log("[MailPollingService] Проверка почты...");

                    long currentCount = GetUnreadCount();
                    DebugLogger.Log($"[MailPollingService] Непрочитанных: {currentCount} (было: {_lastUnreadCount})");

                    // Игнорируем -1 (ошибка получения данных)
                    if (currentCount < 0)
                    {
                        DebugLogger.Log("[MailPollingService] Пропуск: получено -1 (ошибка)");
                        return;
                    }

                    if (currentCount != _lastUnreadCount)
                    {
                        long oldCount = _lastUnreadCount;
                        _lastUnreadCount = currentCount;

                        // Уведомляем об изменении
                        OnUnreadCountChanged?.Invoke(oldCount, currentCount);

                        // Если стало больше - есть новая почта
                        if (currentCount > oldCount)
                        {
                            int newMessages = (int)(currentCount - Math.Max(0, oldCount));
                            DebugLogger.Log($"[MailPollingService] Обнаружено новых сообщений: {newMessages}");
                            OnNewMailDetected?.Invoke(newMessages);
                        }
                    }
                }
                catch (Exception ex)
                {
                    DebugLogger.LogError("[MailPollingService] Ошибка проверки почты", ex);
                }
            }
        }

        /// <summary>
        /// Инициализация рефлексии для вызова MailView.CountMail
        /// </summary>
        private void InitializeReflection()
        {
            if (_reflectionInitialized)
                return;

            try
            {
                // Ищем сборку Intermech.Workflow.Client в загруженных
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (assembly.GetName().Name == "Intermech.Workflow.Client")
                    {
                        DebugLogger.Log("[MailPollingService] Сборка Intermech.Workflow.Client найдена");

                        // Сначала ищем MailType enum
                        _mailTypeEnum = assembly.GetType("Intermech.Workflow.Client.MailType");
                        DebugLogger.Log($"[MailPollingService] MailType enum найден: {_mailTypeEnum != null}");

                        if (_mailTypeEnum != null)
                        {
                            // Получаем значение MailType.Inbox (обычно = 0)
                            _mailTypeInbox = Enum.GetValues(_mailTypeEnum).GetValue(0); // Inbox первый
                            DebugLogger.Log($"[MailPollingService] MailType.Inbox = {_mailTypeInbox}");
                        }

                        _mailViewType = assembly.GetType("Intermech.Workflow.Client.MailView");
                        DebugLogger.Log($"[MailPollingService] MailView найден: {_mailViewType != null}");

                        if (_mailViewType != null && _mailTypeEnum != null)
                        {
                            // Метод internal static long CountMail(MailType Type, bool countRead, bool countUnread)
                            _countMailMethod = _mailViewType.GetMethod("CountMail",
                                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
                                null,
                                new Type[] { _mailTypeEnum, typeof(bool), typeof(bool) },
                                null);

                            DebugLogger.Log($"[MailPollingService] CountMail(MailType,bool,bool) найден: {_countMailMethod != null}");

                            // Если не нашли - пробуем перегрузку с 4 параметрами
                            if (_countMailMethod == null)
                            {
                                // Ищем ProcessPriority enum
                                var processPriorityEnum = assembly.GetType("Intermech.Workflow.Client.ProcessPriority");
                                if (processPriorityEnum != null)
                                {
                                    _countMailMethod = _mailViewType.GetMethod("CountMail",
                                        BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
                                        null,
                                        new Type[] { _mailTypeEnum, typeof(bool), typeof(bool), processPriorityEnum },
                                        null);
                                    DebugLogger.Log($"[MailPollingService] CountMail(MailType,bool,bool,ProcessPriority) найден: {_countMailMethod != null}");
                                }
                            }

                            // Логируем все методы CountMail для отладки
                            if (_countMailMethod == null)
                            {
                                var methods = _mailViewType.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                                foreach (var m in methods)
                                {
                                    if (m.Name == "CountMail")
                                    {
                                        var pars = string.Join(", ", Array.ConvertAll(m.GetParameters(), p => p.ParameterType.Name));
                                        DebugLogger.Log($"[MailPollingService] Найден CountMail({pars})");
                                    }
                                }
                            }
                        }
                        break;
                    }
                }

                _reflectionInitialized = true;
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[MailPollingService] Ошибка инициализации рефлексии", ex);
            }
        }

        /// <summary>
        /// Получить количество непрочитанных сообщений
        /// </summary>
        private long GetUnreadCount()
        {
            try
            {
                // Способ 1: Через рефлексию MailView.CountMail
                if (_countMailMethod != null && _mailTypeInbox != null)
                {
                    // CountMail(MailType.Inbox, countRead: false, countUnread: true)
                    var result = _countMailMethod.Invoke(null, new object[] { _mailTypeInbox, false, true });
                    if (result != null)
                    {
                        long count = Convert.ToInt64(result);
                        DebugLogger.Log($"[MailPollingService] CountMail вернул: {count}");
                        return count;
                    }
                }

                // Способ 2: Через InboxDescriptor.UnreadCount (если доступен)
                var unreadCount = GetUnreadCountFromDescriptor();
                if (unreadCount >= 0)
                {
                    DebugLogger.Log($"[MailPollingService] InboxDescriptor.UnreadCount: {unreadCount}");
                    return unreadCount;
                }

                // Способ 3: Fallback - свой SQL запрос
                return GetUnreadCountDirect();
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[MailPollingService] Ошибка получения количества непрочитанных", ex);
                return -1;
            }
        }

        /// <summary>
        /// Получить UnreadCount из MailNode.InboxDescriptor
        /// </summary>
        private long GetUnreadCountFromDescriptor()
        {
            try
            {
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (assembly.GetName().Name == "Intermech.Workflow.Client")
                    {
                        // Пробуем MailNode.InboxDescriptor (internal static)
                        var mailNodeType = assembly.GetType("Intermech.Workflow.Client.MailNode");

                        if (mailNodeType != null)
                        {
                            // Свойство internal static InboxDescriptor InboxDescriptor
                            var inboxDescProp = mailNodeType.GetProperty("InboxDescriptor",
                                BindingFlags.Static | BindingFlags.NonPublic);

                            if (inboxDescProp != null)
                            {
                                var inboxDesc = inboxDescProp.GetValue(null);

                                if (inboxDesc != null)
                                {
                                    // UnreadCount это public property
                                    var unreadCountProp = inboxDesc.GetType().GetProperty("UnreadCount",
                                        BindingFlags.Instance | BindingFlags.Public);

                                    if (unreadCountProp != null)
                                    {
                                        var value = unreadCountProp.GetValue(inboxDesc);
                                        if (value != null)
                                        {
                                            return Convert.ToInt64(value);
                                        }
                                    }
                                }
                            }

                            // Альтернатива: приватное поле _inboxDescriptor
                            var inboxDescField = mailNodeType.GetField("_inboxDescriptor",
                                BindingFlags.Static | BindingFlags.NonPublic);

                            if (inboxDescField != null)
                            {
                                var inboxDesc = inboxDescField.GetValue(null);
                                if (inboxDesc != null)
                                {
                                    var unreadCountProp = inboxDesc.GetType().GetProperty("UnreadCount",
                                        BindingFlags.Instance | BindingFlags.Public);
                                    if (unreadCountProp != null)
                                    {
                                        var value = unreadCountProp.GetValue(inboxDesc);
                                        if (value != null)
                                        {
                                            return Convert.ToInt64(value);
                                        }
                                    }
                                }
                            }
                        }

                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[MailPollingService] GetUnreadCountFromDescriptor: {ex.Message}");
            }
            return -1;
        }

        /// <summary>
        /// Прямой запрос к БД (fallback)
        /// </summary>
        private long GetUnreadCountDirect()
        {
            try
            {
                // Этот метод будет реализован если рефлексия не работает
                // Пока возвращаем -1 чтобы показать что метод не реализован
                DebugLogger.Log("[MailPollingService] GetUnreadCountDirect: не реализован, используем InboxDescriptor");
                return -1;
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[MailPollingService] Ошибка прямого запроса", ex);
                return -1;
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
