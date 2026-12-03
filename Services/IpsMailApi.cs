using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Threading;
using Intermech.Interfaces;
using Intermech.Navigator.Controls;
using Intermech.Navigator.Interfaces;
using IPS_Notif.Constants;
using IPS_Notif.Entities;
using IPS_Notif.Helpers;

namespace IPS_Notif.Services
{
    internal sealed class IpsMailApi : IDisposable
    {
        private const string WorkflowAssemblyName = "Intermech.Workflow.Client";
        private const int PageSize = 100;
        private readonly IServiceProvider _services;
        private bool _inboxCompatibilityLogged;
        private int _lastLoggedSkippedRows;
        private DispatcherTimer _inboxRefreshTimer;
        private PropertyInfo _mailTreeProperty;
        private int _inboxRefreshAttempts;
        private bool _disposed;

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
            if (_disposed)
                return;

            StopInboxRefresh();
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

            if (_disposed)
                return;

            var design = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(candidate => candidate.GetName().Name == "Intermech.Workflow.Design");
            _mailTreeProperty = design?.GetType("Intermech.Workflow.Design.Holder")
                ?.GetProperty("LastMailTree", BindingFlags.Public | BindingFlags.Static);
            if (_mailTreeProperty == null)
            {
                DebugLogger.Log("[IpsMailApi] Не удалось определить навигатор почты IPS");
                return;
            }

            // При смене папки IPS обновляет набор вкладок с задержкой.
            _inboxRefreshAttempts = 30;
            _inboxRefreshTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(100)
            };
            _inboxRefreshTimer.Tick += RefreshInboxWhenReady;
            _inboxRefreshTimer.Start();
            RefreshInboxWhenReady(_inboxRefreshTimer, EventArgs.Empty);
        }

        private void RefreshInboxWhenReady(object sender, EventArgs e)
        {
            try
            {
                var view = FindInboxView();
                if (view == null && --_inboxRefreshAttempts > 0)
                    return;

                StopInboxRefresh();
                if (view == null)
                {
                    DebugLogger.Log("[IpsMailApi] Вкладка входящих IPS не найдена для обновления");
                    return;
                }

                // Тот же метод вызывает команда «Обновить» в списке навигатора.
                view.RefreshItems();
            }
            catch (Exception ex)
            {
                StopInboxRefresh();
                DebugLogger.LogError("[IpsMailApi] Не удалось обновить вкладку входящих IPS", ex);
            }
        }

        private ChildrenView FindInboxView()
        {
            var tree = _mailTreeProperty.GetValue(null) as NavigatorTreeView;
            int category = Intermech.Navigator.Consts.CategoryMailInbox;
            if (tree is null || category == -1 ||
                tree.FocusedNode?.NodeID?.CategoryID != category)
                return null;

            var views = tree.Services?.GetService(typeof(PageViewsManager)) as IViewsManager;
            var mailViewType = GetWorkflowType("MailItemsView");
            return views?.ViewPages
                .Select(page => page?.Control as ChildrenView ?? page?.View as ChildrenView)
                .FirstOrDefault(view => view != null && !view.IsDisposed
                    && mailViewType.IsInstanceOfType(view) && view.NodeID?.CategoryID == category);
        }

        private void StopInboxRefresh()
        {
            if (_inboxRefreshTimer == null)
                return;

            _inboxRefreshTimer.Stop();
            _inboxRefreshTimer.Tick -= RefreshInboxWhenReady;
            _inboxRefreshTimer = null;
        }

        public void Dispose()
        {
            _disposed = true;
            StopInboxRefresh();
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
