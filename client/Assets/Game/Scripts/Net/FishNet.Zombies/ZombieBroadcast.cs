using FishNet.Broadcast;
using FishNet.CodeGenerating;
using FishNet.Serializing;
using Game.Zombies;

namespace Game.Net.FishNet.Zombies
{
    /// <summary>
    /// One tick of the crowd for one client. It must arrive, and in order (ADR 006 Z6): see FishNetZombies.ChannelTo. The byte layout is the library-free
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

        /// <summary>Bytes of the message written last, without the library's header (packet id, key and length: 5 to 6 B).</summary>
        internal static int LastBytes { get; private set; }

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
            var start = writer.Length;
            ZombieCodec.Write(ref adapter, value.Message);
            LastBytes = writer.Length - start;
        }

        public static ZombieBroadcast ReadZombieBroadcast(this Reader reader)
        {
            var adapter = new ByteReader { Reader = reader };
            return new ZombieBroadcast { Message = ZombieCodec.Read(ref adapter, Received) ? Received : null };
        }
    }
}
