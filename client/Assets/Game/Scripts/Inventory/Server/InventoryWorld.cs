using System;
using System.Collections.Generic;

namespace Game.Inventory.Server
{
    /// <summary>
    /// Every item of one game server and the only code that may change them (ADR 007). Each operation is all-or-nothing:
    /// it is checked, recorded in the <see cref="IItemJournal"/> and done, or it changes nothing and says why.
    /// <para>
    /// Callers check what this class cannot know: that the player is alive, close enough, has the container open and is not
    /// sending too fast (ADR 007 I8). Positions of ground items are the caller's too. Not thread-safe: main thread only.
    /// </para>
    /// </summary>
    public sealed partial class InventoryWorld
    {
        /// <summary>As an amount: everything there is.</summary>
        public const int All = int.MaxValue;

        private readonly IItemJournal _journal;
        private readonly IItemIdSource _ids;
        private readonly Dictionary<int, ItemContainer> _containers = new Dictionary<int, ItemContainer>();
        private readonly Dictionary<Guid, CharacterInventory> _characters = new Dictionary<Guid, CharacterInventory>();
        private readonly Dictionary<int, long> _created = new Dictionary<int, long>();
        private readonly Dictionary<int, long> _used = new Dictionary<int, long>();
        private int _lastContainer;
        private bool _busy;
        private bool _preview;

        public InventoryWorld(ItemCatalog catalog, CarrySettings carry, IItemJournal journal, IItemIdSource ids = null)
        {
            Catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            Carry = carry.BaseSlots > 0 ? carry : throw new ArgumentException("Not initialised.", nameof(carry));
            _journal = journal ?? throw new ArgumentNullException(nameof(journal));
            _ids = ids ?? new RandomItemIds();
            Ground = AddContainer(ContainerKind.Ground, ItemOwner.World, 0);
        }

        public ItemCatalog Catalog { get; }

        /// <summary>
        /// The setter is for tests: they lower a limit under a character, the state of one that was saved
        /// under higher limits.
        /// </summary>
        public CarrySettings Carry { get; internal set; }

        /// <summary>Everything lying on the ground.</summary>
        public ItemContainer Ground { get; }

        /// <summary>The sequence number of the last committed change.</summary>
        public long Sequence { get; private set; }

        /// <summary>Operations undone by the safety net (<see cref="InventoryError.Internal"/>). Anything but 0 is a bug.</summary>
        public int InternalErrors { get; private set; }

        public IEnumerable<ItemContainer> Containers => _containers.Values;

        public IEnumerable<CharacterInventory> Characters => _characters.Values;

        internal Dictionary<Guid, SlotAddress> Index { get; } = new Dictionary<Guid, SlotAddress>();

        // ------------------------------------------------------------------ places

        /// <summary>A crate in the world.</summary>
        public ItemContainer AddCrate(int slots)
        {
            if (slots < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(slots), slots, "At least 1.");
            }

            return AddContainer(ContainerKind.Crate, ItemOwner.World, slots);
        }

        /// <summary>A character that carries nothing yet.</summary>
        public CharacterInventory AddCharacter(Guid id)
        {
            if (id == Guid.Empty || _characters.ContainsKey(id))
            {
                throw new ArgumentException($"Character '{id}' is empty or already here.", nameof(id));
            }

            var owner = ItemOwner.Character(id);
            var character = new CharacterInventory(id, this,
                AddContainer(ContainerKind.Equipment, owner, CarryRules.EquipSlotCount),
                AddContainer(ContainerKind.Backpack, owner, Carry.BaseSlots + Catalog.MaxBackpackExtraSlots));
            _characters.Add(id, character);
            return character;
        }

        /// <summary>
        /// Removes a character that carries nothing. False when there is none or it still has items: those must go
        /// somewhere first (a body, or with <see cref="UnloadCharacter"/> back to the API), never just disappear.
        /// </summary>
        public bool RemoveCharacter(Guid id)
        {
            if (!_characters.TryGetValue(id, out var character) || !character.Equipment.IsEmpty || !character.Backpack.IsEmpty ||
                character.Stash is { Items: { IsEmpty: false } })
            {
                return false;
            }

            _characters.Remove(id);
            _containers.Remove(character.Equipment.Id);
            _containers.Remove(character.Backpack.Id);
            if (character.Stash != null)
            {
                _containers.Remove(character.Stash.Items.Id);
            }

            return true;
        }

        /// <summary>Removes a crate or body with everything in it (an expired body).</summary>
        public InventoryResult RemoveContainer(int id)
        {
            if (!_containers.TryGetValue(id, out var container) ||
                (container.Kind != ContainerKind.Crate && container.Kind != ContainerKind.Body))
            {
                return Refuse(InventoryError.UnknownContainer);
            }

            RefuseInPreview();
            var result = Run(ItemChangeReason.Expired, tx =>
            {
                for (var slot = 0; slot < container.SlotCount; slot++)
                {
                    Destroy(tx, new SlotAddress(id, slot));
                }

                return InventoryError.None;
            });
            if (result.Ok)
            {
                _containers.Remove(id);
            }

            return result;
        }

        /// <summary>Null when there is none.</summary>
        public ItemContainer FindContainer(int id) => _containers.TryGetValue(id, out var c) ? c : null;

        /// <summary>Null when the character is not on this server.</summary>
        public CharacterInventory FindCharacter(Guid id) => _characters.TryGetValue(id, out var c) ? c : null;

        /// <summary>Where an item is. False when it does not exist.</summary>
        public bool TryFind(Guid item, out SlotAddress at, out ItemInstance value)
        {
            if (Index.TryGetValue(item, out at))
            {
                value = ContainerAt(at)[at.Slot];
                return true;
            }

            value = default;
            return false;
        }

        internal ItemContainer ContainerAt(SlotAddress at) => _containers[at.Container];

        internal CharacterInventory CharacterOf(ItemOwner owner) =>
            owner.Kind == OwnerKind.Character ? FindCharacter(owner.Id) : null;

        private void RefuseInPreview()
        {
            if (_preview)
            {
                throw new InvalidOperationException("This operation changes the containers and cannot be previewed.");
            }
        }

        private ItemContainer AddContainer(ContainerKind kind, ItemOwner owner, int slots)
        {
            RefuseInPreview();
            var container = new ItemContainer(++_lastContainer, kind, owner, slots);
            _containers.Add(container.Id, container);
            return container;
        }

        internal Guid NextId()
        {
            var id = _ids.Next();
            if (id == Guid.Empty || Index.ContainsKey(id))
            {
                throw new InvalidOperationException($"The id source returned '{id}', which is empty or in use.");
            }

            return id;
        }

        // ------------------------------------------------------------------ transactions

        private static InventoryResult Refuse(InventoryError error) =>
            new InventoryResult(error, 0, Guid.Empty, null);

        /// <summary>
        /// What <paramref name="operation"/> would do now: the same result and changes, but nothing happens and nothing is
        /// recorded. New items in it have ids that are never used again. Not for operations that add or remove a container.
        /// </summary>
        public InventoryResult Preview(Func<InventoryWorld, InventoryResult> operation)
        {
            if (_preview)
            {
                throw new InvalidOperationException("A preview is already running.");
            }

            _preview = true;
            try
            {
                return operation(this);
            }
            finally
            {
                _preview = false;
            }
        }

        /// <summary>Runs an operation: all of it, or none of it.</summary>
        internal InventoryResult Run(ItemChangeReason reason, Func<InventoryTransaction, InventoryError> operation)
        {
            if (_busy)
            {
                throw new InvalidOperationException("An inventory operation is already running.");
            }

            _busy = true;
            RefusedFor = Guid.Empty;
            var tx = new InventoryTransaction(this);
            try
            {
                var error = operation(tx);
                if (error == InventoryError.None)
                {
                    error = tx.Check();
                    RefusedFor = tx.Refused;
                }

                if (error != InventoryError.None)
                {
                    tx.Rollback();
                    if (error == InventoryError.Internal)
                    {
                        InternalErrors++;
                    }

                    return Refuse(error);
                }

                var changes = tx.BuildChanges(reason, Sequence + 1);
                if (_preview)
                {
                    tx.Rollback();
                    return new InventoryResult(InventoryError.None, tx.Amount, tx.ResultItem, changes);
                }

                if (changes.Count > 0)
                {
                    _journal.Append(changes);
                }

                Sequence += changes.Count;
                AddAll(_created, tx.Created);
                AddAll(_used, tx.Used);
                return new InventoryResult(InventoryError.None, tx.Amount, tx.ResultItem, changes);
            }
            catch
            {
                tx.Rollback();
                throw;
            }
            finally
            {
                _busy = false;
            }
        }

        private static void AddAll(Dictionary<int, long> total, Dictionary<int, long> part)
        {
            foreach (var pair in part)
            {
                total.TryGetValue(pair.Key, out var sum);
                total[pair.Key] = sum + pair.Value;
            }
        }

        // ------------------------------------------------------------------ audit

        internal static bool IsValid(ItemCatalog catalog, in ItemInstance item)
        {
            var settings = catalog[item.Item];
            return item.Quantity >= 1 && item.Quantity <= settings.MaxStack &&
                   item.Durability >= 0 && item.Durability <= settings.MaxDurability &&
                   item.LoadedRounds >= 0 && item.LoadedRounds <= catalog.MagazineSize(item) &&
                   (item.LoadedRounds == 0 || catalog.Accepts(item.Item, item.LoadedAmmo)) &&
                   catalog.FirstWrongPart(item.Item, item.Parts) < 0;
        }

        /// <summary>The item, the rounds in it and the parts on it.</summary>
        internal static void AddUnits(ItemCatalog catalog, Dictionary<int, long> units, in ItemInstance item, int sign)
        {
            if (item.IsEmpty)
            {
                return;
            }

            units.TryGetValue(item.Item, out var sum);
            units[item.Item] = sum + sign * item.Quantity;
            if (item.LoadedRounds > 0)
            {
                units.TryGetValue(item.LoadedAmmo, out sum);
                units[item.LoadedAmmo] = sum + sign * item.LoadedRounds;
            }

            for (var place = 0; place < WeaponParts.Places && !item.Parts.IsEmpty; place++)
            {
                if (item.Parts[place] != 0)
                {
                    var part = catalog.PartItem(item.Parts[place]); // -1, no item at all, never balances
                    units.TryGetValue(part, out sum);
                    units[part] = sum + sign;
                }
            }
        }

        /// <summary>
        /// Checks the whole world: each item valid, in one place, and for each type created - used = present. Empty when
        /// fine. Too slow for every tick; meant for tests and an occasional check on a dev server.
        /// </summary>
        public List<string> FindProblems()
        {
            var problems = new List<string>();
            var seen = new HashSet<Guid>();
            var units = new Dictionary<int, long>();
            foreach (var container in _containers.Values)
            {
                for (var slot = 0; slot < container.SlotCount; slot++)
                {
                    var item = container[slot];
                    if (item.IsEmpty)
                    {
                        continue;
                    }

                    var at = new SlotAddress(container.Id, slot);
                    if (!seen.Add(item.Id))
                    {
                        problems.Add($"{item.Id} is in two places, one is {at}.");
                    }

                    if (!Index.TryGetValue(item.Id, out var place) || !place.Equals(at))
                    {
                        problems.Add($"{item.Id} is in {at} but the index says {place}.");
                    }

                    if (container.IsLocked(slot))
                    {
                        problems.Add($"{at} is locked and holds {item}.");
                    }

                    if (!IsValid(Catalog, item))
                    {
                        problems.Add($"{at} holds an invalid item: {item}.");
                    }

                    if (container.Kind == ContainerKind.Equipment && !CarryRules.Fits(Catalog[item.Item], (EquipSlot)slot))
                    {
                        problems.Add($"{Catalog[item.Item].Id} is worn in the {(EquipSlot)slot} slot.");
                    }

                    AddUnits(Catalog, units, item, 1);
                }
            }

            if (seen.Count != Index.Count)
            {
                problems.Add($"The index has {Index.Count} items, the containers {seen.Count}.");
            }

            for (var item = 0; item < Catalog.Count; item++)
            {
                units.TryGetValue(item, out var present);
                _created.TryGetValue(item, out var created);
                _used.TryGetValue(item, out var used);
                if (present != created - used)
                {
                    problems.Add($"{Catalog[item].Id}: {present} present, but {created} created - {used} used.");
                }
            }

            foreach (var character in _characters.Values)
            {
                for (var slot = character.UsableSlots; slot < character.Backpack.SlotCount; slot++)
                {
                    if (!character.Backpack[slot].IsEmpty)
                    {
                        problems.Add($"Character {character.Id} uses backpack slot {slot} of {character.UsableSlots}.");
                    }
                }
            }

            return problems;
        }
    }
}
