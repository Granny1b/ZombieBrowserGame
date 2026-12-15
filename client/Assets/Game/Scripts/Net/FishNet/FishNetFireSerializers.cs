using FishNet.Serializing;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Custom FishNet serializer for the slim fire request (<see cref="FireRequestWire"/>, ADR 005 W2): exactly
    /// <see cref="FireRequestCodec.Bytes"/> (12) bytes in <see cref="FireRequestCodec"/>'s layout, instead of FishNet's
    /// generated field-by-field writer (which packs the uints as varints). Registered by FishNet's codegen like
    /// <see cref="FishNetReconcileSerializers"/>. A request cut short is read as the default (direction zero), which the
    /// server rejects as invalid.
    /// </summary>
    public static class FishNetFireSerializers
    {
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

        public static void WriteFireRequestWire(this Writer writer, FireRequestWire value)
        {
            var adapter = new ByteWriter { Writer = writer };
            FireRequestCodec.Write(ref adapter, value);
        }

        public static FireRequestWire ReadFireRequestWire(this Reader reader)
        {
            var adapter = new ByteReader { Reader = reader };
            if (!FireRequestCodec.Read(ref adapter, out var wire))
            {
                while (reader.Remaining > 0 && reader.Remaining < FireRequestCodec.Bytes)
                {
                    reader.ReadUInt8Unpacked(); // cut short: consume it, the default request is rejected as invalid
                }
            }

            return wire;
        }
    }
}
