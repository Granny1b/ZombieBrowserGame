using FishNet.Broadcast;
using FishNet.CodeGenerating;
using FishNet.Serializing;
using Game.Zombies;

namespace Game.Net.FishNet.Zombies
{
    /// <summary>
    /// One tick of the crowd for one client, reliable and ordered (ADR 006 Z6). The byte layout is the library-free
    /// <see cref="ZombieCodec"/>. Null after reading corrupt data.
    /// </summary>
    [UseGlobalCustomSerializer]
    public struct ZombieBroadcast : IBroadcast
    {
        /// <summary>A reused buffer: use it at once.</summary>
        public ZombieMessage Message;
    }

    internal static class ZombieBroadcastSerializers
    {
        private static readonly ZombieMessage Received = new ZombieMessage();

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

        public static void WriteZombieBroadcast(this Writer writer, ZombieBroadcast value)
        {
            var adapter = new ByteWriter { Writer = writer };
            ZombieCodec.Write(ref adapter, value.Message);
        }

        public static ZombieBroadcast ReadZombieBroadcast(this Reader reader)
        {
            var adapter = new ByteReader { Reader = reader };
            return new ZombieBroadcast { Message = ZombieCodec.Read(ref adapter, Received) ? Received : null };
        }
    }
}
