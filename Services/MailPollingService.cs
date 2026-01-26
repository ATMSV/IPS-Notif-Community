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

                        // Логируем все типы связанные с Mail для исследования API
                        LogMailRelatedTypes(assembly);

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

                        if (_mailViewType != null)
                        {
                            // Логируем все методы MailView
                            LogTypeMethods(_mailViewType, "MailView");
                        }

                        // Исследуем MailNode
                        var mailNodeType = assembly.GetType("Intermech.Workflow.Client.MailNode");
                        if (mailNodeType != null)
                        {
                            LogTypeMethods(mailNodeType, "MailNode");
                            LogTypeProperties(mailNodeType, "MailNode");
                            LogTypeEvents(mailNodeType, "MailNode");
                        }

                        // Исследуем InboxDescriptor
                        var inboxDescType = assembly.GetType("Intermech.Workflow.Client.InboxDescriptor");
                        if (inboxDescType != null)
                        {
                            LogTypeMethods(inboxDescType, "InboxDescriptor");
                            LogTypeProperties(inboxDescType, "InboxDescriptor");
                        }

                        // Пробуем найти CountMail
                        if (_mailViewType != null && _mailTypeEnum != null)
                        {
                            _countMailMethod = _mailViewType.GetMethod("CountMail",
                                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
                                null,
                                new Type[] { _mailTypeEnum, typeof(bool), typeof(bool) },
                                null);

                            DebugLogger.Log($"[MailPollingService] CountMail(MailType,bool,bool) найден: {_countMailMethod != null}");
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
        /// Логирование всех типов связанных с Mail
        /// </summary>
        private void LogMailRelatedTypes(Assembly assembly)
        {
            DebugLogger.Log("[MailPollingService] === Типы связанные с Mail ===");
            foreach (var type in assembly.GetTypes())
            {
                if (type.Name.Contains("Mail") || type.Name.Contains("Inbox") || type.Name.Contains("Notification"))
                {
                    DebugLogger.Log($"  Тип: {type.FullName}");
                }
            }

            // Исследуем CheckMailService
            var checkMailServiceType = assembly.GetType("Intermech.Workflow.Client.CheckMailService");
            if (checkMailServiceType != null)
            {
                DebugLogger.Log("[MailPollingService] === CheckMailService найден! ===");
                LogTypeMethods(checkMailServiceType, "CheckMailService");
                LogTypeProperties(checkMailServiceType, "CheckMailService");
                LogTypeEvents(checkMailServiceType, "CheckMailService");
            }

            // Исследуем ICheckMailService
            var iCheckMailServiceType = assembly.GetType("Intermech.Workflow.Client.ICheckMailService");
            if (iCheckMailServiceType != null)
            {
                DebugLogger.Log("[MailPollingService] === ICheckMailService найден! ===");
                LogTypeMethods(iCheckMailServiceType, "ICheckMailService");
                LogTypeProperties(iCheckMailServiceType, "ICheckMailService");
                LogTypeEvents(iCheckMailServiceType, "ICheckMailService");
            }

            // Исследуем MailBoxNode
            var mailBoxNodeType = assembly.GetType("Intermech.Workflow.Client.MailBoxNode");
            if (mailBoxNodeType != null)
            {
                DebugLogger.Log("[MailPollingService] === MailBoxNode ===");
                LogTypeMethods(mailBoxNodeType, "MailBoxNode");
                LogTypeProperties(mailBoxNodeType, "MailBoxNode");
                LogTypeEvents(mailBoxNodeType, "MailBoxNode");
            }

            // Исследуем InboxNode
            var inboxNodeType = assembly.GetType("Intermech.Workflow.Client.InboxNode");
            if (inboxNodeType != null)
            {
                DebugLogger.Log("[MailPollingService] === InboxNode ===");
                LogTypeMethods(inboxNodeType, "InboxNode");
                LogTypeProperties(inboxNodeType, "InboxNode");
                LogTypeEvents(inboxNodeType, "InboxNode");
            }
        }

        /// <summary>
        /// Логирование методов типа
        /// </summary>
        private void LogTypeMethods(Type type, string typeName)
        {
            DebugLogger.Log($"[MailPollingService] === Методы {typeName} ===");
            var methods = type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (var m in methods)
            {
                if (m.DeclaringType == type) // Только собственные методы
                {
                    var pars = string.Join(", ", Array.ConvertAll(m.GetParameters(), p => $"{p.ParameterType.Name} {p.Name}"));
                    var staticMod = m.IsStatic ? "static " : "";
                    DebugLogger.Log($"  {staticMod}{m.ReturnType.Name} {m.Name}({pars})");
                }
            }
        }

        /// <summary>
        /// Логирование свойств типа
        /// </summary>
        private void LogTypeProperties(Type type, string typeName)
        {
            DebugLogger.Log($"[MailPollingService] === Свойства {typeName} ===");
            var props = type.GetProperties(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (var p in props)
            {
                if (p.DeclaringType == type)
                {
                    var staticMod = p.GetMethod?.IsStatic == true ? "static " : "";
                    DebugLogger.Log($"  {staticMod}{p.PropertyType.Name} {p.Name}");
                }
            }
        }

        /// <summary>
        /// Логирование событий типа
        /// </summary>
        private void LogTypeEvents(Type type, string typeName)
        {
            DebugLogger.Log($"[MailPollingService] === События {typeName} ===");
            var events = type.GetEvents(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (var e in events)
            {
                if (e.DeclaringType == type)
                {
                    var staticMod = e.AddMethod?.IsStatic == true ? "static " : "";
                    DebugLogger.Log($"  {staticMod}event {e.EventHandlerType?.Name} {e.Name}");
                }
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
