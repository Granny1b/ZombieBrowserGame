using System;
using System.Collections.Generic;
using System.Text;

namespace Game.Net
{
    [Flags]
    public enum RosterFlags : byte
    {
        None = 0,

        /// <summary>Nobody has this number any more. Comes without a name.</summary>
        Gone = 1,

        /// <summary>In the same party as the one who reads this.</summary>
        Together = 2,

        /// <summary>The one who reads this is an admin. Only ever sent to that player, about itself.</summary>
        Admin = 4,
    }

    /// <summary>What one client is told about one player.</summary>
    public struct RosterEntry : IEquatable<RosterEntry>
    {
        public ushort ClientId;
        public string Name;
        public RosterFlags Flags;

        public bool IsGone => (Flags & RosterFlags.Gone) != 0;

        public bool Equals(RosterEntry other) =>
            ClientId == other.ClientId && Flags == other.Flags && string.Equals(Name, other.Name, StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is RosterEntry other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(ClientId, Flags, Name);
    }

    /// <summary>
    /// The bytes of the roster message, free of the netcode library: count u16, then per player the client id u16, the flags
    /// u8 and, unless it is gone, the name as UTF-8 after its length u8.
    /// </summary>
    public static class RosterCodec
    {
        /// <summary>Longer names are cut.</summary>
        public const int MaxNameLength = 20;

        private const int MaxNameBytes = MaxNameLength * 3; // a UTF-16 unit is at most 3 bytes
        private const int SmallestEntry = 3;

        private static readonly byte[] NameBytes = new byte[MaxNameBytes]; // main thread only

        public static void Write<TWriter>(ref TWriter writer, List<RosterEntry> entries)
            where TWriter : struct, IStateByteWriter
        {
            WriteUInt16(ref writer, (ushort)entries.Count);
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                WriteUInt16(ref writer, entry.ClientId);
                writer.WriteByte((byte)entry.Flags);
                if (entry.IsGone)
                {
                    continue;
                }

                var name = entry.Name ?? string.Empty;
                var length = Encoding.UTF8.GetBytes(name, 0, Math.Min(name.Length, MaxNameLength), NameBytes, 0);
                writer.WriteByte((byte)length);
                for (var b = 0; b < length; b++)
                {
                    writer.WriteByte(NameBytes[b]);
                }
            }
        }

        /// <summary>False when the bytes are broken; <paramref name="entries"/> is empty then.</summary>
        public static bool Read<TReader>(ref TReader reader, List<RosterEntry> entries)
            where TReader : struct, IStateByteReader
        {
            entries.Clear();
            if (TryRead(ref reader, entries))
            {
                return true;
            }

            entries.Clear();
            return false;
        }

        private static bool TryRead<TReader>(ref TReader reader, List<RosterEntry> entries)
            where TReader : struct, IStateByteReader
        {
            if (reader.Remaining < 2)
            {
                return false;
            }

            var count = ReadUInt16(ref reader);
            for (var i = 0; i < count; i++)
            {
                if (reader.Remaining < SmallestEntry)
                {
                    return false;
                }

                var entry = new RosterEntry { ClientId = ReadUInt16(ref reader), Flags = (RosterFlags)reader.ReadByte(), Name = string.Empty };
                if (!entry.IsGone)
                {
                    var length = reader.Remaining > 0 ? reader.ReadByte() : byte.MaxValue;
                    if (length > MaxNameBytes || reader.Remaining < length)
                    {
                        return false;
                    }

                    for (var b = 0; b < length; b++)
                    {
                        NameBytes[b] = reader.ReadByte();
                    }

                    entry.Name = Encoding.UTF8.GetString(NameBytes, 0, length);
                }

                entries.Add(entry);
            }

            return true;
        }

        private static void WriteUInt16<TWriter>(ref TWriter writer, ushort value)
            where TWriter : struct, IStateByteWriter
        {
            writer.WriteByte((byte)value);
            writer.WriteByte((byte)(value >> 8));
        }

        private static ushort ReadUInt16<TReader>(ref TReader reader)
            where TReader : struct, IStateByteReader
        {
            var low = reader.ReadByte();
            return (ushort)(low | reader.ReadByte() << 8);
        }
    }
}
