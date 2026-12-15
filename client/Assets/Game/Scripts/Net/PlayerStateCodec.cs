using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Net
{
    /// <summary>Byte output of <see cref="PlayerStateCodec"/> (the netcode adapter wraps its writer; tests use a byte array).</summary>
    public interface IStateByteWriter
    {
        void WriteByte(byte value);
    }

    /// <summary>Byte input of <see cref="PlayerStateCodec"/>. <see cref="Remaining"/> is an upper bound of what may be read.</summary>
    public interface IStateByteReader
    {
        int Remaining { get; }
        byte ReadByte();
    }

    /// <summary>
    /// The byte layout of the remote-player state message (ADR 001 M6, ADR 003 step S5), library-free so EditMode tests
    /// can round-trip it (the FishNet serializer only adapts its writer and reader). Layout:
    /// tick (4 bytes, little-endian), entry count (varint), and when there are entries the first entry's feet as grid
    /// coordinates (3 signed varints: the origin), then per entry: object id (2 bytes), feet offset from the origin
    /// (x 2 bytes, y signed varint: 1 byte within +-63 grid steps = +-0.49 m, at most 3, z 2 bytes), yaw (2 bytes),
    /// pitch (1 byte, <see cref="PoseQuantization.PackPitch"/>) and <see cref="PoseFlags"/> (1 byte): 11 bytes on level
    /// ground, at most <see cref="MaxEntryBytes"/>. The varints are zigzag LEB128 (7 bits per byte), the same encoding
    /// as FishNet's packed whole numbers, so the sizes are what they were before the codec existed.
    /// Reading never trusts the count: a count that cannot fit the bytes left is cut to what can (the corrupt-count
    /// guard), and no read goes past <see cref="IStateByteReader.Remaining"/>.
    /// </summary>
    public static class PlayerStateCodec
    {
        /// <summary>Object id 2 + x 2 + y (varint, at most 3 for a 16-bit offset) + z 2 + yaw 2 + pitch 1 + flags 1.</summary>
        public const int MaxEntryBytes = 13;

        /// <summary>The same with a 1-byte y offset (level ground): the smallest possible entry.</summary>
        public const int MinEntryBytes = 11;

        /// <summary>Upper bound of everything in a message but the entries: tick 4, count up to 3, origin 3 x up to 4 (grid values up to 2^24).</summary>
        public const int MaxHeaderBytes = 4 + 3 + 3 * 4;

        /// <summary>
        /// Writes one message: <paramref name="tick"/> and the entries of <paramref name="states"/> (may be null or
        /// empty). All entries must lie within <see cref="PoseQuantization.FitsOffset"/> of the first one
        /// (<see cref="PoseQuantization.TakeChunk"/> makes sure); offsets beyond that are clamped.
        /// </summary>
        public static void Write<TWriter>(ref TWriter writer, uint tick, List<QuantizedPose> states)
            where TWriter : struct, IStateByteWriter
        {
            WriteUInt32(ref writer, tick);
            var count = states?.Count ?? 0;
            WriteVarint(ref writer, (ulong)count);
            if (count == 0)
            {
                return;
            }

            var origin = states[0].Feet;
            WriteSigned(ref writer, origin.x);
            WriteSigned(ref writer, origin.y);
            WriteSigned(ref writer, origin.z);
            for (var i = 0; i < count; i++)
            {
                var entry = states[i];
                WriteUInt16(ref writer, (ushort)entry.ObjectId);
                WriteUInt16(ref writer, (ushort)Offset(entry.Feet.x, origin.x));
                WriteSigned(ref writer, Offset(entry.Feet.y, origin.y));
                WriteUInt16(ref writer, (ushort)Offset(entry.Feet.z, origin.z));
                WriteUInt16(ref writer, entry.Yaw);
                writer.WriteByte(entry.Pitch);
                writer.WriteByte((byte)(entry.Flags & PoseFlags.Known));
            }
        }

        /// <summary>
        /// Reads one message into <paramref name="states"/> (cleared first) and returns its tick. Returns false when the
        /// data was cut short or the count did not fit (corrupt): the entries read completely are kept, nothing past
        /// <see cref="IStateByteReader.Remaining"/> is read.
        /// </summary>
        public static bool Read<TReader>(ref TReader reader, List<QuantizedPose> states, out uint tick)
            where TReader : struct, IStateByteReader
        {
            states.Clear();
            tick = 0u;
            if (reader.Remaining < 4)
            {
                return false;
            }

            tick = ReadUInt32(ref reader);
            if (!TryReadVarint(ref reader, out var rawCount))
            {
                return false;
            }

            if (rawCount == 0)
            {
                return true;
            }

            if (!TryReadGrid(ref reader, out var ox) || !TryReadGrid(ref reader, out var oy) || !TryReadGrid(ref reader, out var oz))
            {
                return false;
            }

            var intact = true;
            var count = rawCount > int.MaxValue ? (long)int.MaxValue : (long)rawCount;
            if (count * MinEntryBytes > reader.Remaining)
            {
                // Corrupt: read nothing more than is there.
                count = reader.Remaining / MaxEntryBytes;
                intact = false;
            }

            for (var i = 0; i < count; i++)
            {
                if (reader.Remaining < MinEntryBytes)
                {
                    return false;
                }

                var objectId = ReadUInt16(ref reader);
                var x = ox + (short)ReadUInt16(ref reader);
                if (!TryReadSigned(ref reader, out var dy) || reader.Remaining < 6)
                {
                    return false;
                }

                var y = (int)Math.Max(-PoseQuantization.MaxGrid, Math.Min(PoseQuantization.MaxGrid, oy + dy));
                var z = oz + (short)ReadUInt16(ref reader);
                var yaw = ReadUInt16(ref reader);
                var pitch = reader.ReadByte();
                var flags = (PoseFlags)reader.ReadByte() & PoseFlags.Known;
                states.Add(new QuantizedPose
                {
                    ObjectId = objectId,
                    Feet = new Vector3Int(x, y, z),
                    Yaw = yaw,
                    Pitch = pitch,
                    Flags = flags,
                });
            }

            return intact;
        }

        /// <summary>Bytes <see cref="Write{TWriter}"/> uses for <paramref name="states"/> (for tests and budgets).</summary>
        public static int Size(uint tick, List<QuantizedPose> states)
        {
            var counter = new CountingWriter();
            Write(ref counter, tick, states);
            return counter.Count;
        }

        private struct CountingWriter : IStateByteWriter
        {
            public int Count;
            public void WriteByte(byte value) => Count++;
        }

        private static long Offset(int value, int origin) =>
            Math.Max(short.MinValue, Math.Min(short.MaxValue, (long)value - origin));

        // ------------------------------------------------------------------ primitives

        private static void WriteUInt16<TWriter>(ref TWriter writer, ushort value) where TWriter : struct, IStateByteWriter
        {
            writer.WriteByte((byte)value);
            writer.WriteByte((byte)(value >> 8));
        }

        private static void WriteUInt32<TWriter>(ref TWriter writer, uint value) where TWriter : struct, IStateByteWriter
        {
            writer.WriteByte((byte)value);
            writer.WriteByte((byte)(value >> 8));
            writer.WriteByte((byte)(value >> 16));
            writer.WriteByte((byte)(value >> 24));
        }

        private static void WriteSigned<TWriter>(ref TWriter writer, long value) where TWriter : struct, IStateByteWriter =>
            WriteVarint(ref writer, (ulong)((value << 1) ^ (value >> 63)));

        private static void WriteVarint<TWriter>(ref TWriter writer, ulong value) where TWriter : struct, IStateByteWriter
        {
            while (value > 127)
            {
                writer.WriteByte((byte)((value & 0x7F) | 0x80));
                value >>= 7;
            }

            writer.WriteByte((byte)value);
        }

        private static ushort ReadUInt16<TReader>(ref TReader reader) where TReader : struct, IStateByteReader =>
            (ushort)(reader.ReadByte() | reader.ReadByte() << 8);

        private static uint ReadUInt32<TReader>(ref TReader reader) where TReader : struct, IStateByteReader =>
            reader.ReadByte() | (uint)reader.ReadByte() << 8 | (uint)reader.ReadByte() << 16 | (uint)reader.ReadByte() << 24;

        /// <summary>At most 10 bytes (a ulong), never past <see cref="IStateByteReader.Remaining"/>.</summary>
        private static bool TryReadVarint<TReader>(ref TReader reader, out ulong value) where TReader : struct, IStateByteReader
        {
            value = 0;
            for (var shift = 0; shift < 70; shift += 7)
            {
                if (reader.Remaining <= 0)
                {
                    return false;
                }

                var b = reader.ReadByte();
                value |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryReadSigned<TReader>(ref TReader reader, out long value) where TReader : struct, IStateByteReader
        {
            var ok = TryReadVarint(ref reader, out var raw);
            value = (long)(raw >> 1) ^ -((long)raw & 1);
            return ok;
        }

        private static bool TryReadGrid<TReader>(ref TReader reader, out int value) where TReader : struct, IStateByteReader
        {
            var ok = TryReadSigned(ref reader, out var raw);
            value = (int)Math.Max(-PoseQuantization.MaxGrid, Math.Min(PoseQuantization.MaxGrid, raw));
            return ok;
        }
    }
}
