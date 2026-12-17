using System.Collections.Generic;
using FishNet.Broadcast;
using FishNet.CodeGenerating;
using FishNet.Serializing;
using Game.Social;

namespace Game.Net.FishNet.Party
{
    /// <summary>
    /// Server -> one client, reliable: the other members of its party and who has just left it (<see cref="PartyCodec"/>).
    /// Null after reading corrupt data.
    /// </summary>
    [UseGlobalCustomSerializer]
    public struct PartyPositionsBroadcast : IBroadcast
    {
        /// <summary>A reused list: use it at once.</summary>
        public List<PartyEntry> Entries;
    }

    internal static class PartySerializers
    {
        private static readonly List<PartyEntry> Received = new List<PartyEntry>();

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

        public static void WritePartyPositionsBroadcast(this Writer writer, PartyPositionsBroadcast value)
        {
            var adapter = new ByteWriter { Writer = writer };
            PartyCodec.Write(ref adapter, value.Entries);
        }

        public static PartyPositionsBroadcast ReadPartyPositionsBroadcast(this Reader reader)
        {
            var adapter = new ByteReader { Reader = reader };
            return new PartyPositionsBroadcast { Entries = PartyCodec.Read(ref adapter, Received) ? Received : null };
        }
    }
}
