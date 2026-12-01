using System;
using System.Collections.Generic;
using Intermech.Navigator.DBObjects;
using Intermech.Navigator.Interfaces;
using IPS_Notif.Entities;
using IPS_Notif.Services;

// SDK-free checks mirror the two node shapes used by the inbox adapter.
namespace Intermech.Navigator.Interfaces
{
    internal interface INodeID { }
    internal interface IObjectNodeID : INodeID
    {
        long ObjectID { get; }
        long ObjectVersionID { get; }
        int ObjTypeId { get; }
        string Caption { get; }
    }
}

namespace Intermech.Navigator.DBObjects
{
    internal class NodeID : INodeID
    {
        public long ID { get; set; }
        public long ObjectID { get; set; }
        public int ObjectTypeID { get; set; }
        public string Caption { get; set; }
    }
}

internal static class InboxNodeChecks
{
    private enum RecipientStatus { Unread, Read }

    private sealed class MailNodeID : NodeID
    {
        public RecipientStatus RecipStatus { get; set; }
    }

    private sealed class ObjectNode : IObjectNodeID
    {
        public long ObjectID => 43;
        public long ObjectVersionID => 701;
        public int ObjTypeId => 24;
        public string Caption => "Read mail";
        public RecipientStatus RecipStatus => RecipientStatus.Read;
    }

    public static void Run()
    {
        var reader = new InboxNodeReader(new Dictionary<int, InboxKind> { [23] = InboxKind.Task, [24] = InboxKind.Mail });
        var task = new MailNodeID { ID = 42, ObjectID = 700, ObjectTypeID = 23, Caption = "Task" };

        if (!reader.TryRead(task, out var entry) || entry.ObjectId != 42 || entry.ObjectVersionId != 700
            || entry.Kind != InboxKind.Task || !entry.IsUnread || entry.Caption != "Task")
            throw new InvalidOperationException("The legacy mail node must preserve IDs, status and task category.");

        if (reader.TryRead(null, out _) || reader.TryRead(new NodeID { ID = 9 }, out _)
            || reader.TryRead(new MailNodeID { ID = 9, RecipStatus = (RecipientStatus)99 }, out _))
            throw new InvalidOperationException("The inbox reader must skip unsupported nodes and statuses.");

        if (!reader.TryRead(new ObjectNode(), out entry) || entry.ObjectId != 43 || entry.ObjectVersionId != 701
            || entry.IsUnread || entry.Kind != InboxKind.Mail)
            throw new InvalidOperationException("The SDK interface must be supported with its own ID mapping.");

        Console.WriteLine("PASS inbox adapter supports both SDK node shapes and skips unsupported rows");
    }
}
