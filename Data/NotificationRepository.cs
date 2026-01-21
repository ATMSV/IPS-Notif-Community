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
    /// Упрощённая версия без сложных запросов
    /// </summary>
    public class NotificationRepository
    {
        private int? _mailTypeId;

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
                EnsureMetaData();

                IDBObject obj = session.GetObject(objectId);
                if (obj == null)
                    return null;

                // Проверяем тип объекта
                if (_mailTypeId.HasValue && obj.ObjectType != _mailTypeId.Value)
                    return null;

                return MapToNotification(obj, session);
            }
            catch (Exception ex)
            {
                DebugLogger.LogError($"[NotificationRepository] Ошибка проверки объекта {objectId}", ex);
                return null;
            }
        }

        /// <summary>
        /// Получить последние уведомления (упрощённая версия - пустой список)
        /// TODO: Реализовать когда будет понятен API
        /// </summary>
        public List<NotificationItem> GetRecent(int days = 7)
        {
            // Пока возвращаем пустой список
            // Реальные уведомления будут приходить через INotificationService
            return new List<NotificationItem>();
        }

        /// <summary>
        /// Маппинг IDBObject в NotificationItem
        /// </summary>
        private NotificationItem MapToNotification(IDBObject obj, IUserSession session)
        {
            try
            {
                var item = new NotificationItem
                {
                    ObjectId = obj.ObjectID
                };

                // Тема
                try
                {
                    var subjectAttr = obj.GetAttributeByGuid(new Guid(MailGuids.ATTR_SUBJECT));
                    item.Subject = subjectAttr?.AsString ?? "(без темы)";
                }
                catch { item.Subject = "(без темы)"; }

                // Текст
                try
                {
                    var bodyAttr = obj.GetAttributeByGuid(new Guid(MailGuids.ATTR_BODY));
                    item.Body = bodyAttr?.AsString ?? "";
                }
                catch { item.Body = ""; }

                // Дата
                try
                {
                    var dateAttr = obj.GetAttributeByGuid(new Guid(MailGuids.ATTR_DATE));
                    item.CreatedDate = dateAttr?.AsDateTime ?? DateTime.Now;
                }
                catch { item.CreatedDate = DateTime.Now; }

                // Отправитель - пока просто "Система"
                item.SenderName = "IPS PLM";

                return item;
            }
            catch (Exception ex)
            {
                DebugLogger.LogError($"[NotificationRepository] Ошибка маппинга объекта {obj.ObjectID}", ex);
                return null;
            }
        }

        /// <summary>
        /// Инициализация ID метаданных
        /// </summary>
        private void EnsureMetaData()
        {
            if (_mailTypeId.HasValue)
                return;

            try
            {
                // MetaDataHelper.GetObjectTypeID принимает один аргумент - Guid
                _mailTypeId = MetaDataHelper.GetObjectTypeID(new Guid(MailGuids.MAIL_TYPE));
                DebugLogger.Log($"[NotificationRepository] Mail type ID: {_mailTypeId}");
            }
            catch (Exception ex)
            {
                DebugLogger.LogError("[NotificationRepository] Ошибка получения метаданных", ex);
            }
        }

        /// <summary>
        /// Получить ID типа почтового сообщения
        /// </summary>
        public int GetMailTypeId()
        {
            EnsureMetaData();
            return _mailTypeId ?? 0;
        }
    }
}
