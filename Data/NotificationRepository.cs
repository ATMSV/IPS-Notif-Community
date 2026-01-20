using System;
using System.Collections.Generic;
using Intermech.Interfaces;
using Intermech.Interfaces.Client;
using IPS_Notif.Constants;
using IPS_Notif.Entities;
using IPS_Notif.Helpers;

namespace IPS_Notif.Data
{
    /// <summary>
    /// Репозиторий для работы с уведомлениями (почтовыми сообщениями)
    /// </summary>
    public class NotificationRepository
    {
        private long? _mailTypeId;
        private long? _subjectAttrId;
        private long? _bodyAttrId;
        private long? _senderAttrId;
        private long? _recipientAttrId;
        private long? _dateAttrId;
        private long? _priorityAttrId;
        private long? _attachmentsAttrId;

        /// <summary>
        /// Получить уведомление по ID объекта
        /// </summary>
        public NotificationItem GetById(long objectId)
        {
            try
            {
                using (SessionKeeper keeper = new SessionKeeper())
                {
                    IDBObject obj = keeper.Session.GetObject(objectId);
                    if (obj == null)
                        return null;

                    return MapToNotification(obj, keeper.Session);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError($"[NotificationRepository] Ошибка получения объекта {objectId}", ex);
                return null;
            }
        }

        /// <summary>
        /// Проверить, является ли объект почтовым сообщением для текущего пользователя
        /// </summary>
        public NotificationItem CheckAndCreate(long objectId, IUserSession session)
        {
            try
            {
                EnsureMetaData(session);

                IDBObject obj = session.GetObject(objectId);
                if (obj == null)
                    return null;

                // Проверяем тип объекта
                if (obj.ObjectType != _mailTypeId.Value)
                    return null;

                // Проверяем получателя
                var recipientAttr = obj.GetAttributeByID(_recipientAttrId.Value);
                if (recipientAttr == null)
                    return null;

                // Получатель может быть ссылкой на пользователя
                long? recipientId = null;
                try
                {
                    recipientId = recipientAttr.AsInteger;
                }
                catch
                {
                    // Попробуем другой способ
                    try
                    {
                        recipientId = (long?)recipientAttr.Value;
                    }
                    catch
                    {
                        DebugLogger.Log($"[NotificationRepository] Не удалось получить ID получателя для объекта {objectId}");
                    }
                }

                // Проверяем, что сообщение адресовано текущему пользователю
                long currentUserId = session.UserID;
                if (recipientId.HasValue && recipientId.Value != currentUserId)
                {
                    DebugLogger.Log($"[NotificationRepository] Объект {objectId} не для текущего пользователя (recipient={recipientId}, current={currentUserId})");
                    return null;
                }

                return MapToNotification(obj, session);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError($"[NotificationRepository] Ошибка проверки объекта {objectId}", ex);
                return null;
            }
        }

        /// <summary>
        /// Получить последние уведомления за указанный период
        /// </summary>
        public List<NotificationItem> GetRecent(int days = 7)
        {
            var result = new List<NotificationItem>();

            try
            {
                using (SessionKeeper keeper = new SessionKeeper())
                {
                    EnsureMetaData(keeper.Session);

                    long currentUserId = keeper.Session.UserID;
                    IDBObjectCollection collection = keeper.Session.GetObjectCollection(_mailTypeId.Value);

                    // Используем DBRecordSetParams для фильтрации
                    var conditions = new ConditionStructure[]
                    {
                        // Получатель = текущий пользователь
                        new ConditionStructure(
                            (int)_recipientAttrId.Value,
                            (RelationalOperators)2, // Equals
                            currentUserId,
                            (LogicalOperators)0, // AND
                            0,
                            false),
                        // Дата >= (сегодня - days дней)
                        new ConditionStructure(
                            (int)_dateAttrId.Value,
                            (RelationalOperators)5, // GreaterOrEquals
                            DateTime.Now.AddDays(-days),
                            (LogicalOperators)0,
                            0,
                            false)
                    };

                    int[] columns = new int[]
                    {
                        (int)_subjectAttrId.Value,
                        (int)_bodyAttrId.Value,
                        (int)_senderAttrId.Value,
                        (int)_dateAttrId.Value,
                        (int)_priorityAttrId.Value,
                        (int)_attachmentsAttrId.Value
                    };

                    var queryParams = new DBRecordSetParams(conditions, columns, 0, 1000);

                    try
                    {
                        var dataTable = collection.Select(queryParams);

                        foreach (System.Data.DataRow row in dataTable.Rows)
                        {
                            try
                            {
                                var item = new NotificationItem
                                {
                                    ObjectId = (long)row["F_OBJECT_ID"],
                                    Subject = row[0]?.ToString() ?? "(без темы)",
                                    Body = row[1]?.ToString() ?? "",
                                    SenderId = row[2] != DBNull.Value ? Convert.ToInt64(row[2]) : 0,
                                    CreatedDate = row[3] != DBNull.Value ? Convert.ToDateTime(row[3]) : DateTime.MinValue,
                                    Priority = row[4] != DBNull.Value ? Convert.ToInt32(row[4]) : 0,
                                    AttachmentsCount = row[5] != DBNull.Value ? Convert.ToInt32(row[5]) : 0
                                };

                                // Получаем имя отправителя
                                if (item.SenderId > 0)
                                {
                                    item.SenderName = GetUserName(item.SenderId, keeper.Session);
                                }

                                result.Add(item);
                            }
                            catch (Exception ex)
                            {
                                DebugLogger.LogError("[NotificationRepository] Ошибка обработки строки", ex);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.LogError("[NotificationRepository] Ошибка выборки. Пробуем альтернативный метод.", ex);
                        // Альтернативный метод - перебор коллекции
                        result = GetRecentByIteration(keeper.Session, currentUserId, days);
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationRepository] Критическая ошибка получения уведомлений", ex);
            }

            return result;
        }

        /// <summary>
        /// Альтернативный метод получения уведомлений через итерацию
        /// </summary>
        private List<NotificationItem> GetRecentByIteration(IUserSession session, long currentUserId, int days)
        {
            var result = new List<NotificationItem>();
            var cutoffDate = DateTime.Now.AddDays(-days);

            IDBObjectCollection collection = session.GetObjectCollection(_mailTypeId.Value);

            foreach (IDBObject obj in collection)
            {
                try
                {
                    var notification = MapToNotification(obj, session);
                    if (notification == null)
                        continue;

                    // Проверяем получателя
                    if (notification.RecipientId != currentUserId)
                        continue;

                    // Проверяем дату
                    if (notification.CreatedDate < cutoffDate)
                        continue;

                    result.Add(notification);

                    // Ограничение
                    if (result.Count >= 100)
                        break;
                }
                catch (Exception ex)
                {
                    DebugLogger.LogError($"[NotificationRepository] Ошибка обработки объекта {obj.ObjectID}", ex);
                }
            }

            return result;
        }

        /// <summary>
        /// Маппинг IDBObject в NotificationItem
        /// </summary>
        private NotificationItem MapToNotification(IDBObject obj, IUserSession session)
        {
            try
            {
                EnsureMetaData(session);

                var item = new NotificationItem
                {
                    ObjectId = obj.ObjectID
                };

                // Тема
                var subjectAttr = obj.GetAttributeByID(_subjectAttrId.Value);
                item.Subject = subjectAttr?.AsString ?? "(без темы)";

                // Текст
                var bodyAttr = obj.GetAttributeByID(_bodyAttrId.Value);
                item.Body = bodyAttr?.AsString ?? "";

                // Отправитель
                var senderAttr = obj.GetAttributeByID(_senderAttrId.Value);
                if (senderAttr != null)
                {
                    try
                    {
                        item.SenderId = senderAttr.AsInteger ?? 0;
                        if (item.SenderId > 0)
                        {
                            item.SenderName = GetUserName(item.SenderId, session);
                        }
                    }
                    catch
                    {
                        item.SenderName = senderAttr.AsString ?? "";
                    }
                }

                // Получатель
                var recipientAttr = obj.GetAttributeByID(_recipientAttrId.Value);
                if (recipientAttr != null)
                {
                    try
                    {
                        item.RecipientId = recipientAttr.AsInteger ?? 0;
                    }
                    catch { }
                }

                // Дата
                var dateAttr = obj.GetAttributeByID(_dateAttrId.Value);
                item.CreatedDate = dateAttr?.AsDateTime ?? DateTime.MinValue;

                // Приоритет
                var priorityAttr = obj.GetAttributeByID(_priorityAttrId.Value);
                item.Priority = priorityAttr?.AsInteger ?? 0;

                // Вложения
                var attachAttr = obj.GetAttributeByID(_attachmentsAttrId.Value);
                item.AttachmentsCount = attachAttr?.AsInteger ?? 0;

                return item;
            }
            catch (Exception ex)
            {
                DebugLogger.LogError($"[NotificationRepository] Ошибка маппинга объекта {obj.ObjectID}", ex);
                return null;
            }
        }

        /// <summary>
        /// Получить имя пользователя по ID
        /// </summary>
        private string GetUserName(long userId, IUserSession session)
        {
            try
            {
                IDBObject userObj = session.GetObject(userId);
                if (userObj != null)
                {
                    // Пробуем разные атрибуты для имени
                    var nameAttr = userObj.GetAttributeByGuid(new Guid("cad00141-306c-11d8-b4e9-00304f19f545")); // Наименование
                    if (nameAttr != null && !string.IsNullOrEmpty(nameAttr.AsString))
                        return nameAttr.AsString;

                    var desigAttr = userObj.GetAttributeByGuid(new Guid("cad00020-306c-11d8-b4e9-00304f19f545")); // Обозначение
                    if (desigAttr != null && !string.IsNullOrEmpty(desigAttr.AsString))
                        return desigAttr.AsString;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.LogError($"[NotificationRepository] Ошибка получения имени пользователя {userId}", ex);
            }

            return $"Пользователь #{userId}";
        }

        /// <summary>
        /// Инициализация ID метаданных
        /// </summary>
        private void EnsureMetaData(IUserSession session)
        {
            if (_mailTypeId.HasValue)
                return;

            _mailTypeId = MetaDataHelper.GetObjectTypeID(session, new Guid(MailGuids.MAIL_TYPE));
            _subjectAttrId = MetaDataHelper.GetAttributeID(session, new Guid(MailGuids.ATTR_SUBJECT));
            _bodyAttrId = MetaDataHelper.GetAttributeID(session, new Guid(MailGuids.ATTR_BODY));
            _senderAttrId = MetaDataHelper.GetAttributeID(session, new Guid(MailGuids.ATTR_SENDER));
            _recipientAttrId = MetaDataHelper.GetAttributeID(session, new Guid(MailGuids.ATTR_RECIPIENT));
            _dateAttrId = MetaDataHelper.GetAttributeID(session, new Guid(MailGuids.ATTR_DATE));
            _priorityAttrId = MetaDataHelper.GetAttributeID(session, new Guid(MailGuids.ATTR_PRIORITY));
            _attachmentsAttrId = MetaDataHelper.GetAttributeID(session, new Guid(MailGuids.ATTR_ATTACHMENTS));

            DebugLogger.Log($"[NotificationRepository] MetaData initialized: mailType={_mailTypeId}");
        }

        /// <summary>
        /// Получить ID типа почтового сообщения
        /// </summary>
        public long GetMailTypeId()
        {
            if (!_mailTypeId.HasValue)
            {
                using (SessionKeeper keeper = new SessionKeeper())
                {
                    EnsureMetaData(keeper.Session);
                }
            }
            return _mailTypeId.Value;
        }
    }
}
