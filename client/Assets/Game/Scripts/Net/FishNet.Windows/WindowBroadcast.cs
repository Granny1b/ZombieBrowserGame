using FishNet.Broadcast;
using FishNet.CodeGenerating;
using FishNet.Serializing;
using Game.Windows;

namespace Game.Net.FishNet.Windows
{
    /// <summary>
    /// Server -> every authenticated client, reliable: which windows are broken, and which broke since that client's last
    /// message (ADR 024 W10). The bytes are <see cref="WindowCodec"/>'s. Not valid after reading corrupt data.
    /// </summary>
    [UseGlobalCustomSerializer]
    public struct WindowBroadcast : IBroadcast
    {
        public int Count;
        public ulong Broken;
        public ulong Fresh;
        public bool Valid;
    }

    internal static class WindowSerializers
    {
        // Main thread only, like everything FishNet serializes; used at once.
        private static readonly byte[] Bytes = new byte[WindowCodec.MaxSize];

        public static void WriteWindowBroadcast(this Writer writer, WindowBroadcast value)
        {
            var length = WindowCodec.Write(value.Count, value.Broken, value.Fresh, Bytes);
            for (var i = 0; i < length; i++)
            {
                writer.WriteUInt8Unpacked(Bytes[i]);
            }
        }

        public static WindowBroadcast ReadWindowBroadcast(this Reader reader)
        {
            // Never past the end: the header says how long the rest is; a short message is refused by the codec.
            var length = 0;
            while (length < WindowCodec.HeaderSize && reader.Remaining > 0)
            {
                Bytes[length++] = reader.ReadUInt8Unpacked();
            }

            if (length == WindowCodec.HeaderSize && Bytes[0] == WindowCodec.Version && Bytes[1] <= WindowSet.MaxWindows)
            {
                var size = WindowCodec.Size(Bytes[1]);
                while (length < size && reader.Remaining > 0)
                {
                    Bytes[length++] = reader.ReadUInt8Unpacked();
                }
            }

            var valid = WindowCodec.TryRead(Bytes, length, out var count, out var broken, out var fresh);
            return new WindowBroadcast { Count = count, Broken = broken, Fresh = fresh, Valid = valid };
        }
    }
}
