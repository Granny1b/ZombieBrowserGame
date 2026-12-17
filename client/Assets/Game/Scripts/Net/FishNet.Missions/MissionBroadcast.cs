using FishNet.Broadcast;
using FishNet.CodeGenerating;
using FishNet.Serializing;
using Game.Missions;

namespace Game.Net.FishNet.Missions
{
    /// <summary>Server -> one client, reliable: its missions that changed (ADR 013). Null after reading corrupt data.</summary>
    [UseGlobalCustomSerializer]
    public struct MissionBroadcast : IBroadcast
    {
        /// <summary>A reused buffer: use it at once.</summary>
        public MissionMessage Message;
    }

    /// <summary>Client -> server. Not valid after reading corrupt data.</summary>
    [UseGlobalCustomSerializer]
    public struct MissionRequestBroadcast : IBroadcast
    {
        public MissionRequest Request;
        public bool Valid;
    }

    internal static class MissionBroadcastSerializers
    {
        private static readonly MissionMessage Received = new MissionMessage();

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

        public static void WriteMissionBroadcast(this Writer writer, MissionBroadcast value)
        {
            var adapter = new ByteWriter { Writer = writer };
            MissionCodec.Write(ref adapter, value.Message);
        }

        public static MissionBroadcast ReadMissionBroadcast(this Reader reader)
        {
            var adapter = new ByteReader { Reader = reader };
            return new MissionBroadcast { Message = MissionCodec.Read(ref adapter, Received) ? Received : null };
        }

        public static void WriteMissionRequestBroadcast(this Writer writer, MissionRequestBroadcast value)
        {
            var adapter = new ByteWriter { Writer = writer };
            MissionCodec.WriteRequest(ref adapter, value.Request);
        }

        public static MissionRequestBroadcast ReadMissionRequestBroadcast(this Reader reader)
        {
            var adapter = new ByteReader { Reader = reader };
            var valid = MissionCodec.ReadRequest(ref adapter, out var request);
            return new MissionRequestBroadcast { Request = request, Valid = valid };
        }
    }
}
