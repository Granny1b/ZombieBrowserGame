using FishNet.Broadcast;
using FishNet.CodeGenerating;
using FishNet.Serializing;
using Game.Admin;

namespace Game.Net.FishNet.Admin
{
    /// <summary>Client -> server, reliable (ADR 017). Anybody can send one: who it was says the connection only. Not valid after reading corrupt data.</summary>
    [UseGlobalCustomSerializer]
    public struct AdminRequestBroadcast : IBroadcast
    {
        public AdminRequest Request;
        public bool Valid;
    }

    /// <summary>Server -> one admin, reliable. Null after reading corrupt data.</summary>
    [UseGlobalCustomSerializer]
    public struct AdminStateBroadcast : IBroadcast
    {
        /// <summary>A reused buffer: use it at once.</summary>
        public AdminMessage Message;
    }

    /// <summary>Server -> everybody, reliable: one line on the screen (ADR 045). Not valid after reading corrupt data.</summary>
    [UseGlobalCustomSerializer]
    public struct ServerNewsBroadcast : IBroadcast
    {
        public ServerNews News;
        public bool Valid;
    }

    internal static class AdminBroadcastSerializers
    {
        private static readonly AdminMessage Received = new AdminMessage();

        private struct ByteWriter : IStateByteWriter
        {
            public Writer Writer;
            public void WriteByte(byte value) => Writer.WriteUInt8Unpacked(value);
        }

        private struct ByteReader : IStateByteReader
        {
            public Reader Reader;
            public int Remaining => Reader.Remaining;
            public byte ReadByte() => Reader.ReadUInt8Unpacked();
        }

        public static void WriteAdminRequestBroadcast(this Writer writer, AdminRequestBroadcast value)
        {
            var adapter = new ByteWriter { Writer = writer };
            AdminCodec.WriteRequest(ref adapter, value.Request);
        }

        public static AdminRequestBroadcast ReadAdminRequestBroadcast(this Reader reader)
        {
            var adapter = new ByteReader { Reader = reader };
            var valid = AdminCodec.ReadRequest(ref adapter, out var request);
            return new AdminRequestBroadcast { Request = request, Valid = valid };
        }

        public static void WriteAdminStateBroadcast(this Writer writer, AdminStateBroadcast value)
        {
            var adapter = new ByteWriter { Writer = writer };
            AdminCodec.Write(ref adapter, value.Message);
        }

        public static AdminStateBroadcast ReadAdminStateBroadcast(this Reader reader)
        {
            var adapter = new ByteReader { Reader = reader };
            return new AdminStateBroadcast { Message = AdminCodec.Read(ref adapter, Received) ? Received : null };
        }

        public static void WriteServerNewsBroadcast(this Writer writer, ServerNewsBroadcast value)
        {
            var adapter = new ByteWriter { Writer = writer };
            AdminCodec.WriteNews(ref adapter, value.News);
        }

        public static ServerNewsBroadcast ReadServerNewsBroadcast(this Reader reader)
        {
            var adapter = new ByteReader { Reader = reader };
            var valid = AdminCodec.ReadNews(ref adapter, out var news);
            return new ServerNewsBroadcast { News = news, Valid = valid };
        }
    }
}
