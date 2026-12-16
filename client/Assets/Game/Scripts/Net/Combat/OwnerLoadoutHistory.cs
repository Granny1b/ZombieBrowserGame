using System;
using System.Collections.Generic;

namespace Game.Net.Combat
{
    /// <summary>
    /// The owner's bookkeeping of its server-owned weapon values: which weapons it carries, holstered magazines and reserves
    /// (ADR 005 W1: not in the reconcile). Plain code, so the arrival orders FishNet produces can be tested without FishNet
    /// (review det-2/det-3); <c>FishNetPredictedMotor</c> drives it.
    /// <para>
    /// Two messages change these values. <c>WeaponInventory</c> (input tick, slot, magazine, reserve, holstered) follows every
    /// server step that loaded rounds or holstered a weapon. A <see cref="LoadoutChange"/> (ADR 007 I5: an item was picked up,
    /// dropped or moved) comes before the tick it applies to, so that the owner applies it in its first prediction. Nothing
    /// else changes them, so the server's loadout after any tick is the spawn loadout with every message up to that tick
    /// applied in order (<see cref="TryGetServerLoadout"/>). The messages are kept, keyed by input tick, instead of being
    /// applied once:
    /// </para>
    /// <list type="bullet">
    /// <item>On a reconcile of tick R the replays start from the server's values after R (<see cref="Restore"/>), not from
    /// the owner's own prediction of R, which may hold a reload the server finished a tick later (a lost input) or miss
    /// one it finished earlier.</item>
    /// <item>After the owner's step of tick X, in the first prediction and in every replay, the messages for X are applied
    /// (<see cref="AfterStep"/>). So whichever comes first, the message for X or a reconcile of a tick before X, a replay
    /// over X ends on the server's values.</item>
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

        // The order within one tick: what the step itself did, the change after it, the magazine that change put away.
        private const byte StepPhase = 0, ChangePhase = 1, AfterChangePhase = 2;

        /// <summary>One message: a <see cref="LoadoutChange"/>, or absolute values of one slot.</summary>
        private struct Message
        {
            public uint Tick;
            public byte Phase;
            public LoadoutChange Change;
            public byte Slot;
            public byte Magazine;
            public int Reserve;
            public bool Holstered;

            public bool IsAfter(uint tick, byte phase) => Tick != tick ? Tick > tick : Phase > phase;
        }

        private readonly uint[] _ticks = new uint[Capacity];
        private readonly LoadoutAmmo[] _predicted = new LoadoutAmmo[Capacity];
        private readonly LoadoutAmmo[] _stepped = new LoadoutAmmo[Capacity]; // before the LoadoutChange of that tick
        private readonly List<Message> _messages = new List<Message>(MaxMessages + 1); // ascending input tick, then phase

        private WeaponLoadout _base; // the server's loadout before the first kept message
        private uint _baseTick; // ... valid for ticks at or after this one (0 until a message was folded into it)

        /// <summary>Messages kept (tests).</summary>
        public int MessageCount => _messages.Count;

        /// <summary>A new life: the loadout the server spawned the player with.</summary>
        public void Reset(in WeaponLoadout spawn)
        {
            Array.Clear(_ticks, 0, _ticks.Length);
            Array.Clear(_predicted, 0, _predicted.Length);
            Array.Clear(_stepped, 0, _stepped.Length);
            _messages.Clear();
            _base = spawn;
            _baseTick = 0;
        }

        /// <summary>The owner's predicted values after <paramref name="tick"/> (tick 0 is never recorded).</summary>
        public void Record(uint tick, in LoadoutAmmo ammo) => Record(tick, ammo, ammo);

        private void Record(uint tick, in LoadoutAmmo stepped, in LoadoutAmmo ammo)
        {
            if (tick == 0u)
            {
                return;
            }

            var i = (int)(tick % Capacity);
            _ticks[i] = tick;
            _predicted[i] = ammo;
            _stepped[i] = stepped;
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

        /// <summary>The changing part of <see cref="TryGetServerLoadout"/>.</summary>
        public bool TryGetServerAmmo(uint tick, out LoadoutAmmo ammo)
        {
            var known = TryGetServerLoadout(tick, out var loadout);
            ammo = loadout.GetAmmo();
            return known;
        }

        /// <summary>
        /// The server's loadout after <paramref name="tick"/>: the base with every kept message at or before it applied.
        /// False when the messages before it were already folded past it (a reconcile older than the kept messages).
        /// </summary>
        public bool TryGetServerLoadout(uint tick, out WeaponLoadout loadout) =>
            TryFold(tick, AfterChangePhase, out loadout);

        private bool TryFold(uint tick, byte phase, out WeaponLoadout loadout)
        {
            if (tick < _baseTick)
            {
                loadout = default;
                return false;
            }

            loadout = _base;
            foreach (var message in _messages)
            {
                if (message.IsAfter(tick, phase))
                {
                    break;
                }

                Fold(ref loadout, message);
            }

            return true;
        }

        /// <summary>
        /// A <c>WeaponInventory</c> message arrived: kept for every later restore and replay. True when the owner's
        /// prediction of that tick differed from it (or is no longer kept): an inventory correction.
        /// </summary>
        /// <param name="afterChange">
        /// Sent because of a <see cref="LoadoutChange"/> of the same tick, so it comes after it: the magazine of a weapon that
        /// went from the hands to another slot.
        /// </param>
        public bool OnInventory(uint tick, int slot, byte magazine, int reserve, bool holstered, bool afterChange = false)
        {
            var message = new Message
            {
                Tick = tick, Phase = afterChange ? AfterChangePhase : StepPhase, Slot = (byte)(slot & 3), Magazine = magazine,
                Reserve = Math.Max(0, reserve), Holstered = holstered,
            };
            Insert(message);
            if (!TryGetPredicted(tick, out var predicted))
            {
                return true;
            }

            if (!afterChange)
            {
                predicted = _stepped[tick % Capacity]; // the server sent it before the change of the same tick
            }

            return predicted.Reserve(message.Slot) != message.Reserve ||
                   holstered && predicted.Magazine(message.Slot) != magazine;
        }

        /// <summary>
        /// A <see cref="LoadoutChange"/> arrived. True when the owner had already predicted its tick: it came too late, and
        /// the next reconcile corrects what was predicted without it.
        /// </summary>
        public bool OnChange(LoadoutChange change)
        {
            Insert(new Message { Tick = change.Tick, Phase = ChangePhase, Change = change });
            return TryGetPredicted(change.Tick, out _);
        }

        private void Insert(in Message message)
        {
            // Each kind is reliable and ordered, so normally appended; an older one is inserted in tick order all the same.
            var at = _messages.Count;
            while (at > 0 && _messages[at - 1].IsAfter(message.Tick, message.Phase))
            {
                at--;
            }

            _messages.Insert(at, message);
            while (_messages.Count > MaxMessages)
            {
                var oldest = _messages[0];
                Fold(ref _base, oldest);
                _baseTick = oldest.Tick;
                _messages.RemoveAt(0);
            }
        }

        /// <summary>
        /// After the owner's step of <paramref name="tick"/> (first prediction and every replay): the messages for that tick
        /// are applied, the server's values replacing the predicted ones; then the values are recorded.
        /// </summary>
        public void AfterStep(uint tick, ref WeaponState weapon, ref WeaponLoadout loadout)
        {
            var stepped = loadout.GetAmmo();
            for (var i = FirstOf(tick); i < _messages.Count && _messages[i].Tick == tick; i++)
            {
                var message = _messages[i];
                if (message.Change != null)
                {
                    message.Change.Apply(ref weapon, ref loadout);
                }
                else if (TryFold(tick, message.Phase, out var server))
                {
                    loadout.SetAmmo(server.GetAmmo());
                }
            }

            Record(tick, stepped, loadout.GetAmmo());
        }

        /// <summary>
        /// A reconcile of <paramref name="tick"/>: the loadout the replays start from. The server's after that tick; for a
        /// tick older than the kept messages the owner's own prediction of it; false (unchanged) when neither is known.
        /// </summary>
        public bool Restore(uint tick, ref WeaponLoadout loadout)
        {
            if (tick == 0u)
            {
                return false;
            }

            if (TryGetServerLoadout(tick, out var server))
            {
                loadout = server;
                return true;
            }

            if (TryGetPredicted(tick, out var ammo))
            {
                loadout.SetAmmo(ammo);
                return true;
            }

            return false;
        }

        private int FirstOf(uint tick)
        {
            var i = _messages.Count;
            while (i > 0 && _messages[i - 1].Tick >= tick)
            {
                i--;
            }

            return i;
        }

        /// <summary>What the server did to its loadout when it sent <paramref name="message"/> (<see cref="WeaponLoadout.Apply"/>).</summary>
        private static void Fold(ref WeaponLoadout loadout, in Message message)
        {
            if (message.Change != null)
            {
                message.Change.ApplyTo(ref loadout, -1, 0);
                return;
            }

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
