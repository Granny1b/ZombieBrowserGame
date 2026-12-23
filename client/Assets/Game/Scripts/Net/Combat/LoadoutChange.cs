using System;
using System.Collections.Generic;

namespace Game.Net.Combat
{
    /// <summary>Weapons by catalog index, baked: settings and ammo key, with an empty magazine and no reserve.</summary>
    public interface IWeaponLookup
    {
        /// <param name="parts">What is fitted on it (<see cref="FittedParts"/>); false when one of them does not go there.</param>
        bool TryGet(int weaponIndex, ulong parts, out WeaponSlotLoadout entry);
    }

    /// <summary>
    /// A change of the weapons or spare rounds a player carries (ADR 007 I5: picked up, dropped, moved), applied to the weapon
    /// step's data. The server announces it a moment ahead for an input tick the owner has not predicted yet, and both sides
    /// apply it right after their step of exactly that tick, so the owner never mispredicts because of an item. A message that
    /// is late all the same is replayed by <see cref="OwnerLoadoutHistory"/>.
    /// </summary>
    public sealed class LoadoutChange
    {
        /// <summary><see cref="SlotChange.From"/>: not a weapon the player already has in a slot.</summary>
        public const sbyte NotFromSlot = -1;

        public struct SlotChange
        {
            public byte Slot;

            /// <summary>The new weapon with its magazine; no weapon = the slot becomes empty. The reserve is not read.</summary>
            public WeaponSlotLoadout Entry;

            /// <summary>
            /// The weapon comes from this slot, with whatever its magazine holds at that moment. With an <see cref="Entry"/> it
            /// is the same weapon with other parts (ADR 034): rounds its magazine has no room for any more are gone from the
            /// weapon, and the server puts them in the backpack at that tick.
            /// </summary>
            public sbyte From;
        }

        public struct ReserveChange
        {
            public int AmmoKey;

            /// <summary>
            /// Added to the spare rounds. For ammo that no slot used before, the whole amount: without a weapon for it the
            /// loadout does not know the number.
            /// </summary>
            public int Delta;
        }

        /// <summary>The owner's input tick after whose step it applies.</summary>
        public uint Tick;

        public readonly List<SlotChange> Slots = new List<SlotChange>(4);
        public readonly List<ReserveChange> Reserves = new List<ReserveChange>(4);

        public bool IsEmpty => Slots.Count == 0 && Reserves.Count == 0;

        /// <summary>
        /// Applies it after a step. A weapon that comes into the hands is taken out first (the equip time), one that leaves
        /// them is simply gone; a running reload, burst or swing ends in both cases without moving rounds. The time between
        /// two shots stays (<see cref="WeaponSimulation.BusyTicks"/>).
        /// </summary>
        public void Apply(ref WeaponState weapon, ref WeaponLoadout loadout)
        {
            var busy = WeaponSimulation.BusyTicks(weapon, loadout);
            ApplyTo(ref loadout, weapon.Slot, weapon.Magazine);
            foreach (var change in Slots)
            {
                if (change.Slot == weapon.Slot)
                {
                    WeaponSimulation.TakeOut(ref weapon, weapon.Slot, loadout, busy);
                    return;
                }
            }
        }

        /// <summary>The loadout part; <paramref name="activeSlot"/> -1 when the live magazine is not known.</summary>
        internal void ApplyTo(ref WeaponLoadout loadout, int activeSlot, byte liveMagazine)
        {
            var before = loadout;
            foreach (var change in Slots)
            {
                var entry = change.Entry;
                if (change.From != NotFromSlot)
                {
                    entry = before.Get(change.From);
                    if (change.From == activeSlot)
                    {
                        entry.Magazine = liveMagazine;
                    }

                    if (change.Entry.HasWeapon)
                    {
                        var magazine = Math.Min(entry.Magazine, change.Entry.Settings.MagazineSize);
                        entry = change.Entry;
                        entry.Magazine = (byte)magazine;
                    }
                }

                loadout.Set(change.Slot, entry);
            }

            for (var slot = 0; slot < 4; slot++)
            {
                var entry = loadout.Get(slot);
                if (!entry.HasWeapon)
                {
                    continue;
                }

                entry.Reserve = entry.AmmoKey < 0 ? 0 : Math.Max(0, before.ReserveOf(entry.AmmoKey) + DeltaOf(entry.AmmoKey));
                loadout.Set(slot, entry);
            }
        }

        private int DeltaOf(int ammoKey)
        {
            var delta = 0;
            foreach (var change in Reserves)
            {
                if (change.AmmoKey == ammoKey)
                {
                    delta += change.Delta;
                }
            }

            return delta;
        }

        public override string ToString() => $"loadout change at {Tick}: {Slots.Count} slot(s), {Reserves.Count} reserve(s)";
    }

    /// <summary>
    /// Bytes of a <see cref="LoadoutChange"/> and of the loadout a player spawns with. Tick (4 B), a count byte (slots in the
    /// low 3 bits, reserves above), per slot 1 B (slot 2 b, kind 2 b, from 2 b, "parts follow" 1 b) plus weapon index and
    /// magazine for a new weapon, weapon index and parts for other parts on one, per reserve the ammo key and a zigzag varint: 8-9 B for the usual change.
    /// </summary>
    public static class LoadoutChangeCodec
    {
        private const int KindEmpty = 0, KindWeapon = 1, KindFrom = 2, KindRefit = 3;
        private const int PartsFollow = 64;

        public static byte[] Write(LoadoutChange change)
        {
            var bytes = new List<byte>(16);
            for (var i = 0; i < 4; i++)
            {
                bytes.Add((byte)(change.Tick >> (8 * i)));
            }

            WriteBody(bytes, change);
            return bytes.ToArray();
        }

        /// <summary>The spawn loadout: the slot that is ready in the hands, and the change from nothing to it.</summary>
        public static byte[] WriteSpawn(int startSlot, LoadoutChange change)
        {
            var bytes = new List<byte>(20) { (byte)(startSlot & 3) };
            WriteBody(bytes, change);
            return bytes.ToArray();
        }

        /// <summary>False for data this codec never writes, or a weapon the catalog does not have.</summary>
        public static bool TryRead(byte[] bytes, IWeaponLookup weapons, out LoadoutChange change)
        {
            change = null;
            if (bytes == null || bytes.Length < 4)
            {
                return false;
            }

            var at = 4;
            var read = new LoadoutChange { Tick = bytes[0] | (uint)bytes[1] << 8 | (uint)bytes[2] << 16 | (uint)bytes[3] << 24 };
            if (!ReadBody(bytes, ref at, weapons, read))
            {
                return false;
            }

            change = read;
            return true;
        }

        /// <summary>The state and loadout a player spawns with, the start slot ready to fire.</summary>
        public static bool TryReadSpawn(byte[] bytes, IWeaponLookup weapons, out WeaponState weapon, out WeaponLoadout loadout)
        {
            weapon = default;
            loadout = default;
            var at = 1;
            var change = new LoadoutChange();
            if (bytes == null || bytes.Length < 2 || bytes[0] > 3 || !ReadBody(bytes, ref at, weapons, change))
            {
                return false;
            }

            change.ApplyTo(ref loadout, -1, 0);
            weapon = SpawnState(bytes[0], loadout);
            return true;
        }

        public static WeaponState SpawnState(int slot, in WeaponLoadout loadout)
        {
            var entry = loadout.Get(slot);
            return entry.HasWeapon
                ? WeaponState.Spawn((WeaponSlot)slot, entry.Settings, entry.Magazine)
                : WeaponState.Empty(slot);
        }

        private static void WriteBody(List<byte> bytes, LoadoutChange change)
        {
            if (change.Slots.Count > 4 || change.Reserves.Count > 31)
            {
                throw new ArgumentException("Too many changes at once.", nameof(change));
            }

            bytes.Add((byte)(change.Slots.Count | change.Reserves.Count << 3));
            foreach (var slot in change.Slots)
            {
                var kind = slot.From != LoadoutChange.NotFromSlot
                    ? slot.Entry.HasWeapon ? KindRefit : KindFrom
                    : slot.Entry.HasWeapon ? KindWeapon : KindEmpty;
                var hasParts = kind == KindRefit || kind == KindWeapon && slot.Entry.Parts != 0;
                bytes.Add((byte)((slot.Slot & 3) | kind << 2 | (kind >= KindFrom ? slot.From & 3 : 0) << 4 | (hasParts ? PartsFollow : 0)));
                if (kind == KindWeapon || kind == KindRefit)
                {
                    bytes.Add((byte)slot.Entry.WeaponIndex);
                }

                if (kind == KindWeapon)
                {
                    bytes.Add(slot.Entry.Magazine);
                }

                if (hasParts)
                {
                    FittedParts.Write(bytes, slot.Entry.Parts);
                }
            }

            foreach (var reserve in change.Reserves)
            {
                bytes.Add((byte)reserve.AmmoKey);
                for (var value = (uint)(reserve.Delta << 1 ^ reserve.Delta >> 31);; value >>= 7)
                {
                    bytes.Add((byte)(value > 127 ? value & 127 | 128 : value));
                    if (value <= 127)
                    {
                        break;
                    }
                }
            }
        }

        private static bool ReadBody(byte[] bytes, ref int at, IWeaponLookup weapons, LoadoutChange change)
        {
            if (at >= bytes.Length)
            {
                return false;
            }

            var counts = bytes[at++];
            if ((counts & 7) > 4)
            {
                return false;
            }

            for (var i = 0; i < (counts & 7); i++)
            {
                if (at >= bytes.Length)
                {
                    return false;
                }

                var head = bytes[at++];
                var slot = new LoadoutChange.SlotChange { Slot = (byte)(head & 3), From = LoadoutChange.NotFromSlot };
                var kind = head >> 2 & 3;
                var hasParts = (head & PartsFollow) != 0;
                if (head >= 128 || hasParts != (kind == KindRefit) && kind != KindWeapon)
                {
                    return false;
                }

                switch (kind)
                {
                    case KindEmpty:
                        break;
                    case KindFrom:
                        slot.From = (sbyte)(head >> 4 & 3);
                        break;
                    case KindWeapon:
                    case KindRefit:
                        slot.From = kind == KindRefit ? (sbyte)(head >> 4 & 3) : LoadoutChange.NotFromSlot;
                        if (at + (kind == KindWeapon ? 2 : 1) > bytes.Length)
                        {
                            return false;
                        }

                        var weapon = bytes[at++];
                        var magazine = kind == KindWeapon ? bytes[at++] : (byte)0;
                        var parts = 0UL;
                        if (hasParts && !FittedParts.TryRead(bytes, ref at, out parts) || weapons == null ||
                            !weapons.TryGet(weapon, parts, out slot.Entry))
                        {
                            return false;
                        }

                        slot.Entry.Magazine = magazine;
                        break;
                }

                change.Slots.Add(slot);
            }

            for (var i = 0; i < counts >> 3; i++)
            {
                if (at >= bytes.Length)
                {
                    return false;
                }

                var key = bytes[at++];
                uint value = 0;
                for (var shift = 0;; shift += 7)
                {
                    if (at >= bytes.Length || shift > 28)
                    {
                        return false;
                    }

                    value |= (uint)(bytes[at] & 127) << shift;
                    if (bytes[at++] < 128)
                    {
                        break;
                    }
                }

                change.Reserves.Add(new LoadoutChange.ReserveChange { AmmoKey = key, Delta = (int)(value >> 1) ^ -(int)(value & 1) });
            }

            return at == bytes.Length;
        }
    }
}
