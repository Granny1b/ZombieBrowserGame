using System;
using Game.Net;
using UnityEngine;

namespace Game.Zombies
{
    /// <summary>
    /// The byte layout of a crowd message (ADR 006 Z6), free of the netcode library. Tick (4 B), a byte with one bit per
    /// section that is present, then each section as a count and its entries: leave 2 B; enter about 24 B; move 7 B (index 2,
    /// flags 1, yaw 1, step 3 x 1 B from the previous keyframe, or varints when a step does not fit); event 5 B; hit confirm
    /// 5 B. The reader never trusts a count, never reads past the end and refuses a message that does not add up.
    /// </summary>
    public static class ZombieCodec
    {
        /// <summary>Raise it when the meaning of a byte changes: a client with another layout is refused when it joins.</summary>
        public const uint WireVersion = 2;

        public const int MoveBytes = 7;
        public const int EventBytes = 5;
        public const int ConfirmBytes = 5;
        private const int MinEnterBytes = 14;
        private const byte WideStep = 128;

        public static void Write<TWriter>(ref TWriter w, ZombieMessage m)
            where TWriter : struct, IStateByteWriter
        {
            U32(ref w, m.Tick);
            w.WriteByte((byte)((m.Leaves.Count > 0 ? 1 : 0) | (m.Enters.Count > 0 ? 2 : 0) | (m.Moves.Count > 0 ? 4 : 0) |
                               (m.Events.Count > 0 ? 8 : 0) | (m.Confirms.Count > 0 ? 16 : 0)));
            if (m.Leaves.Count > 0)
            {
                Varint(ref w, (uint)m.Leaves.Count);
                foreach (var index in m.Leaves) U16(ref w, index);
            }

            if (m.Enters.Count > 0)
            {
                Varint(ref w, (uint)m.Enters.Count);
                foreach (var e in m.Enters)
                {
                    U16(ref w, e.Index);
                    w.WriteByte(e.Definition);
                    // On its way: the previous keyframe follows. Standing still: one keyframe says it all.
                    var moving = e.To.Tick > m.Tick;
                    U32(ref w, (e.Outfit & 0x0FFFFFFFu) | (e.Dead ? 1u << 28 : 0u) | (moving ? 1u << 29 : 0u) |
                                (e.HelmetLost ? 1u << 30 : 0u));
                    U16(ref w, (int)e.Loss);
                    Key(ref w, e.To);
                    if (moving)
                    {
                        w.WriteByte((byte)Math.Min(255u, e.To.Tick - m.Tick));
                        w.WriteByte((byte)Math.Min(255u, m.Tick - e.From.Tick));
                        Key(ref w, e.From);
                    }
                }
            }

            if (m.Moves.Count > 0)
            {
                Varint(ref w, (uint)m.Moves.Count);
                foreach (var move in m.Moves)
                {
                    var step = move.Step;
                    var wide = !Fits(step.x) || !Fits(step.y) || !Fits(step.z);
                    U16(ref w, move.Index);
                    w.WriteByte((byte)((byte)(move.Flags & ZombieKeyFlags.Known) | (wide ? WideStep : 0)));
                    w.WriteByte(move.Yaw);
                    if (wide)
                    {
                        Signed(ref w, step.x);
                        Signed(ref w, step.y);
                        Signed(ref w, step.z);
                    }
                    else
                    {
                        w.WriteByte((byte)(sbyte)step.x);
                        w.WriteByte((byte)(sbyte)step.y);
                        w.WriteByte((byte)(sbyte)step.z);
                    }
                }
            }

            if (m.Events.Count > 0)
            {
                Varint(ref w, (uint)m.Events.Count);
                foreach (var e in m.Events)
                {
                    U16(ref w, e.Index);
                    // The kind's third bit is bit 7: the two below it were full.
                    w.WriteByte((byte)((int)e.Kind & 3 | (int)e.Part << 2 | (e.Own ? 64 : 0) | ((int)e.Kind & 4) << 5));
                    w.WriteByte(e.Direction);
                    w.WriteByte(e.Data);
                }
            }

            if (m.Confirms.Count > 0)
            {
                Varint(ref w, (uint)m.Confirms.Count);
                foreach (var c in m.Confirms)
                {
                    U16(ref w, c.Index);
                    w.WriteByte((byte)((int)c.Region | (c.Blocked ? 64 : 0) | (c.Killed ? 128 : 0)));
                    U16(ref w, Math.Min(c.DamageCentiHp, ushort.MaxValue));
                }
            }
        }

        /// <summary>
        /// Reads a message. False = corrupt; the message is then cleared.
        /// </summary>
        public static bool Read<TReader>(ref TReader r, ZombieMessage m) where TReader : struct, IStateByteReader
        {
            m.Clear();
            if (r.Remaining < 5)
            {
                return false;
            }

            m.Tick = U32(ref r);
            var sections = r.ReadByte();
            var ok = (sections & ~31) == 0;
            if (ok && (sections & 1) != 0 && (ok = Count(ref r, 2, out var n)))
            {
                for (var i = 0; i < n; i++) m.Leaves.Add(U16(ref r));
            }

            if (ok && (sections & 2) != 0 && (ok = Count(ref r, MinEnterBytes, out n)))
            {
                for (var i = 0; i < n && ok; i++)
                {
                    ok = r.Remaining >= MinEnterBytes;
                    if (!ok) break;
                    var e = new ZombieEnter { Index = U16(ref r), Definition = r.ReadByte() };
                    var bits = U32(ref r);
                    e.Outfit = bits & 0x0FFFFFFFu;
                    e.Dead = (bits & 1u << 28) != 0;
                    e.HelmetLost = (bits & 1u << 30) != 0;
                    e.Loss = ZombieAnatomy.Normalize((LimbLoss)U16(ref r));
                    ok = ReadKey(ref r, ref e.To);
                    e.To.Tick = m.Tick;
                    e.From = e.To;
                    if (ok && (bits & 1u << 29) != 0 && (ok = r.Remaining >= 2))
                    {
                        e.To.Tick = m.Tick + r.ReadByte();
                        var back = r.ReadByte();
                        ok = ReadKey(ref r, ref e.From) && back <= m.Tick;
                        e.From.Tick = m.Tick - back;
                    }

                    if (ok) m.Enters.Add(e);
                }
            }

            if (ok && (sections & 4) != 0 && (ok = Count(ref r, MoveBytes, out n)))
            {
                for (var i = 0; i < n && ok; i++)
                {
                    ok = r.Remaining >= MoveBytes;
                    if (!ok) break;
                    var move = new ZombieMove { Index = U16(ref r) };
                    var flags = r.ReadByte();
                    move.Flags = (ZombieKeyFlags)flags & ZombieKeyFlags.Known;
                    move.Yaw = r.ReadByte();
                    if ((flags & WideStep) != 0)
                    {
                        ok = Signed(ref r, out var x) & Signed(ref r, out var y) & Signed(ref r, out var z);
                        move.Step = new Vector3Int(x, y, z);
                    }
                    else
                    {
                        move.Step = new Vector3Int((sbyte)r.ReadByte(), (sbyte)r.ReadByte(), (sbyte)r.ReadByte());
                    }

                    if (ok) m.Moves.Add(move);
                }
            }

            if (ok && (sections & 8) != 0 && (ok = Count(ref r, EventBytes, out n)))
            {
                for (var i = 0; i < n && ok; i++)
                {
                    var e = new ZombieEvent { Index = U16(ref r), Tick = m.Tick, ShooterClientId = -1 };
                    var what = r.ReadByte();
                    e.Kind = (ZombieEventKind)(what & 3 | what >> 5 & 4);
                    e.Part = (ZombiePart)(what >> 2 & 15);
                    e.Own = (what & 64) != 0;
                    e.Direction = r.ReadByte();
                    e.Data = r.ReadByte();
                    ok = (int)e.Part < ZombieAnatomy.Count && e.Kind <= ZombieEventKind.HelmetLost;
                    if (ok) m.Events.Add(e);
                }
            }

            if (ok && (sections & 16) != 0 && (ok = Count(ref r, ConfirmBytes, out n)))
            {
                for (var i = 0; i < n; i++)
                {
                    var c = new ZombieConfirm { Index = U16(ref r) };
                    var what = r.ReadByte();
                    c.Region = (HitboxRegion)(what & 7);
                    c.Blocked = (what & 64) != 0;
                    c.Killed = (what & 128) != 0;
                    c.DamageCentiHp = U16(ref r);
                    m.Confirms.Add(c);
                }
            }

            if (!ok)
            {
                m.Clear();
            }

            return ok;
        }

        private static bool Fits(int step) => step >= sbyte.MinValue && step <= sbyte.MaxValue;

        private static void Key<TWriter>(ref TWriter w, in ZombieKey key) where TWriter : struct, IStateByteWriter
        {
            w.WriteByte((byte)(key.Flags & ZombieKeyFlags.Known));
            w.WriteByte(key.Yaw);
            Signed(ref w, key.Feet.x);
            Signed(ref w, key.Feet.y);
            Signed(ref w, key.Feet.z);
        }

        private static bool ReadKey<TReader>(ref TReader r, ref ZombieKey key) where TReader : struct, IStateByteReader
        {
            if (r.Remaining < 5)
            {
                return false;
            }

            key.Flags = (ZombieKeyFlags)r.ReadByte() & ZombieKeyFlags.Known;
            key.Yaw = r.ReadByte();
            if (!Signed(ref r, out var x) || !Signed(ref r, out var y) || !Signed(ref r, out var z))
            {
                return false;
            }

            key.Feet = new Vector3Int(x, y, z);
            return true;
        }

        private static bool Count<TReader>(ref TReader r, int entryBytes, out int count) where TReader : struct, IStateByteReader
        {
            count = 0;
            if (!Varint(ref r, out var value) || value > (uint)(r.Remaining / entryBytes))
            {
                return false;
            }

            count = (int)value;
            return true;
        }

        private static void U16<TWriter>(ref TWriter w, int value) where TWriter : struct, IStateByteWriter
        {
            w.WriteByte((byte)value);
            w.WriteByte((byte)(value >> 8));
        }

        private static int U16<TReader>(ref TReader r) where TReader : struct, IStateByteReader => r.ReadByte() | r.ReadByte() << 8;

        private static void U32<TWriter>(ref TWriter w, uint value) where TWriter : struct, IStateByteWriter
        {
            for (var shift = 0; shift < 32; shift += 8) w.WriteByte((byte)(value >> shift));
        }

        private static uint U32<TReader>(ref TReader r) where TReader : struct, IStateByteReader =>
            (uint)(r.ReadByte() | r.ReadByte() << 8 | r.ReadByte() << 16) | (uint)r.ReadByte() << 24;

        private static void Varint<TWriter>(ref TWriter w, uint value) where TWriter : struct, IStateByteWriter
        {
            while (value >= 128u)
            {
                w.WriteByte((byte)(value | 128u));
                value >>= 7;
            }

            w.WriteByte((byte)value);
        }

        private static bool Varint<TReader>(ref TReader r, out uint value) where TReader : struct, IStateByteReader
        {
            value = 0u;
            for (var shift = 0; shift < 35; shift += 7)
            {
                if (r.Remaining < 1)
                {
                    return false;
                }

                var b = r.ReadByte();
                value |= (uint)(b & 127) << shift;
                if ((b & 128) == 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static void Signed<TWriter>(ref TWriter w, int value) where TWriter : struct, IStateByteWriter =>
            Varint(ref w, (uint)(value << 1 ^ value >> 31));

        private static bool Signed<TReader>(ref TReader r, out int value) where TReader : struct, IStateByteReader
        {
            var ok = Varint(ref r, out var raw);
            value = (int)(raw >> 1) ^ -(int)(raw & 1u);
            // Beyond the pose grid the conversion to metres is not exact, so no honest server sends it.
            return ok && value >= -2 * PoseQuantization.MaxGrid && value <= 2 * PoseQuantization.MaxGrid;
        }
    }
}
