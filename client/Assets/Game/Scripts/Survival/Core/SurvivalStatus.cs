using System;

namespace Game.Survival
{
    [Flags]
    public enum SurvivalFlags : byte
    {
        None = 0,
        Bleeding = 1,

        /// <summary>Food is empty.</summary>
        Starving = 2,

        /// <summary>Water is empty.</summary>
        Thirsty = 4,

        All = Bleeding | Starving | Thirsty,
    }

    /// <summary>
    /// What the owner is told about its own needs (ADR 023 S7): food, water, the marks and the item in use. Display only:
    /// the client shows it and decides nothing with it.
    /// </summary>
    public struct SurvivalStatus : IEquatable<SurvivalStatus>
    {
        /// <summary>Per mille, 0 to 1000.</summary>
        public ushort Food;

        public ushort Water;
        public SurvivalFlags Flags;

        /// <summary>Catalog index of the item in use, -1 = none.</summary>
        public short UseItem;

        /// <summary>The server tick the use started on.</summary>
        public uint UseStartTick;

        /// <summary>How long it takes, ticks; 0 when nothing is in use.</summary>
        public ushort UseTicks;

        public bool IsBleeding => (Flags & SurvivalFlags.Bleeding) != 0;
        public bool IsStarving => (Flags & SurvivalFlags.Starving) != 0;
        public bool IsThirsty => (Flags & SurvivalFlags.Thirsty) != 0;
        public bool IsUsing => UseItem >= 0;

        /// <summary>Nothing known: full, no marks, nothing in use.</summary>
        public static SurvivalStatus Healthy => new SurvivalStatus
        {
            Food = SurvivalSettings.Full, Water = SurvivalSettings.Full, UseItem = -1,
        };

        /// <summary>What the server's state looks like to its owner.</summary>
        public static SurvivalStatus Of(in SurvivalState state)
        {
            var flags = (state.Bleeding ? SurvivalFlags.Bleeding : 0) | (state.IsStarving ? SurvivalFlags.Starving : 0) |
                        (state.IsThirsty ? SurvivalFlags.Thirsty : 0);
            var inUse = state.IsUsing && state.UseItem <= short.MaxValue;
            var ticks = inUse ? state.UseTicks : 0;
            return new SurvivalStatus
            {
                Food = (ushort)SurvivalState.Clamp(state.Food),
                Water = (ushort)SurvivalState.Clamp(state.Water),
                Flags = flags,
                UseItem = (short)(inUse ? state.UseItem : -1),
                UseStartTick = inUse ? state.UseStartTick : 0u,
                UseTicks = (ushort)(ticks < 1 ? (inUse ? 1 : 0) : ticks > ushort.MaxValue ? ushort.MaxValue : ticks),
            };
        }

        /// <summary>
        /// S7: send when a mark or the use changed, or food or water crossed a whole percent. The caller keeps it to at most
        /// twice a second.
        /// </summary>
        public static bool ShouldSend(in SurvivalStatus previous, in SurvivalStatus next) =>
            previous.Flags != next.Flags || previous.UseItem != next.UseItem || previous.UseStartTick != next.UseStartTick ||
            previous.UseTicks != next.UseTicks || previous.Food / 10 != next.Food / 10 || previous.Water / 10 != next.Water / 10;

        public bool Equals(SurvivalStatus other) =>
            Food == other.Food && Water == other.Water && Flags == other.Flags && UseItem == other.UseItem &&
            UseStartTick == other.UseStartTick && UseTicks == other.UseTicks;

        public override bool Equals(object obj) => obj is SurvivalStatus other && Equals(other);

        public override int GetHashCode() =>
            unchecked((((Food * 1009 + Water) * 31 + (int)Flags) * 31 + UseItem) * 31 + (int)UseStartTick * 17 + UseTicks);

        public override string ToString() =>
            $"food {Food}, water {Water}, {Flags}" + (IsUsing ? $", using {UseItem} from {UseStartTick} for {UseTicks}" : string.Empty);
    }

    /// <summary>
    /// The bytes of <see cref="SurvivalStatus"/> (ADR 023 S7): always <see cref="Size"/>, little-endian. Reading never reads
    /// past the end, never throws and refuses anything this build would not write. Raise <see cref="Version"/> with every
    /// change of the bytes: it is the <c>survival</c> part of the join hash, so mismatched builds refuse each other.
    /// </summary>
    public static class SurvivalStatusCodec
    {
        public const byte Version = 1;

        /// <summary>Version 1, food 2, water 2, flags 1, item 2, start tick 4, length 2.</summary>
        public const int Size = 14;

        /// <summary>Writes <see cref="Size"/> bytes at <paramref name="offset"/>; returns how many. 0 when they do not fit.</summary>
        public static int Write(in SurvivalStatus status, byte[] into, int offset = 0)
        {
            if (into == null || offset < 0 || into.Length - offset < Size)
            {
                return 0;
            }

            into[offset] = Version;
            PutU16(into, offset + 1, status.Food);
            PutU16(into, offset + 3, status.Water);
            into[offset + 5] = (byte)status.Flags;
            PutU16(into, offset + 6, unchecked((ushort)status.UseItem));
            PutU16(into, offset + 8, (ushort)status.UseStartTick);
            PutU16(into, offset + 10, (ushort)(status.UseStartTick >> 16));
            PutU16(into, offset + 12, status.UseTicks);
            return Size;
        }

        /// <summary>False: too short, another version or values this build never writes.</summary>
        public static bool TryRead(byte[] from, int offset, int count, out SurvivalStatus status)
        {
            status = SurvivalStatus.Healthy;
            if (from == null || offset < 0 || count < Size || from.Length - offset < Size || from[offset] != Version)
            {
                return false;
            }

            var read = new SurvivalStatus
            {
                Food = U16(from, offset + 1),
                Water = U16(from, offset + 3),
                Flags = (SurvivalFlags)from[offset + 5],
                UseItem = unchecked((short)U16(from, offset + 6)),
                UseStartTick = U16(from, offset + 8) | (uint)U16(from, offset + 10) << 16,
                UseTicks = U16(from, offset + 12),
            };

            var usingOk = read.UseItem >= 0 ? read.UseTicks > 0
                : read.UseItem == -1 && read.UseTicks == 0 && read.UseStartTick == 0u;
            if (read.Food > SurvivalSettings.Full || read.Water > SurvivalSettings.Full ||
                (read.Flags & ~SurvivalFlags.All) != 0 || !usingOk)
            {
                return false;
            }

            status = read;
            return true;
        }

        private static void PutU16(byte[] into, int at, ushort value)
        {
            into[at] = (byte)value;
            into[at + 1] = (byte)(value >> 8);
        }

        private static ushort U16(byte[] from, int at) => (ushort)(from[at] | from[at + 1] << 8);
    }
}
