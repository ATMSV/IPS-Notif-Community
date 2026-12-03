using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Intermech.Interfaces;
using Intermech.Interfaces.Client;
using Intermech.Navigator.Interfaces;
using IPS_Notif.Constants;
using IPS_Notif.Entities;
using IPS_Notif.Helpers;

namespace IPS_Notif.Services
{
    internal sealed class IpsMailApi
    {
        private const string WorkflowAssemblyName = "Intermech.Workflow.Client";
        private const int PageSize = 100;
        private readonly IServiceProvider _services;
        private bool _inboxCompatibilityLogged;
        private int _lastLoggedSkippedRows;

        public IpsMailApi(IServiceProvider services)
        {
            _services = services;
        }

        public Dictionary<long, InboxEntry> ReadInbox(CancellationToken token)
        {
            using (var keeper = new SessionKeeper())
            {
                var inboxType = GetWorkflowType("InboxNode");
                var inbox = Activator.CreateInstance(inboxType);
                inboxType.GetProperty("Services")?.SetValue(inbox, _services);

                var getQuery = inboxType.GetMethod("GetQuery", new[] { typeof(ContentType) });
                if (getQuery == null)
                    throw new MissingMethodException(inboxType.FullName, "GetQuery(ContentType)");

                var entries = new Dictionary<long, InboxEntry>();
                var reader = new InboxNodeReader();
                int skippedRows = 0;
                string firstSkippedType = null;
                object bookmark = null;
                do
                {
                    token.ThrowIfCancellationRequested();
                    // Составной запрос IPS 7.0.4 сохраняет старую закладку после чтения последней порции.
                    var query = getQuery.Invoke(inbox, new object[] { ContentType.NonFolders }) as INodeQuery;
                    if (query == null)
                        throw new InvalidOperationException("IPS не предоставил запрос для папки «Входящие».");

                    int previousCount = entries.Count;
                    int recognizedRows = 0;
                    query.Execute(bookmark, PageSize);
                    for (int i = 0; i < query.RecordCount; i++)
                    {
                        var node = query.GetRecordNodeID(i);
                        if (!reader.TryRead(node, out var entry))
                        {
                            skippedRows++;
                            if (firstSkippedType == null)
                                firstSkippedType = node?.GetType().FullName ?? "(null)";
                            continue;
                        }

                        recognizedRows++;
                        entries[entry.ObjectId] = entry;
                    }

                    var next = query.Bookmark;
                    if (next != null && (Equals(bookmark, next) ||
                        (recognizedRows > 0 && entries.Count == previousCount)))
                        throw new InvalidOperationException("IPS повторил закладку запроса входящих.");

                    bookmark = next;
                }
                while (bookmark != null);

                if (entries.Count == 0 && skippedRows > 0)
                    throw new InvalidOperationException($"Не удалось распознать записи входящих ({skippedRows}). Тип первого узла: {firstSkippedType}.");

                if (DebugLogger.IsEnabled && skippedRows != _lastLoggedSkippedRows)
                {
                    if (skippedRows > 0)
                        DebugLogger.Log($"[IpsMailApi] Пропущено записей входящих: {skippedRows}. Тип первого узла: {firstSkippedType}.");
                    _lastLoggedSkippedRows = skippedRows;
                }

                if (DebugLogger.IsEnabled && !_inboxCompatibilityLogged)
                {
                    var version = inboxType.Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version
                        ?? inboxType.Assembly.GetName().Version.ToString();
                    DebugLogger.Log($"[IpsMailApi] {WorkflowAssemblyName} {version}: чтение входящих доступно, записей {entries.Count}");
                    _inboxCompatibilityLogged = true;
                }

                return entries;
            }
        }

        public List<NotificationItem> ReadNotifications(List<InboxEntry> entries, CancellationToken token)
        {
            var notifications = new List<NotificationItem>(entries.Count);
            using (var keeper = new SessionKeeper())
            {
                var session = keeper.Session;
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    var notification = new NotificationItem
                    {
                        ObjectId = entry.ObjectId,
                        Kind = entry.Kind,
                        Subject = string.IsNullOrEmpty(entry.Caption) ? "Новое сообщение" : entry.Caption,
                        CreatedDate = DateTime.Now,
                        SenderName = "IPS PLM"
                    };

                    try
                    {
                        var obj = session.GetObject(entry.ObjectVersionId, throwNotFoundException: false);
                        if (obj != null)
                            FillDetails(notification, obj, session);
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.LogError(
                            "[IpsMailApi] Ошибка чтения деталей входящего сообщения", ex);
                    }

                    notifications.Add(notification);
                }
            }

            return notifications;
        }


        private static void FillDetails(NotificationItem notification, IDBObject obj, IUserSession session)
        {
            var created = obj.CreateDate;
            if (created != DateTime.MinValue)
                notification.CreatedDate = created;

            var subject = obj.GetAttributeByGuid(new Guid(MailGuids.ATTR_SUBJECT))?.AsString;
            if (string.IsNullOrWhiteSpace(subject))
                subject = obj.NameInMessages;
            if (!string.IsNullOrWhiteSpace(subject))
                notification.Subject = subject;

            var body = obj.GetAttributeByGuid(new Guid(MailGuids.ATTR_BODY))?.Value?.ToString();
            if (!string.IsNullOrWhiteSpace(body))
            {
                notification.Body = body;
                return;
            }

            var processId = obj.GetAttributeByGuid(new Guid(MailGuids.ATTR_PROCESS))?.AsInteger ?? 0;
            if (processId > 0)
                notification.Body = session.GetObject(processId, throwNotFoundException: false)?.NameInMessages;
        }

        public void GoToMail()
        {
            try
            {
                var serviceType = GetWorkflowType("ICheckMailService");
                var instance = _services.GetService(serviceType);
                if (instance == null)
                {
                    const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                    instance = GetWorkflowType("CheckMailService").GetProperty("Instance", flags)?.GetValue(null);
                }

                if (instance == null)
                    throw new InvalidOperationException("Сервис открытия почты IPS недоступен.");

                var openMail = serviceType.GetMethod("GoToMail", Type.EmptyTypes);
                if (openMail == null)
                    throw new MissingMethodException(serviceType.FullName, "GoToMail()");

                openMail.Invoke(instance, null);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsMailApi] Не удалось открыть почту IPS", ex);
                return;
            }

            try
            {
                var notifications = _services.GetService(typeof(INotificationService)) as INotificationService
                    ?? ApplicationServices.Container?.GetService(typeof(INotificationService)) as INotificationService;
                if (notifications == null)
                {
                    DebugLogger.Log("[IpsMailApi] Служба обновления почты IPS недоступна");
                    return;
                }

                // Почтовые представления IPS перечитывают список по событию MailRefresh.
                notifications.FireEvent(this, new NotificationEventArgs("MailRefresh"));
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[IpsMailApi] Не удалось обновить почту IPS", ex);
            }
        }

        private static Type GetWorkflowType(string name)
        {
            var assembly = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(candidate => candidate.GetName().Name == WorkflowAssemblyName);
            if (assembly == null)
                throw new InvalidOperationException($"Сборка {WorkflowAssemblyName} ещё не загружена в IPS.");

            return assembly.GetType(WorkflowAssemblyName + "." + name, throwOnError: true);
        }
    }
}
