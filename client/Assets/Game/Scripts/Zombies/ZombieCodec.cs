using System;
using Game.Net;
using UnityEngine;

namespace Game.Zombies
{
    /// <summary>
    /// The byte layout of a crowd message (ADR 006 Z6), free of the netcode library. Tick (4 B), a byte with one bit per
    /// section that is present, then each section as a count and its entries. An index is the gap to the entry before it, mostly
    /// 1 B. Leave 1 B; enter about 23 B; move 4 to 5 B (index, flags, yaw when it turned, a step from the previous keyframe of
    /// 0, 2 or 3 B, or varints when it does not fit); event 4 B; hit confirm 4 B (ADR 025). The reader never trusts a count,
    /// never reads past the end and refuses a message that does not add up.
    /// </summary>
    public static class ZombieCodec
    {
        /// <summary>Raise it when the meaning of a byte changes: a client with another layout is refused when it joins.</summary>
        public const uint WireVersion = 3;

        // The least an entry can take: what a count is checked against.
        private const int MinLeaveBytes = 1;
        private const int MinEnterBytes = 13;
        private const int MinMoveBytes = 2;
        private const int EventBytes = 4;
        private const int ConfirmBytes = 4;

        // The first byte of a move: the key's flags (5 bits), then these.
        private const int KeepsYaw = 32;
        private const int StepShift = 6;

        /// <summary>How a step is written: nothing, x and z in 6 bits and y in 4 (a near zombie), a byte each, or varints.</summary>
        private enum StepForm
        {
            None = 0,
            Short = 1,
            Bytes = 2,
            Wide = 3,
        }

        public static void Write<TWriter>(ref TWriter w, ZombieMessage m)
            where TWriter : struct, IStateByteWriter
        {
            U32(ref w, m.Tick);
            w.WriteByte((byte)((m.Leaves.Count > 0 ? 1 : 0) | (m.Enters.Count > 0 ? 2 : 0) | (m.Moves.Count > 0 ? 4 : 0) |
                               (m.Events.Count > 0 ? 8 : 0) | (m.Confirms.Count > 0 ? 16 : 0)));
            if (m.Leaves.Count > 0)
            {
                Varint(ref w, (uint)m.Leaves.Count);
                var last = 0;
                foreach (var index in m.Leaves) Index(ref w, index, ref last);
            }

            if (m.Enters.Count > 0)
            {
                Varint(ref w, (uint)m.Enters.Count);
                var last = 0;
                foreach (var e in m.Enters)
                {
                    Index(ref w, e.Index, ref last);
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
                var next = 0;
                foreach (var move in m.Moves)
                {
                    var step = move.Step;
                    var form = Form(step);
                    Varint(ref w, (uint)(move.Index - next)); // ascending, so never negative
                    next = move.Index + 1;
                    w.WriteByte((byte)((int)(move.Flags & ZombieKeyFlags.Known) | (move.KeepsYaw ? KeepsYaw : 0) | (int)form << StepShift));
                    if (!move.KeepsYaw)
                    {
                        w.WriteByte(move.Yaw);
                    }

                    switch (form)
                    {
                        case StepForm.Short:
                            U16(ref w, step.x & 63 | (step.z & 63) << 6 | (step.y & 15) << 12);
                            break;
                        case StepForm.Bytes:
                            w.WriteByte((byte)(sbyte)step.x);
                            w.WriteByte((byte)(sbyte)step.y);
                            w.WriteByte((byte)(sbyte)step.z);
                            break;
                        case StepForm.Wide:
                            Signed(ref w, step.x);
                            Signed(ref w, step.y);
                            Signed(ref w, step.z);
                            break;
                    }
                }
            }

            if (m.Events.Count > 0)
            {
                Varint(ref w, (uint)m.Events.Count);
                var last = 0;
                foreach (var e in m.Events)
                {
                    Index(ref w, e.Index, ref last);
                    // The kind's third bit is bit 7: the two below it were full.
                    w.WriteByte((byte)((int)e.Kind & 3 | (int)e.Part << 2 | (e.Own ? 64 : 0) | ((int)e.Kind & 4) << 5));
                    w.WriteByte(e.Direction);
                    w.WriteByte(e.Data);
                }
            }

            if (m.Confirms.Count > 0)
            {
                Varint(ref w, (uint)m.Confirms.Count);
                var last = 0;
                foreach (var c in m.Confirms)
                {
                    Index(ref w, c.Index, ref last);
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
            if (ok && (sections & 1) != 0 && (ok = Count(ref r, MinLeaveBytes, out var n)))
            {
                var last = 0;
                for (var i = 0; i < n && ok; i++)
                {
                    ok = Index(ref r, ref last);
                    if (ok) m.Leaves.Add(last);
                }
            }

            if (ok && (sections & 2) != 0 && (ok = Count(ref r, MinEnterBytes, out n)))
            {
                var last = 0;
                for (var i = 0; i < n && ok; i++)
                {
                    ok = Index(ref r, ref last) && r.Remaining >= MinEnterBytes - 1;
                    if (!ok) break;
                    var e = new ZombieEnter { Index = last, Definition = r.ReadByte() };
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

            if (ok && (sections & 4) != 0 && (ok = Count(ref r, MinMoveBytes, out n)))
            {
                var next = 0u;
                for (var i = 0; i < n && ok; i++)
                {
                    ok = Varint(ref r, out var gap) && gap <= ushort.MaxValue && next + gap <= ushort.MaxValue && r.Remaining >= 1;
                    if (!ok) break;
                    next += gap;
                    var move = new ZombieMove { Index = (int)next++ };
                    var head = r.ReadByte();
                    var form = (StepForm)(head >> StepShift);
                    move.Flags = (ZombieKeyFlags)head & ZombieKeyFlags.Known;
                    move.KeepsYaw = (head & KeepsYaw) != 0;
                    ok = r.Remaining >= (move.KeepsYaw ? 0 : 1) + (form == StepForm.Short ? 2 : form == StepForm.None ? 0 : 3);
                    if (!ok) break;
                    if (!move.KeepsYaw)
                    {
                        move.Yaw = r.ReadByte();
                    }

                    switch (form)
                    {
                        case StepForm.Short:
                            var bits = U16(ref r);
                            move.Step = new Vector3Int(bits << 26 >> 26, bits << 16 >> 28, bits << 20 >> 26);
                            break;
                        case StepForm.Bytes:
                            move.Step = new Vector3Int((sbyte)r.ReadByte(), (sbyte)r.ReadByte(), (sbyte)r.ReadByte());
                            break;
                        case StepForm.Wide:
                            ok = Signed(ref r, out var x) & Signed(ref r, out var y) & Signed(ref r, out var z);
                            move.Step = new Vector3Int(x, y, z);
                            break;
                    }

                    if (ok) m.Moves.Add(move);
                }
            }

            if (ok && (sections & 8) != 0 && (ok = Count(ref r, EventBytes, out n)))
            {
                var last = 0;
                for (var i = 0; i < n && ok; i++)
                {
                    ok = Index(ref r, ref last) && r.Remaining >= EventBytes - 1;
                    if (!ok) break;
                    var e = new ZombieEvent { Index = last, Tick = m.Tick, ShooterClientId = -1 };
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
                var last = 0;
                for (var i = 0; i < n && ok; i++)
                {
                    ok = Index(ref r, ref last) && r.Remaining >= ConfirmBytes - 1;
                    if (!ok) break;
                    var c = new ZombieConfirm { Index = last };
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

        private static StepForm Form(Vector3Int step) =>
            step == Vector3Int.zero ? StepForm.None
            : Fits(step.x, 5) && Fits(step.z, 5) && Fits(step.y, 3) ? StepForm.Short
            : Fits(step.x, 7) && Fits(step.y, 7) && Fits(step.z, 7) ? StepForm.Bytes
            : StepForm.Wide;

        /// <summary>Whether it fits so many bits and a sign.</summary>
        private static bool Fits(int step, int bits) => step >= -(1 << bits) && step < 1 << bits;

        /// <summary>An index as its distance to the one before it, in either direction.</summary>
        private static void Index<TWriter>(ref TWriter w, int index, ref int last) where TWriter : struct, IStateByteWriter
        {
            Signed(ref w, index - last);
            last = index;
        }

        private static bool Index<TReader>(ref TReader r, ref int last) where TReader : struct, IStateByteReader
        {
            if (!Signed(ref r, out var gap))
            {
                return false;
            }

            last += gap;
            return last >= 0 && last <= ushort.MaxValue;
        }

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
