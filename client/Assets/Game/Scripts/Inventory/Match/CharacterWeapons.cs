using System;
using System.Collections.Generic;
using Game.Inventory.Server;
using Game.Net.Combat;

namespace Game.Inventory.Match
{
    /// <summary>
    /// Keeps one character's items and its weapon step in agreement (ADR 007 I5). The step is predicted by the owner, so a
    /// change of items never reaches it at once: it is announced for an input tick a moment ahead, and both sides apply it
    /// after that tick (<see cref="LoadoutChange"/>). Something gained is already in the inventory then. Something taken
    /// away stays there until that tick, because the weapon can still fire in between.
    /// </summary>
    internal sealed class CharacterWeapons : IPlayerItems
    {
        private const int WeaponSlots = 4;

        /// <summary>The weapons and spare rounds as the items have them, or will have them.</summary>
        public sealed class Holding
        {
            public readonly Guid[] Ids = new Guid[WeaponSlots];
            public readonly int[] Items = new int[WeaponSlots];
            public readonly int[] Rounds = new int[WeaponSlots];
            public readonly ulong[] Parts = new ulong[WeaponSlots];

            /// <summary>Spare rounds per ammo key, also of ammo no weapon here uses.</summary>
            public readonly int[] Spare;

            public Holding(int ammoCount) => Spare = new int[ammoCount];

            public void CopyFrom(Holding other)
            {
                Array.Copy(other.Ids, Ids, WeaponSlots);
                Array.Copy(other.Items, Items, WeaponSlots);
                Array.Copy(other.Rounds, Rounds, WeaponSlots);
                Array.Copy(other.Parts, Parts, WeaponSlots);
                Array.Copy(other.Spare, Spare, Spare.Length);
            }
        }

        private struct Announced
        {
            public LoadoutChange Change;

            /// <summary>The item in each weapon slot once it applied.</summary>
            public Guid[] Ids;

            /// <summary>Taking something away: the request itself runs at that tick.</summary>
            public Action Deferred;

            /// <summary>
            /// A trade (ADR 021 T4): asked at that tick whether the player is held from now on, until <see cref="Release"/>.
            /// False = the attempt is over, or it was carried out in this very call.
            /// </summary>
            public Func<bool> Hold;
        }

        private readonly InventoryWorld _world;
        private readonly ItemContent _content;
        private readonly IInventoryPlayer _player;
        private readonly CharacterInventory _character;
        private readonly List<Announced> _announced = new List<Announced>();

        // What the weapon step has now (by item), what it will have after every announced change, and a scratch copy.
        private readonly Guid[] _inStep = new Guid[WeaponSlots];
        private readonly Holding _planned;
        private readonly Holding _scratch;
        private uint _lastTick;
        private bool _closed;
        private bool _held;

        public CharacterWeapons(InventoryWorld world, ItemContent content, IInventoryPlayer player, CharacterInventory character)
        {
            _world = world;
            _content = content;
            _player = player;
            _character = character;
            _planned = new Holding(content.AmmoCount);
            _scratch = new Holding(content.AmmoCount);
        }

        /// <summary>A request waits for its tick: the next ones have to wait behind it.</summary>
        public bool HasDeferred { get; private set; }

        /// <summary>Changes announced and not applied yet.</summary>
        public int Waiting => _announced.Count;

        /// <summary>
        /// Gave up the rounds of a trade at its tick and waits for the other player's (ADR 021 T4). Meanwhile the step and the
        /// items differ on purpose: nothing is put right, announced or compared, and no request of the player runs.
        /// </summary>
        public bool IsHeld => _held;

        /// <summary>Anything but 0 is a bug: the weapon step and the items disagreed and the step was put right.</summary>
        public int Mismatches { get; private set; }

        public int Announcements { get; private set; }

        /// <summary>Every commit this class makes itself (reloads, rounds fired) goes here.</summary>
        public Action<InventoryResult> Committed;

        // ------------------------------------------------------------------ spawn

        public byte[] Spawn(int startSlot)
        {
            Read(_planned, null);
            Array.Copy(_planned.Ids, _inStep, WeaponSlots);
            var change = new LoadoutChange();
            for (var slot = 0; slot < WeaponSlots; slot++)
            {
                if (_planned.Ids[slot] != Guid.Empty)
                {
                    change.Slots.Add(New(slot, _planned));
                }
            }

            for (var key = 0; key < _planned.Spare.Length; key++)
            {
                if (_planned.Spare[key] > 0 && Uses(_planned, key))
                {
                    change.Reserves.Add(new LoadoutChange.ReserveChange { AmmoKey = key, Delta = _planned.Spare[key] });
                }
            }

            for (var i = 0; i < WeaponSlots && _planned.Ids[startSlot] == Guid.Empty; i++)
            {
                startSlot = (startSlot + 1) % WeaponSlots;
            }

            return LoadoutChangeCodec.WriteSpawn(startSlot, change);
        }

        // ------------------------------------------------------------------ announcing

        /// <summary>
        /// Whether the weapon step loses something when <paramref name="changes"/> happen: a weapon leaves its slot or gets
        /// other parts (ADR 034), or fewer spare rounds for a weapon that is carried. Then the request has to wait for its tick.
        /// </summary>
        public bool TakesAway(IReadOnlyList<ItemChange> changes)
        {
            Read(_scratch, changes);
            for (var slot = 0; slot < WeaponSlots; slot++)
            {
                if (_planned.Ids[slot] != Guid.Empty &&
                    (_planned.Ids[slot] != _scratch.Ids[slot] || _planned.Parts[slot] != _scratch.Parts[slot]))
                {
                    return true;
                }
            }

            for (var key = 0; key < _scratch.Spare.Length; key++)
            {
                if (_scratch.Spare[key] < _planned.Spare[key] && Uses(_planned, key))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Runs a request of the player: at once when the weapon step only gains or does not care, else at the tick its
        /// change was announced for. <paramref name="done"/> gets the result when it really happened, or why it did not.
        /// </summary>
        public void Request(Func<InventoryWorld, InventoryResult> operation, Action<InventoryResult> done)
        {
            var preview = _world.Preview(operation);
            if (!preview.Ok)
            {
                done(preview);
                return;
            }

            if (TakesAway(preview.Changes))
            {
                Announce(preview.Changes, () => done(operation(_world)));
                return;
            }

            done(operation(_world));
            Announce(); // what was gained
        }

        /// <summary>
        /// Announces the difference between what the weapon step will have and what the items say (after
        /// <paramref name="changes"/>, if those still have to happen: <paramref name="deferred"/> does them at the tick).
        /// </summary>
        public bool Announce(IReadOnlyList<ItemChange> changes = null, Action deferred = null) => Announce(changes, deferred, null);

        /// <summary>
        /// A trade is about to be carried out (ADR 021 T4): announces what leaves the backpack, also when that is nothing, so
        /// the player has a tick. Gains are not announced: they come after the commit, like any pickup.
        /// <paramref name="atTick"/> runs at that tick and says whether the player is held from then on.
        /// </summary>
        /// <param name="leaving">Only the changes of items that leave this character.</param>
        public bool AnnounceTrade(IReadOnlyList<ItemChange> leaving, Func<bool> atTick) =>
            !_closed && !_held && atTick != null && Announce(leaving, null, atTick);

        /// <summary>The trade is over: the step gets what the items say now.</summary>
        public void Release()
        {
            if (!_held)
            {
                return;
            }

            _held = false;
            if (!_closed)
            {
                Announce();
            }
        }

        private bool Announce(IReadOnlyList<ItemChange> changes, Action deferred, Func<bool> hold)
        {
            if (_held)
            {
                return true; // the trade's release announces everything at once
            }

            Read(_scratch, changes);
            if (deferred != null)
            {
                KeepGainsForLater();
            }

            var change = Difference(null);
            if (change.IsEmpty && deferred == null && hold == null)
            {
                _planned.CopyFrom(_scratch); // only ammo that nothing here uses
                return true;
            }

            if (!_player.TryGetChangeTick(out var tick))
            {
                return false; // the player has not started: nothing may change under its first prediction
            }

            // Never before an earlier one, and never in the past.
            tick = Math.Max(tick, _lastTick + 1);
            if (_announced.Count > 0)
            {
                tick = Math.Max(tick, _announced[_announced.Count - 1].Change.Tick);
            }

            change.Tick = tick;
            _planned.CopyFrom(_scratch);
            _announced.Add(new Announced { Change = change, Ids = (Guid[])_scratch.Ids.Clone(), Deferred = deferred, Hold = hold });
            HasDeferred |= deferred != null || hold != null;
            Announcements++;
            _player.SendLoadoutChange(LoadoutChangeCodec.Write(change));
            return true;
        }

        /// <summary>
        /// Something that waits for its tick also puts rounds in the backpack: those that do not fit in a smaller magazine
        /// (ADR 034). How many is only known then, because the weapon can still fire, so they are announced after it ran.
        /// </summary>
        private void KeepGainsForLater()
        {
            for (var key = 0; key < _scratch.Spare.Length; key++)
            {
                if (_scratch.Spare[key] > _planned.Spare[key] && Uses(_planned, key))
                {
                    _scratch.Spare[key] = _planned.Spare[key];
                }
            }
        }

        /// <summary>
        /// From what the step will have to what <c>_scratch</c> says. With <paramref name="applied"/>, a change that was just
        /// applied, also a weapon it brought in whose magazine is not the announced one any more.
        /// </summary>
        private LoadoutChange Difference(LoadoutChange applied)
        {
            var change = new LoadoutChange();
            for (var slot = 0; slot < WeaponSlots; slot++)
            {
                if (_scratch.Ids[slot] == _planned.Ids[slot])
                {
                    var isRefit = _scratch.Ids[slot] != Guid.Empty && _scratch.Parts[slot] != _planned.Parts[slot];
                    if (applied != null && (isRefit || IsStale(applied, slot)))
                    {
                        change.Slots.Add(New(slot, _scratch)); // the item's own rounds: the step may have let go of some
                    }
                    else if (isRefit)
                    {
                        change.Slots.Add(Moved(slot, slot));
                    }

                    continue;
                }

                var from = _scratch.Ids[slot] == Guid.Empty ? -1 : Array.IndexOf(_planned.Ids, _scratch.Ids[slot]);
                change.Slots.Add(from < 0 || applied != null && _scratch.Parts[slot] != _planned.Parts[from]
                    ? New(slot, _scratch)
                    : Moved(slot, from));
            }

            for (var key = 0; key < _scratch.Spare.Length; key++)
            {
                if (!Uses(_scratch, key))
                {
                    continue;
                }

                // The step only knows the rounds of ammo that one of its weapons uses.
                var delta = _scratch.Spare[key] - (Uses(_planned, key) ? _planned.Spare[key] : 0);
                if (delta != 0)
                {
                    change.Reserves.Add(new LoadoutChange.ReserveChange { AmmoKey = key, Delta = delta });
                }
            }

            return change;
        }

        /// <summary>A weapon the step has already, from a slot to a slot, with other parts when they changed.</summary>
        private LoadoutChange.SlotChange Moved(int slot, int from)
        {
            var change = _scratch.Parts[slot] != _planned.Parts[from] ? New(slot, _scratch) : new LoadoutChange.SlotChange();
            change.Slot = (byte)slot;
            change.From = (sbyte)from;
            return change;
        }

        private bool IsStale(LoadoutChange applied, int slot)
        {
            foreach (var change in applied.Slots)
            {
                if (change.Slot == slot && change.From == LoadoutChange.NotFromSlot && change.Entry.HasWeapon)
                {
                    return change.Entry.Magazine != _scratch.Rounds[slot];
                }
            }

            return false;
        }

        // ------------------------------------------------------------------ the weapon step

        public void BeforeStep(uint inputTick, ref WeaponState weapon, ref WeaponLoadout loadout)
        {
            while (_announced.Count > 0 && _announced[0].Change.Tick < inputTick)
            {
                ApplyFirst(_announced[0].Change.Tick, ref weapon, ref loadout);
            }
        }

        public void AfterStep(uint inputTick, in WeaponStepResult step, in WeaponState before, ref WeaponState weapon,
            ref WeaponLoadout loadout)
        {
            _lastTick = inputTick;
            if (step.RoundsLoaded > 0 && !_closed)
            {
                Reload(before, step.RoundsLoaded, loadout);
            }

            if (step.Holstered && !_closed)
            {
                SetRounds(_inStep[step.HolsteredSlot], step.HolsteredMagazine);
            }

            while (_announced.Count > 0 && _announced[0].Change.Tick <= inputTick)
            {
                ApplyFirst(inputTick, ref weapon, ref loadout);
            }
        }

        private void Reload(in WeaponState before, int rounds, in WeaponLoadout loadout)
        {
            var id = _inStep[before.Slot];
            SetRounds(id, before.Magazine);
            var key = loadout.Get(before.Slot).AmmoKey;
            var result = _world.Load(_character.Id, id, _content.ItemOfAmmo(key), rounds);
            if (!result.Ok || result.Amount != rounds)
            {
                Mismatches++;
            }

            _planned.Spare[key] -= result.Amount;
            Committed?.Invoke(result);
        }

        private void ApplyFirst(uint tick, ref WeaponState weapon, ref WeaponLoadout loadout)
        {
            var next = _announced[0];
            _announced.RemoveAt(0);
            var waited = next.Deferred != null || next.Hold != null;
            if (waited)
            {
                SyncRounds(weapon, loadout);
                HasDeferred = false;
            }

            ApplyToStep(tick, next.Change, next.Ids, ref weapon, ref loadout);
            if (waited)
            {
                // A reload in between may have left fewer rounds than announced: go on from what the step really has.
                for (var slot = 0; slot < WeaponSlots; slot++)
                {
                    var entry = loadout.Get(slot);
                    if (entry.HasWeapon && entry.AmmoKey >= 0)
                    {
                        _planned.Spare[entry.AmmoKey] = entry.Reserve;
                    }
                }

                if (next.Hold != null)
                {
                    // Held: the rounds are gone from the step and still in the items until the trade is carried out.
                    _held = next.Hold() && !_closed;
                }
                else
                {
                    next.Deferred();
                }

                if (!_held && !_closed)
                {
                    PutRight(tick, next.Change, ref weapon, ref loadout);
                }
            }

            if (_announced.Count == 0 && !_closed && !_held)
            {
                Compare(tick, ref loadout);
            }
        }

        private void ApplyToStep(uint tick, LoadoutChange change, Guid[] ids, ref WeaponState weapon, ref WeaponLoadout loadout)
        {
            var moved = -1;
            foreach (var slot in change.Slots)
            {
                if (slot.From == weapon.Slot)
                {
                    moved = slot.Slot;
                }
            }

            change.Apply(ref weapon, ref loadout);
            Array.Copy(ids, _inStep, WeaponSlots);
            if (moved >= 0 && moved != weapon.Slot)
            {
                _player.SendMagazine(tick, moved, loadout.Get(moved)); // only the step knew this number
            }
        }

        /// <summary>
        /// A request that waited for its tick ran: the items may not be what was announced, because somebody else took the
        /// weapon or fired it meanwhile. A weapon is put right in this same tick: the step must never hold one that is not
        /// the player's, or rounds it does not have. The owner hears of it too late and is corrected, once. Spare rounds can
        /// wait for a tick ahead, as always.
        /// </summary>
        private void PutRight(uint tick, LoadoutChange applied, ref WeaponState weapon, ref WeaponLoadout loadout)
        {
            Read(_scratch, null);
            var change = Difference(applied);
            if (change.Slots.Count == 0)
            {
                Announce();
                return;
            }

            change.Tick = tick;
            _planned.CopyFrom(_scratch);
            Announcements++;
            _player.SendLoadoutChange(LoadoutChangeCodec.Write(change));
            ApplyToStep(tick, change, _scratch.Ids, ref weapon, ref loadout);
        }

        /// <summary>Both sides are up to date: their spare rounds must be equal. If not, the items are right.</summary>
        private void Compare(uint tick, ref WeaponLoadout loadout)
        {
            for (var slot = 0; slot < WeaponSlots; slot++)
            {
                var entry = loadout.Get(slot);
                if (!entry.HasWeapon || entry.AmmoKey < 0)
                {
                    continue;
                }

                var spare = _character.CountInBackpack(_content.ItemOfAmmo(entry.AmmoKey));
                if (entry.Reserve != spare && _planned.Spare[entry.AmmoKey] == spare)
                {
                    Mismatches++;
                    loadout.SetReserve(slot, spare);
                    _player.SendMagazine(tick, slot, loadout.Get(slot));
                }
            }
        }

        // ------------------------------------------------------------------ rounds

        /// <summary>Writes the rounds that were fired to the weapon items: before a weapon is dropped, at death, on leaving.</summary>
        public void SyncRounds(in WeaponState weapon, in WeaponLoadout loadout)
        {
            for (var slot = 0; slot < WeaponSlots; slot++)
            {
                if (_inStep[slot] != Guid.Empty)
                {
                    SetRounds(_inStep[slot], slot == weapon.Slot ? weapon.Magazine : loadout.Get(slot).Magazine);
                }
            }
        }

        private void SetRounds(Guid id, int rounds)
        {
            if (!_world.TryFind(id, out var at, out var item) || item.LoadedRounds == rounds)
            {
                return;
            }

            if (!_world.FindContainer(at.Container).Owner.IsCharacter(_character.Id))
            {
                Mismatches++; // never write to a weapon that somebody else has
                return;
            }

            var result = _world.SetLoadedRounds(id, rounds);
            if (!result.Ok)
            {
                Mismatches++; // more rounds in the step than in the item
            }

            Committed?.Invoke(result);
        }

        /// <summary>The dev audit: what the weapon step has and the items do not say, when nothing is under way.</summary>
        public void FindProblems(in WeaponState weapon, in WeaponLoadout loadout, List<string> problems)
        {
            if (_closed || _held || _announced.Count > 0)
            {
                return;
            }

            for (var slot = 0; slot < WeaponSlots; slot++)
            {
                var item = _character.Equipment[slot];
                var entry = loadout.Get(slot);
                var expected = item.IsEmpty ? -1 : _content.WeaponOf(item.Item);
                if (loadout.WeaponIndexAt(slot) != expected)
                {
                    problems.Add($"Character {_character.Id} slot {slot}: the step has weapon {loadout.WeaponIndexAt(slot)}, the items {expected}.");
                }
                else if (expected >= 0 && entry.Parts != item.Parts.Packed)
                {
                    problems.Add($"Character {_character.Id} slot {slot}: the step has parts {entry.Parts:x}, the items {item.Parts.Packed:x}.");
                }
                else if (expected >= 0 && entry.AmmoKey >= 0)
                {
                    var spare = _character.CountInBackpack(_content.ItemOfAmmo(entry.AmmoKey));
                    var magazine = slot == weapon.Slot ? weapon.Magazine : entry.Magazine;
                    if (entry.Reserve != spare || magazine > item.LoadedRounds)
                    {
                        problems.Add($"Character {_character.Id} slot {slot}: the step has {magazine} + {entry.Reserve} rounds, the items {item.LoadedRounds} + {spare}.");
                    }
                }
            }
        }

        /// <summary>
        /// The character is dead or gone: no request that waits runs any more. What was announced still reaches the weapon
        /// step at its tick, because the owner applies it too; the step does nothing for a dead player.
        /// </summary>
        public void Close()
        {
            _closed = true;
            _held = false;
            HasDeferred = false;
            for (var i = 0; i < _announced.Count; i++)
            {
                var announced = _announced[i];
                announced.Deferred = null;
                announced.Hold = null;
                _announced[i] = announced;
            }
        }

        // ------------------------------------------------------------------ reading the items

        /// <summary>The weapons everybody sees, for <see cref="IInventoryPlayer.SetCarried"/>.</summary>
        public uint Carried()
        {
            var packed = 0u;
            for (var slot = 0; slot < WeaponSlots; slot++)
            {
                var item = _character.Equipment[slot];
                var weapon = item.IsEmpty ? -1 : _content.WeaponOf(item.Item);
                packed |= (uint)(weapon < 0 ? 255 : weapon) << (8 * slot);
            }

            return packed;
        }

        /// <summary>The parts on them, for <see cref="IInventoryPlayer.SetCarriedParts"/>.</summary>
        public void CarriedParts(ulong[] into)
        {
            for (var slot = 0; slot < WeaponSlots; slot++)
            {
                into[slot] = _character.Equipment[slot].Parts.Packed;
            }
        }

        private void Read(Holding into, IReadOnlyList<ItemChange> changes)
        {
            for (var slot = 0; slot < WeaponSlots; slot++)
            {
                Put(into, slot, _character.Equipment[slot]);
            }

            for (var key = 0; key < into.Spare.Length; key++)
            {
                into.Spare[key] = _character.CountInBackpack(_content.ItemOfAmmo(key));
            }

            if (changes == null)
            {
                return;
            }

            foreach (var change in changes)
            {
                if (change.From.Container == _character.Equipment.Id && change.From.Slot < WeaponSlots &&
                    into.Ids[change.From.Slot] == change.ItemId)
                {
                    Put(into, change.From.Slot, default);
                }

                Count(into, change.Before, change.From, -1);
                Count(into, change.After, change.To, 1);
            }

            foreach (var change in changes)
            {
                if (!change.Destroyed && change.To.Container == _character.Equipment.Id && change.To.Slot < WeaponSlots)
                {
                    Put(into, change.To.Slot, change.After);
                }
            }
        }

        private void Count(Holding into, in ItemInstance item, SlotAddress at, int sign)
        {
            if (!item.IsEmpty && at.Container == _character.Backpack.Id && _content.AmmoKeyOf(item.Item) is var key && key >= 0)
            {
                into.Spare[key] += sign * item.Quantity;
            }
        }

        private static void Put(Holding into, int slot, in ItemInstance item)
        {
            into.Ids[slot] = item.Id;
            into.Items[slot] = item.IsEmpty ? -1 : item.Item;
            into.Rounds[slot] = item.LoadedRounds;
            into.Parts[slot] = item.Parts.Packed;
        }

        private LoadoutChange.SlotChange New(int slot, Holding holding)
        {
            var change = new LoadoutChange.SlotChange { Slot = (byte)slot, From = LoadoutChange.NotFromSlot };
            if (holding.Ids[slot] != Guid.Empty && 
                _content.TryGet(_content.WeaponOf(holding.Items[slot]), holding.Parts[slot], out change.Entry))
            {
                change.Entry.Magazine = (byte)holding.Rounds[slot];
            }

            return change;
        }

        private bool Uses(Holding holding, int ammoKey)
        {
            for (var slot = 0; slot < WeaponSlots; slot++)
            {
                if (holding.Ids[slot] != Guid.Empty &&
                    _content.TryGet(_content.WeaponOf(holding.Items[slot]), out var entry) && entry.AmmoKey == ammoKey)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
