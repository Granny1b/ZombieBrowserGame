using System;
using System.Collections.Generic;

namespace Game.Net.Combat
{
    /// <summary>
    /// The owner's bookkeeping of its server-owned weapon values (holstered magazines and reserves, ADR 005 W1: not in the
    /// reconcile). Plain code, so the arrival orders FishNet produces can be tested without FishNet (review det-2/det-3);
    /// <c>FishNetPredictedMotor</c> drives it.
    /// <para>
    /// The server sends a <c>WeaponInventory</c> message (input tick, slot, magazine, reserve, holstered) after every step
    /// that changed one of these values (a reload loaded rounds, a weapon was holstered), and nothing else changes them, so
    /// the server's values after any tick are the spawn loadout with every message up to that tick applied in tick order
    /// (<see cref="TryGetServerAmmo"/>). The messages are kept (absolute values, keyed by input tick) instead of being
    /// applied once as a delta:
    /// </para>
    /// <list type="bullet">
    /// <item>On a reconcile of tick R the replays start from the server's values after R (<see cref="Restore"/>), not from
    /// the owner's own prediction of R, which may hold a reload the server finished a tick later (a lost input) or miss
    /// one it finished earlier.</item>
    /// <item>After the owner's step of tick X, in the first prediction and in every replay, the server's values after X
    /// replace the predicted ones when a message for X arrived (<see cref="AfterStep"/>). So whichever comes first, the
    /// message for X or a reconcile of a tick before X, a replay over X ends on the server's values.</item>
    /// </list>
    /// <para>
    /// The owner's predicted values per tick (a ring of <see cref="Capacity"/> ticks) are kept for the correction counter
    /// (<see cref="OnInventory"/> compares them with the message) and as the fallback of <see cref="Restore"/> for a
    /// reconcile older than the kept messages. A message still in flight when a reconcile at or after its tick is applied
    /// is missing from that restore; the next reconcile after it arrived restores it (the server reconciles every tick it
    /// runs an input).
    /// </para>
    /// </summary>
    public sealed class OwnerLoadoutHistory
    {
        /// <summary>Ticks of predicted values kept (more than FishNet keeps inputs for a replay at 250 ms).</summary>
        public const int Capacity = 64;

        /// <summary>Messages kept before the oldest is folded into the base (a reload or switch each; seconds of play).</summary>
        public const int MaxMessages = 64;

        /// <summary>One <c>WeaponInventory</c> message.</summary>
        public struct Message
        {
            public uint Tick;
            public byte Slot;
            public byte Magazine;
            public int Reserve;
            public bool Holstered;
        }

        private readonly uint[] _ticks = new uint[Capacity];
        private readonly LoadoutAmmo[] _predicted = new LoadoutAmmo[Capacity];
        private readonly List<Message> _messages = new List<Message>(MaxMessages + 1); // ascending input tick

        private WeaponLoadout _shape; // the spawn loadout: which slots hold a weapon and which ones share an ammo key
        private LoadoutAmmo _base; // the server's values before the first kept message
        private uint _baseTick; // ... valid for ticks at or after this one (0 until a message was folded into it)

        /// <summary>Messages kept (tests).</summary>
        public int MessageCount => _messages.Count;

        /// <summary>A new life: the spawn loadout both sides built (the starter kit, hashed in <c>[Defs]</c>).</summary>
        public void Reset(in WeaponLoadout spawn)
        {
            Array.Clear(_ticks, 0, _ticks.Length);
            Array.Clear(_predicted, 0, _predicted.Length);
            _messages.Clear();
            _shape = spawn;
            _base = spawn.GetAmmo();
            _baseTick = 0;
        }

        /// <summary>The owner's predicted values after <paramref name="tick"/> (tick 0 is never recorded).</summary>
        public void Record(uint tick, in LoadoutAmmo ammo)
        {
            if (tick == 0u)
            {
                return;
            }

            var i = (int)(tick % Capacity);
            _ticks[i] = tick;
            _predicted[i] = ammo;
        }

        public bool TryGetPredicted(uint tick, out LoadoutAmmo ammo)
        {
            var i = (int)(tick % Capacity);
            if (tick != 0u && _ticks[i] == tick)
            {
                ammo = _predicted[i];
                return true;
            }

            ammo = default;
            return false;
        }

        /// <summary>
        /// The server's values after <paramref name="tick"/>: the base with every kept message at or before it applied.
        /// False when the messages before it were already folded past it (a reconcile older than the kept messages).
        /// </summary>
        public bool TryGetServerAmmo(uint tick, out LoadoutAmmo ammo)
        {
            if (tick < _baseTick)
            {
                ammo = default;
                return false;
            }

            var loadout = _shape;
            loadout.SetAmmo(_base);
            foreach (var message in _messages)
            {
                if (message.Tick > tick)
                {
                    break;
                }

                Apply(ref loadout, message);
            }

            ammo = loadout.GetAmmo();
            return true;
        }

        /// <summary>
        /// A <c>WeaponInventory</c> message arrived: kept for every later restore and replay. True when the owner's
        /// prediction of that tick differed from it (or is no longer kept): an inventory correction.
        /// </summary>
        public bool OnInventory(uint tick, int slot, byte magazine, int reserve, bool holstered)
        {
            var message = new Message
            {
                Tick = tick, Slot = (byte)(slot & 3), Magazine = magazine, Reserve = Math.Max(0, reserve),
                Holstered = holstered,
            };

            // Reliable and ordered, so normally appended; an older one is inserted in tick order all the same.
            var at = _messages.Count;
            while (at > 0 && _messages[at - 1].Tick > tick)
            {
                at--;
            }

            _messages.Insert(at, message);
            while (_messages.Count > MaxMessages)
            {
                var oldest = _messages[0];
                var loadout = _shape;
                loadout.SetAmmo(_base);
                Apply(ref loadout, oldest);
                _base = loadout.GetAmmo();
                _baseTick = oldest.Tick;
                _messages.RemoveAt(0);
            }

            if (!TryGetPredicted(tick, out var predicted))
            {
                return true;
            }

            return predicted.Reserve(message.Slot) != message.Reserve ||
                   holstered && predicted.Magazine(message.Slot) != magazine;
        }

        /// <summary>
        /// After the owner's step of <paramref name="tick"/> (first prediction and every replay): when a message for that
        /// tick arrived, the server's values after it replace the predicted ones; then the values are recorded.
        /// </summary>
        public void AfterStep(uint tick, ref WeaponLoadout loadout)
        {
            if (HasMessage(tick) && TryGetServerAmmo(tick, out var server))
            {
                loadout.SetAmmo(server);
            }

            Record(tick, loadout.GetAmmo());
        }

        /// <summary>
        /// A reconcile of <paramref name="tick"/>: the values the replays start from. The server's after that tick; for a
        /// tick older than the kept messages the owner's own prediction of it; false (unchanged) when neither is known.
        /// </summary>
        public bool Restore(uint tick, ref WeaponLoadout loadout)
        {
            if (tick == 0u)
            {
                return false;
            }

            if (TryGetServerAmmo(tick, out var ammo) || TryGetPredicted(tick, out ammo))
            {
                loadout.SetAmmo(ammo);
                return true;
            }

            return false;
        }

        private bool HasMessage(uint tick)
        {
            for (var i = _messages.Count - 1; i >= 0; i--)
            {
                if (_messages[i].Tick == tick)
                {
                    return true;
                }

                if (_messages[i].Tick < tick)
                {
                    return false;
                }
            }

            return false;
        }

        /// <summary>What the server's step that sent <paramref name="message"/> did to its loadout (<see cref="WeaponLoadout.Apply"/>).</summary>
        private static void Apply(ref WeaponLoadout loadout, in Message message)
        {
            if (!loadout.Has(message.Slot))
            {
                return;
            }

            loadout.SetReserve(message.Slot, message.Reserve);
            if (message.Holstered)
            {
                var entry = loadout.Get(message.Slot);
                entry.Magazine = message.Magazine;
                loadout.Set(message.Slot, entry);
            }
        }
    }
}
