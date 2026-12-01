using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Intermech.Interfaces;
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
                PropertyInfo recipientStatus = null;
                object bookmark = null;
                do
                {
                    token.ThrowIfCancellationRequested();
                    // Составной запрос IPS 7.0.4 сохраняет старую закладку после чтения последней порции.
                    var query = getQuery.Invoke(inbox, new object[] { ContentType.NonFolders }) as INodeQuery;
                    if (query == null)
                        throw new InvalidOperationException("IPS не предоставил запрос для папки «Входящие».");

                    int previousCount = entries.Count;
                    query.Execute(bookmark, PageSize);
                    for (int i = 0; i < query.RecordCount; i++)
                    {
                        if (!(query.GetRecordNodeID(i) is IObjectNodeID node) || node.ObjectID <= 0)
                            throw new InvalidOperationException("IPS вернул запись входящих без идентификатора объекта.");

                        if (recipientStatus?.DeclaringType.IsInstanceOfType(node) != true)
                            recipientStatus = node.GetType().GetProperty("RecipStatus");

                        var status = recipientStatus?.GetValue(node) as Enum;
                        if (status == null || !Enum.IsDefined(status.GetType(), status))
                            throw new InvalidOperationException("IPS вернул неизвестный статус получателя.");

                        entries[node.ObjectID] = new InboxEntry(
                            node.ObjectID, node.Caption, status.ToString() == "Unread");
                    }

                    var next = query.Bookmark;
                    if (next != null && (Equals(bookmark, next) || entries.Count == previousCount))
                        throw new InvalidOperationException("IPS повторил закладку запроса входящих.");

                    bookmark = next;
                }
                while (bookmark != null);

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
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    var notification = new NotificationItem
                    {
                        ObjectId = entry.ObjectId,
                        Subject = string.IsNullOrEmpty(entry.Caption) ? "Новое сообщение" : entry.Caption,
                        CreatedDate = DateTime.Now,
                        SenderName = "IPS PLM"
                    };

                    try
                    {
                        var obj = keeper.Session.GetObject(entry.ObjectId);
                        if (obj != null)
                            FillDetails(notification, obj);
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

        private static void FillDetails(NotificationItem notification, IDBObject obj)
        {
            var subject = obj.GetAttributeByGuid(new Guid(MailGuids.ATTR_SUBJECT))?.AsString;
            if (string.IsNullOrEmpty(subject))
                subject = obj.NameInMessages;
            if (!string.IsNullOrEmpty(subject))
                notification.Subject = subject;

            var process = obj.GetAttributeByGuid(new Guid(MailGuids.ATTR_PROCESS))?.AsString;
            notification.Body = string.IsNullOrEmpty(process)
                ? obj.GetAttributeByGuid(new Guid(MailGuids.ATTR_BODY))?.AsString
                : process;

            var created = obj.GetAttributeByGuid(new Guid(MailGuids.ATTR_DATE))?.AsDateTime;
            if (created.HasValue && created.Value != DateTime.MinValue)
                notification.CreatedDate = created.Value;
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
