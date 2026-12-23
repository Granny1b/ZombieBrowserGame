using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Inventory
{
    /// <summary>
    /// The byte layout of the inventory messages (ADR 007 I9), library-free. Whole numbers are LEB128 varints. Reading never
    /// goes past the end and returns false for anything the writer does not write.
    /// </summary>
    public static class InventoryCodec
    {
        /// <summary>The interest grid of everything that is not a player, metres.</summary>
        public const int CellSize = NetInterest.CrowdGridCellSize;

        /// <summary>Raise it when the layout changes: another version is not let in.</summary>
        public const uint Version = 5u;

        private const int MaxList = 4096;
        private const int OffsetBits = 14;
        private const int OffsetMask = (1 << OffsetBits) - 1;

        // Two cells either way of the middle one, in centimetres: an edge item of a neighbouring cell always fits.
        private const int OffsetZero = 1 << (OffsetBits - 1);

        private const byte HasReset = 1, HasOwn = 2, HasWorld = 4, HasOpen = 8, HasReplies = 16, HasOpenReset = 32, HasStash = 64, HasTrade = 128;

        public static int Cell(float metres) => Mathf.FloorToInt(metres / CellSize);

        /// <summary>A position as a client receives it (1 cm), so both sides measure the reach from the same point.</summary>
        public static Vector3 Quantize(Vector3 p) =>
            new Vector3(Mathf.Round(p.x * 100f) / 100f, Mathf.Round(p.y * 100f) / 100f, Mathf.Round(p.z * 100f) / 100f);

        // ------------------------------------------------------------------ client -> server

        public static void WriteRequest<TWriter>(ref TWriter w, in InventoryRequest request) where TWriter : struct, IStateByteWriter
        {
            w.WriteByte(request.Id);
            w.WriteByte((byte)request.Kind);
            WriteUInt(ref w, request.Handle);
            WriteUInt(ref w, (uint)Mathf.Max(0, request.Amount));
            if (request.Kind == InventoryRequestKind.Move)
            {
                w.WriteByte((byte)request.Place);
                w.WriteByte(request.Slot);
            }
            else if (request.Kind == InventoryRequestKind.Fit)
            {
                WriteUInt(ref w, request.Weapon);
            }
            else if (request.Kind == InventoryRequestKind.Unfit)
            {
                w.WriteByte(request.Slot);
            }
        }

        public static bool ReadRequest<TReader>(ref TReader r, out InventoryRequest request) where TReader : struct, IStateByteReader
        {
            request = default;
            if (!ReadByte(ref r, out request.Id) || !ReadByte(ref r, out var kind) || kind > (byte)InventoryRequestKind.Unfit ||
                !ReadUInt(ref r, out request.Handle) || !ReadUInt(ref r, out var amount) || amount > int.MaxValue)
            {
                return false;
            }

            request.Kind = (InventoryRequestKind)kind;
            request.Amount = (int)amount;
            if (request.Kind == InventoryRequestKind.Fit)
            {
                return ReadUInt(ref r, out request.Weapon);
            }

            if (request.Kind == InventoryRequestKind.Unfit)
            {
                return ReadByte(ref r, out request.Slot) && request.Slot < WeaponParts.Places;
            }

            if (request.Kind != InventoryRequestKind.Move)
            {
                return true;
            }

            if (!ReadByte(ref r, out var place) || place > (byte)InventoryPlace.Open || !ReadByte(ref r, out request.Slot))
            {
                return false;
            }

            request.Place = (InventoryPlace)place;
            return true;
        }

        // ------------------------------------------------------------------ server -> client

        public static void Write<TWriter>(ref TWriter w, InventoryMessage m) where TWriter : struct, IStateByteWriter
        {
            w.WriteByte((byte)((m.Reset ? HasReset : 0) | (m.Own.Count > 0 ? HasOwn : 0) | (m.HasWorld ? HasWorld : 0) |
                               (m.HasOpen ? HasOpen : 0) | (m.Replies.Count > 0 ? HasReplies : 0) | (m.OpenReset ? HasOpenReset : 0) |
                               (m.HasOpen && m.OpenIsStash ? HasStash : 0) | (m.HasTrade ? HasTrade : 0)));
            if (m.Own.Count > 0)
            {
                WriteSlots(ref w, m.Own);
            }

            if (m.HasWorld)
            {
                WriteInt(ref w, m.CellX);
                WriteInt(ref w, m.CellZ);
                WriteUInt(ref w, (uint)m.Enters.Count);
                foreach (var enter in m.Enters)
                {
                    WriteGround(ref w, enter, m.CellX, m.CellZ);
                }

                WriteUInt(ref w, (uint)m.Leaves.Count);
                foreach (var handle in m.Leaves)
                {
                    WriteUInt(ref w, handle);
                }
            }

            if (m.HasOpen)
            {
                WriteUInt(ref w, m.OpenHandle);
                w.WriteByte(m.OpenSlots);
                if (m.OpenIsStash)
                {
                    w.WriteByte(m.OpenUsable);
                }

                WriteSlots(ref w, m.Open);
            }

            if (m.Replies.Count > 0)
            {
                WriteUInt(ref w, (uint)m.Replies.Count);
                foreach (var reply in m.Replies)
                {
                    w.WriteByte(reply.Id);
                    w.WriteByte((byte)reply.Result);
                    WriteUInt(ref w, (uint)Mathf.Max(0, reply.Amount));
                }
            }

            if (m.HasTrade)
            {
                WriteTrade(ref w, m.Trade);
            }
        }

        // Flags (confirmed mine 1, theirs 2, carrying 4, ended theirs 8), the three client ids + 1, the number, the end, then
        // the own handles and the other side's items.
        private static void WriteTrade<TWriter>(ref TWriter w, TradeView t) where TWriter : struct, IStateByteWriter
        {
            w.WriteByte((byte)((t.MineConfirmed ? 1 : 0) | (t.TheirsConfirmed ? 2 : 0) | (t.Carrying ? 4 : 0) | (t.EndedTheirs ? 8 : 0)));
            WriteUInt(ref w, (uint)(t.AskedBy + 1));
            WriteUInt(ref w, (uint)(t.Asking + 1));
            WriteUInt(ref w, (uint)(t.Partner + 1));
            WriteUInt(ref w, t.Number);
            w.WriteByte((byte)t.Ended);
            WriteUInt(ref w, (uint)t.Mine.Count);
            foreach (var handle in t.Mine)
            {
                WriteUInt(ref w, handle);
            }

            WriteUInt(ref w, (uint)t.Theirs.Count);
            foreach (var item in t.Theirs)
            {
                WriteUInt(ref w, (uint)item.Item);
                WriteUInt(ref w, (uint)Mathf.Max(0, item.Quantity));
                WriteUInt(ref w, (uint)Mathf.Max(0, item.Durability));
                WriteUInt(ref w, (uint)Mathf.Max(0, item.LoadedRounds));
                if (item.LoadedRounds > 0)
                {
                    WriteUInt(ref w, (uint)Mathf.Max(0, item.LoadedAmmo));
                }

                WriteParts(ref w, item.Parts);
            }
        }

        private static bool ReadTrade<TReader>(ref TReader r, TradeView t) where TReader : struct, IStateByteReader
        {
            if (!ReadByte(ref r, out var bits) || bits > 15 || !ReadUInt(ref r, out var askedBy) || !ReadUInt(ref r, out var asking) ||
                !ReadUInt(ref r, out var partner) || !ReadUInt(ref r, out t.Number) || !ReadByte(ref r, out var ended) ||
                ended > (byte)TradeEnd.NoAnswer || askedBy > int.MaxValue || asking > int.MaxValue || partner > int.MaxValue ||
                !ReadCount(ref r, out var mine) || mine > TradeRules.MaxOffers)
            {
                return false;
            }

            (t.MineConfirmed, t.TheirsConfirmed, t.Carrying, t.EndedTheirs) = ((bits & 1) != 0, (bits & 2) != 0, (bits & 4) != 0, (bits & 8) != 0);
            (t.AskedBy, t.Asking, t.Partner, t.Ended) = ((int)askedBy - 1, (int)asking - 1, (int)partner - 1, (TradeEnd)ended);
            for (var i = 0; i < mine; i++)
            {
                if (!ReadUInt(ref r, out var handle))
                {
                    return false;
                }

                t.Mine.Add(handle);
            }

            if (!ReadCount(ref r, out var theirs) || theirs > TradeRules.MaxOffers)
            {
                return false;
            }

            for (var i = 0; i < theirs; i++)
            {
                var item = new TradeItem { LoadedAmmo = -1 };
                if (!ReadUInt(ref r, out var kind) || !ReadUInt(ref r, out var quantity) || !ReadUInt(ref r, out var durability) ||
                    !ReadUInt(ref r, out var rounds) || kind > int.MaxValue || quantity > int.MaxValue || durability > int.MaxValue ||
                    rounds > int.MaxValue)
                {
                    return false;
                }

                (item.Item, item.Quantity, item.Durability, item.LoadedRounds) = ((int)kind, (int)quantity, (int)durability, (int)rounds);
                if (rounds > 0)
                {
                    if (!ReadUInt(ref r, out var ammo) || ammo > int.MaxValue)
                    {
                        return false;
                    }

                    item.LoadedAmmo = (int)ammo;
                }

                if (!ReadParts(ref r, out item.Parts))
                {
                    return false;
                }

                t.Theirs.Add(item);
            }

            return true;
        }

        public static bool Read<TReader>(ref TReader r, InventoryMessage m) where TReader : struct, IStateByteReader
        {
            m.Clear();
            if (!ReadByte(ref r, out var flags) || (flags & HasStash) != 0 && (flags & HasOpen) == 0)
            {
                return false;
            }

            m.Reset = (flags & HasReset) != 0;
            if ((flags & HasOwn) != 0 && !ReadSlots(ref r, m.Own))
            {
                return false;
            }

            if ((flags & HasWorld) != 0)
            {
                m.HasWorld = true;
                if (!ReadInt(ref r, out m.CellX) || !ReadInt(ref r, out m.CellZ) || !ReadCount(ref r, out var enters))
                {
                    return false;
                }

                for (var i = 0; i < enters; i++)
                {
                    if (!ReadGround(ref r, m.CellX, m.CellZ, out var enter))
                    {
                        return false;
                    }

                    m.Enters.Add(enter);
                }

                if (!ReadCount(ref r, out var leaves))
                {
                    return false;
                }

                for (var i = 0; i < leaves; i++)
                {
                    if (!ReadUInt(ref r, out var handle))
                    {
                        return false;
                    }

                    m.Leaves.Add(handle);
                }
            }

            if ((flags & HasOpen) != 0)
            {
                m.HasOpen = true;
                m.OpenReset = (flags & HasOpenReset) != 0;
                m.OpenIsStash = (flags & HasStash) != 0;
                if (!ReadUInt(ref r, out m.OpenHandle) || !ReadByte(ref r, out m.OpenSlots) ||
                    m.OpenIsStash && (!ReadByte(ref r, out m.OpenUsable) || m.OpenUsable > m.OpenSlots) || !ReadSlots(ref r, m.Open))
                {
                    return false;
                }
            }

            if ((flags & HasReplies) != 0)
            {
                if (!ReadCount(ref r, out var replies))
                {
                    return false;
                }

                for (var i = 0; i < replies; i++)
                {
                    if (!ReadByte(ref r, out var id) || !ReadByte(ref r, out var result) || !ReadUInt(ref r, out var amount))
                    {
                        return false;
                    }

                    m.Replies.Add(new InventoryMessage.Reply { Id = id, Result = (InventoryReply)result, Amount = (int)amount });
                }
            }

            if ((flags & HasTrade) != 0)
            {
                m.HasTrade = true;
                if (!ReadTrade(ref r, m.Trade))
                {
                    return false;
                }
            }

            return true;
        }

        // Place 2 b, has an item 1 b, more than one 1 b, worn 1 b, loaded 1 b, locked 1 b (instead of an item), parts on it 1 b;
        // the slot; then only
        // what the bits say.
        private static void WriteSlots<TWriter>(ref TWriter w, List<InventoryMessage.OwnSlot> slots) where TWriter : struct, IStateByteWriter
        {
            WriteUInt(ref w, (uint)slots.Count);
            foreach (var slot in slots)
            {
                var item = slot.Item;
                var full = !item.IsEmpty;
                w.WriteByte((byte)((int)slot.Place | (full ? 4 : 0) | (full && item.Quantity != 1 ? 8 : 0) |
                                   (full && item.Durability > 0 ? 16 : 0) | (full && item.LoadedRounds > 0 ? 32 : 0) |
                                   (!full && slot.Lock != StashLock.None ? 64 : 0) | (full && !item.Parts.IsEmpty ? 128 : 0)));
                w.WriteByte(slot.Slot);
                if (!full)
                {
                    if (slot.Lock != StashLock.None)
                    {
                        w.WriteByte((byte)slot.Lock);
                    }

                    continue;
                }

                WriteUInt(ref w, item.Handle);
                WriteUInt(ref w, (uint)item.Item);
                if (item.Quantity != 1)
                {
                    WriteUInt(ref w, (uint)item.Quantity);
                }

                if (item.Durability > 0)
                {
                    WriteUInt(ref w, (uint)item.Durability);
                }

                if (item.LoadedRounds > 0)
                {
                    WriteUInt(ref w, (uint)item.LoadedRounds);
                }

                if (!item.Parts.IsEmpty)
                {
                    WriteParts(ref w, item.Parts);
                }
            }
        }

        // A bit per place that has a part, then their numbers, like FittedParts.
        private static void WriteParts<TWriter>(ref TWriter w, WeaponParts parts) where TWriter : struct, IStateByteWriter
        {
            w.WriteByte(FittedParts.Mask(parts.Packed));
            for (var place = 0; place < WeaponParts.Places; place++)
            {
                if (parts[place] != 0)
                {
                    w.WriteByte((byte)parts[place]);
                }
            }
        }

        private static bool ReadParts<TReader>(ref TReader r, out WeaponParts parts) where TReader : struct, IStateByteReader
        {
            parts = default;
            if (!ReadByte(ref r, out var mask) || mask >= 1 << WeaponParts.Places)
            {
                return false;
            }

            for (var place = 0; place < WeaponParts.Places; place++)
            {
                if ((mask >> place & 1) != 0)
                {
                    if (!ReadByte(ref r, out var number) || number == 0)
                    {
                        return false;
                    }

                    parts = parts.With(place, number);
                }
            }

            return true;
        }

        private static bool ReadSlots<TReader>(ref TReader r, List<InventoryMessage.OwnSlot> slots) where TReader : struct, IStateByteReader
        {
            if (!ReadCount(ref r, out var count))
            {
                return false;
            }

            for (var i = 0; i < count; i++)
            {
                if (!ReadByte(ref r, out var bits) || (bits & 64) != 0 && (bits & 188) != 0 || (bits & 4) == 0 && (bits & 128) != 0 || (bits & 3) > (int)InventoryPlace.Open || !ReadByte(ref r, out var index))
                {
                    return false;
                }

                var slot = new InventoryMessage.OwnSlot { Place = (InventoryPlace)(bits & 3), Slot = index };
                if ((bits & 64) != 0)
                {
                    if (!ReadByte(ref r, out var locked) || locked < (byte)StashLock.NeedsUpdate || locked > (byte)StashLock.Broken)
                    {
                        return false;
                    }

                    slot.Lock = (StashLock)locked;
                }
                else if ((bits & 4) != 0)
                {
                    uint quantity = 1, durability = 0, loaded = 0;
                    var parts = default(WeaponParts);
                    if (!ReadUInt(ref r, out var handle) || handle == 0u || !ReadUInt(ref r, out var item) ||
                        (bits & 8) != 0 && !ReadUInt(ref r, out quantity) || (bits & 16) != 0 && !ReadUInt(ref r, out durability) ||
                        (bits & 32) != 0 && !ReadUInt(ref r, out loaded) ||
                        (bits & 128) != 0 && (!ReadParts(ref r, out parts) || parts.IsEmpty))
                    {
                        return false;
                    }

                    slot.Item = new ItemView
                    {
                        Handle = handle, Item = (int)item, Quantity = (int)quantity, Durability = (int)durability,
                        LoadedRounds = (int)loaded, Parts = parts,
                    };
                }

                slots.Add(slot);
            }

            return true;
        }

        // x and z as centimetres from the middle of the middle cell (14 b each), kind 2 b, not exactly one 1 b; height; handle.
        private static void WriteGround<TWriter>(ref TWriter w, in GroundView g, int cellX, int cellZ) where TWriter : struct, IStateByteWriter
        {
            var isItem = g.Kind == GroundKind.Item;
            var many = g.Quantity != 1; // of a crate only whether there is anything in it: 0 or 1
            var packed = Offset(g.Position.x, cellX) | Offset(g.Position.z, cellZ) << OffsetBits |
                         (uint)g.Kind << (2 * OffsetBits) | (many ? 1u << (2 * OffsetBits + 2) : 0u);
            for (var i = 0; i < 4; i++)
            {
                w.WriteByte((byte)(packed >> (8 * i)));
            }

            WriteInt(ref w, Mathf.RoundToInt(g.Position.y * 100f));
            WriteUInt(ref w, g.Handle);
            if (isItem)
            {
                WriteUInt(ref w, (uint)g.Item);
            }

            if (many)
            {
                WriteUInt(ref w, (uint)g.Quantity);
            }
        }

        private static bool ReadGround<TReader>(ref TReader r, int cellX, int cellZ, out GroundView g) where TReader : struct, IStateByteReader
        {
            g = default;
            uint packed = 0;
            for (var i = 0; i < 4; i++)
            {
                if (!ReadByte(ref r, out var b))
                {
                    return false;
                }

                packed |= (uint)b << (8 * i);
            }

            var kind = packed >> (2 * OffsetBits) & 3u;
            if (!ReadInt(ref r, out var y) || !ReadUInt(ref r, out g.Handle) || g.Handle == 0u)
            {
                return false;
            }

            g.Kind = (GroundKind)kind;
            g.Item = -1;
            g.Quantity = 1;
            g.Position = new Vector3(Metres(packed & OffsetMask, cellX), y / 100f, Metres(packed >> OffsetBits & OffsetMask, cellZ));
            if (g.Kind == GroundKind.Item)
            {
                if (!ReadUInt(ref r, out var item))
                {
                    return false;
                }

                g.Item = (int)item;
            }

            if ((packed >> (2 * OffsetBits + 2) & 1u) != 0u)
            {
                if (!ReadUInt(ref r, out var quantity))
                {
                    return false;
                }

                g.Quantity = (int)quantity;
            }

            return true;
        }

        private static uint Offset(float metres, int cell) =>
            (uint)Mathf.Clamp(Mathf.RoundToInt(metres * 100f) - MiddleCm(cell) + OffsetZero, 0, OffsetMask);

        private static float Metres(uint offset, int cell) => ((int)offset - OffsetZero + MiddleCm(cell)) / 100f;

        private static int MiddleCm(int cell) => (cell * CellSize + CellSize / 2) * 100;

        // ------------------------------------------------------------------ numbers

        private static void WriteInt<TWriter>(ref TWriter w, int value) where TWriter : struct, IStateByteWriter =>
            WriteUInt(ref w, (uint)(value << 1 ^ value >> 31));

        private static void WriteUInt<TWriter>(ref TWriter w, uint value) where TWriter : struct, IStateByteWriter
        {
            while (value > 127u)
            {
                w.WriteByte((byte)(value & 127u | 128u));
                value >>= 7;
            }

            w.WriteByte((byte)value);
        }

        private static bool ReadByte<TReader>(ref TReader r, out byte value) where TReader : struct, IStateByteReader
        {
            if (r.Remaining < 1)
            {
                value = 0;
                return false;
            }

            value = r.ReadByte();
            return true;
        }

        private static bool ReadInt<TReader>(ref TReader r, out int value) where TReader : struct, IStateByteReader
        {
            var ok = ReadUInt(ref r, out var raw);
            value = (int)(raw >> 1) ^ -(int)(raw & 1u);
            return ok;
        }

        private static bool ReadUInt<TReader>(ref TReader r, out uint value) where TReader : struct, IStateByteReader
        {
            value = 0;
            for (var shift = 0; shift < 35; shift += 7)
            {
                if (!ReadByte(ref r, out var b))
                {
                    return false;
                }

                value |= (uint)(b & 127) << shift;
                if (b < 128)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ReadCount<TReader>(ref TReader r, out int count) where TReader : struct, IStateByteReader
        {
            var ok = ReadUInt(ref r, out var value) && value <= MaxList && value <= (uint)r.Remaining;
            count = ok ? (int)value : 0;
            return ok;
        }
    }
}
