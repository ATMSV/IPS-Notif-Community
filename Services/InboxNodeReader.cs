using System;
using System.Collections.Generic;
using System.Reflection;
using Intermech.Navigator.DBObjects;
using Intermech.Navigator.Interfaces;
using IPS_Notif.Entities;

namespace IPS_Notif.Services
{
    internal sealed class InboxNodeReader
    {
        private readonly IReadOnlyDictionary<int, InboxKind> _types;
        private readonly Dictionary<Type, PropertyInfo> _statusProperties = new Dictionary<Type, PropertyInfo>();

        public InboxNodeReader(IReadOnlyDictionary<int, InboxKind> types = null)
        {
            _types = types;
        }

        public bool TryRead(INodeID node, out InboxEntry entry)
        {
            entry = default;
            long objectId;
            long versionId;
            int typeId;
            string caption;

            if (node is NodeID mailNode)
            {
                // MailNodeID в IPS 7.0.4 наследует NodeID и не реализует IObjectNodeID.
                objectId = mailNode.ID;
                versionId = mailNode.ObjectID;
                typeId = mailNode.ObjectTypeID;
                caption = mailNode.Caption;
            }
            else if (node is IObjectNodeID objectNode)
            {
                objectId = objectNode.ObjectID;
                versionId = objectNode.ObjectVersionID;
                typeId = objectNode.ObjTypeId;
                caption = objectNode.Caption;
            }
            else
            {
                return false;
            }

            if (objectId <= 0 && versionId <= 0)
                return false;

            var type = node.GetType();
            if (!_statusProperties.TryGetValue(type, out var property))
            {
                property = type.GetProperty("RecipStatus", BindingFlags.Instance | BindingFlags.Public);
                _statusProperties.Add(type, property);
            }

            var status = property?.GetValue(node) as Enum;
            if (status == null || !Enum.IsDefined(status.GetType(), status))
                return false;

            var kind = InboxKind.Unknown;
            _types?.TryGetValue(typeId, out kind);
            entry = new InboxEntry(
                objectId > 0 ? objectId : versionId, caption, status.ToString() == "Unread", kind, versionId);
            return true;
        }
    }
}
