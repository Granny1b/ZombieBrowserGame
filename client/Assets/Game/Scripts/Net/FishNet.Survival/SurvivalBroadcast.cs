using FishNet.Broadcast;
using FishNet.CodeGenerating;
using FishNet.Serializing;
using Game.Survival;

namespace Game.Net.FishNet.Survival
{
    /// <summary>
    /// Server -> its owner only, reliable: the player's own food, water, marks and use in progress (ADR 023 S7). The bytes
    /// are <see cref="SurvivalStatusCodec"/>'s 14. Not valid after reading corrupt data.
    /// </summary>
    [UseGlobalCustomSerializer]
    public struct SurvivalStatusBroadcast : IBroadcast
    {
        public SurvivalStatus Status;
        public bool Valid;
    }

    internal static class SurvivalSerializers
    {
        // Main thread only, like everything FishNet serializes; used at once.
        private static readonly byte[] Bytes = new byte[SurvivalStatusCodec.Size];

        public static void WriteSurvivalStatusBroadcast(this Writer writer, SurvivalStatusBroadcast value)
        {
            SurvivalStatusCodec.Write(value.Status, Bytes);
            for (var i = 0; i < Bytes.Length; i++)
            {
                writer.WriteUInt8Unpacked(Bytes[i]);
            }
        }

        public static SurvivalStatusBroadcast ReadSurvivalStatusBroadcast(this Reader reader)
        {
            // Never past the end: a short message is read as far as it goes and refused by the codec.
            var count = reader.Remaining < Bytes.Length ? reader.Remaining : Bytes.Length;
            for (var i = 0; i < count; i++)
            {
                Bytes[i] = reader.ReadUInt8Unpacked();
            }

            var valid = SurvivalStatusCodec.TryRead(Bytes, 0, count, out var status);
            return new SurvivalStatusBroadcast { Status = status, Valid = valid };
        }
    }
}
