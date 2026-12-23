using System;
using System.Collections.Generic;

namespace Game.Inventory.Server
{
    /// <summary>The stash of a character's account, in the world as long as the character is (ADR 020 Z2).</summary>
    public sealed class CharacterStash
    {
        internal CharacterStash(Guid account, ItemContainer items, int usableSlots)
        {
            Account = account;
            Items = items;
            UsableSlots = usableSlots;
        }

        public Guid Account { get; }

        /// <summary>Can have more slots than <see cref="UsableSlots"/> when the limit was lowered, and locked ones.</summary>
        public ItemContainer Items { get; }

        /// <summary>From here on things only come out.</summary>
        public int UsableSlots { get; }
    }

    /// <summary>Why something in the stash stays with the API and out of the world (ADR 020 Z3).</summary>
    public enum HeldBackReason : byte
    {
        /// <summary>This build does not have it, or not the rounds in it.</summary>
        UnknownItem,

        /// <summary>Its slot is above <see cref="InventoryWorld.MaxStashSlots"/>.</summary>
        SlotTooHigh,

        /// <summary>Today's content allows it only in more slots than are free.</summary>
        NoRoomToRepair,

        /// <summary>A bug somewhere: the answer makes no sense, or the item is in the world already.</summary>
        Wrong,
    }

    /// <summary>Something in the stash that did not come into the world. Its slot is locked, so that nothing takes its place.</summary>
    public readonly struct HeldBackItem
    {
        public readonly int Slot;
        public readonly HeldBackReason Reason;

        /// <summary>For the operator.</summary>
        public readonly string What;

        public HeldBackItem(int slot, HeldBackReason reason, string what)
        {
            Slot = slot;
            Reason = reason;
            What = what;
        }

        public override string ToString() => $"slot {Slot}: {Reason}, {What}";
    }

    /// <summary>The stash (ADR 020): moves to and from it are <see cref="Move"/>, <see cref="Put"/>, <see cref="Equip"/> and <see cref="Take"/>.</summary>
    public sealed partial class InventoryWorld
    {
        /// <summary>A slot is one byte for the clients, and 255 means "any".</summary>
        public const int MaxStashSlots = 254;

        /// <summary>
        /// Puts the stash of a character's account in the world, right after <see cref="LoadCharacter"/>. Not in the journal:
        /// the API has it already. An item that cannot be handled here is left out and its slot locked; the others come in.
        /// </summary>
        /// <param name="slots">Today's limit. What lies above it stays, and can only come out.</param>
        /// <param name="heldBack">Has what the caller could not read; gets everything else that is left out.</param>
        /// <exception cref="ArgumentException">The character is not here or has a stash, or the account's stash is here already.</exception>
        public CharacterStash LoadStash(Guid character, Guid account, int slots, IReadOnlyList<StoredItem> items,
            List<HeldBackItem> heldBack)
        {
            RefuseWhileBusy();
            var owner = FindCharacter(character);
            if (owner == null || owner.Stash != null || account == Guid.Empty)
            {
                throw new ArgumentException($"No character {character} without a stash, or no account.", nameof(character));
            }

            foreach (var other in _characters.Values)
            {
                if (other.Stash?.Account == account)
                {
                    throw new ArgumentException($"The stash of account {account} is here already, with {other.Id}.", nameof(account));
                }
            }

            var usable = Math.Max(0, Math.Min(slots, MaxStashSlots));
            var loaded = ChooseLoadable(items, usable, heldBack);
            var count = usable;
            foreach (var stored in loaded)
            {
                count = Math.Max(count, stored.Slot + 1);
            }

            foreach (var held in heldBack)
            {
                count = held.Slot < MaxStashSlots ? Math.Max(count, held.Slot + 1) : count;
            }

            var container = AddContainer(ContainerKind.Stash, ItemOwner.Stash(account), count);
            foreach (var held in heldBack)
            {
                if (held.Slot >= 0 && held.Slot < count)
                {
                    container.Lock(held.Slot);
                }
            }

            foreach (var stored in loaded)
            {
                container.Set(stored.Slot, stored.Item);
                Index.Add(stored.Item.Id, new SlotAddress(container.Id, stored.Slot));
                AddUnits(Catalog, _created, stored.Item, 1);
            }

            return owner.Stash = new CharacterStash(account, container, usable);
        }

        /// <summary>Takes an item out of the own stash: worn when it fits an empty slot, else as much as slots and weight allow.</summary>
        public InventoryResult Take(Guid actor, Guid item, int amount = All, bool autoEquip = true)
        {
            var character = FindCharacter(actor);
            if (character == null)
            {
                return Refuse(InventoryError.UnknownCharacter);
            }

            if (!TryFind(item, out var from, out var source))
            {
                return Refuse(InventoryError.ItemGone);
            }

            return from.Container != character.Stash?.Items.Id
                ? Refuse(InventoryError.NotYours)
                : TakeUp(character, from, source, amount, autoEquip, ItemChangeReason.Move);
        }

        // ------------------------------------------------------------------ loading

        private List<StoredItem> ChooseLoadable(IReadOnlyList<StoredItem> items, int usable, List<HeldBackItem> heldBack)
        {
            // Every slot something is in, also what is held back: the free ones are for repairs.
            var inSlot = new Dictionary<int, int>();
            var ids = new Dictionary<Guid, int>();
            foreach (var held in heldBack)
            {
                Add(inSlot, held.Slot);
            }

            foreach (var stored in items)
            {
                Add(inSlot, stored.Slot);
                Add(ids, stored.Item.Id);
            }

            var free = usable;
            foreach (var slot in inSlot.Keys)
            {
                free -= slot >= 0 && slot < usable ? 1 : 0;
            }

            var loaded = new List<StoredItem>(items.Count);
            foreach (var stored in items)
            {
                var item = stored.Item;
                var isWrong = stored.Equipped || stored.Slot < 0 || item.IsEmpty || !Catalog.IsItem(item.Item) || item.Quantity < 1 ||
                              item.Durability < 0 || item.LoadedRounds < 0 ||
                              (item.LoadedRounds > 0 && !Catalog.IsItem(item.LoadedAmmo)) || HasUnknownPart(item) ||
                              inSlot[stored.Slot] > 1 || ids[item.Id] > 1 || Index.ContainsKey(item.Id);
                var needed = isWrong ? 0 : SlotsToRepair(item);
                if (isWrong || stored.Slot >= MaxStashSlots || needed > free)
                {
                    heldBack.Add(new HeldBackItem(stored.Slot, isWrong ? HeldBackReason.Wrong
                        : needed > free ? HeldBackReason.NoRoomToRepair
                        : HeldBackReason.SlotTooHigh, item.ToString()));
                    continue;
                }

                free -= needed;
                loaded.Add(stored);
            }

            return loaded;
        }

        private static void Add<T>(Dictionary<T, int> counts, T key)
        {
            counts.TryGetValue(key, out var count);
            counts[key] = count + 1;
        }

        // ------------------------------------------------------------------ after a content change

        /// <summary>The rounds in it that today's content does not allow.</summary>
        private int SurplusRounds(in ItemInstance item) =>
            item.LoadedRounds == 0 ? 0
            : !Catalog.Accepts(item.Item, item.LoadedAmmo) ? item.LoadedRounds
            : Math.Max(0, item.LoadedRounds - Catalog.MagazineSize(item));

        /// <summary>The free slots <see cref="RepairStash"/> fills for this item.</summary>
        private int SlotsToRepair(in ItemInstance item)
        {
            var surplus = SurplusRounds(item);
            return Stacks(item.Quantity, item.Item) - 1 + (surplus > 0 ? Stacks(surplus, item.LoadedAmmo) : 0) + WrongParts(item);
        }

        private int WrongParts(ItemInstance item)
        {
            var count = 0;
            for (int place; (place = Catalog.FirstWrongPart(item.Item, item.Parts)) >= 0; count++)
            {
                item = item.WithParts(item.Parts.With(place, 0));
            }

            return count;
        }

        private int Stacks(int units, int item) => (units - 1) / Catalog[item].MaxStack + 1;

        /// <summary>
        /// Puts right what today's content no longer allows. Other than for what a character carries, nothing is destroyed and
        /// nothing leaves the stash: <see cref="LoadStash"/> let in only what there is room for.
        /// </summary>
        private void RepairStash(CharacterStash stash, List<InventoryResult> results)
        {
            for (var slot = 0; slot < stash.Items.SlotCount; slot++)
            {
                var at = new SlotAddress(stash.Items.Id, slot);
                var item = stash.Items[slot];
                if (item.IsEmpty || IsValid(Catalog, item))
                {
                    continue;
                }

                // One thing at a time: the API checks each change against its reason.
                for (int wrong; (wrong = Catalog.FirstWrongPart(item.Item, item.Parts)) >= 0; item = stash.Items[slot])
                {
                    var (gun, place) = (item, wrong);
                    results.Add(Run(ItemChangeReason.Unfit, tx =>
                    {
                        tx.AllowInvalid = true; // the next steps look after the rest
                        tx.Set(at, gun.WithParts(gun.Parts.With(place, 0)));
                        return AddStacks(tx, stash, Catalog.PartItem(gun.Parts[place]), 1, gun.Id);
                    }));
                    if (!results[results.Count - 1].Ok)
                    {
                        break; // there was room for all of it (LoadStash); never go round for ever
                    }
                }

                item = stash.Items[slot];
                var surplus = SurplusRounds(item);
                if (surplus > 0)
                {
                    results.Add(Run(ItemChangeReason.Unloaded, tx =>
                    {
                        tx.AllowInvalid = true; // the next steps look after the rest
                        tx.Set(at, item.WithLoaded(item.LoadedAmmo, item.LoadedRounds - surplus));
                        return AddStacks(tx, stash, item.LoadedAmmo, surplus, item.Id);
                    }));
                    item = stash.Items[slot];
                }

                var settings = Catalog[item.Item];
                if (item.Durability > settings.MaxDurability)
                {
                    results.Add(Run(ItemChangeReason.Worn, tx =>
                    {
                        tx.AllowInvalid = true;
                        tx.Set(at, item.WithDurability(settings.MaxDurability));
                        return InventoryError.None;
                    }));
                    item = stash.Items[slot];
                }

                if (item.Quantity > settings.MaxStack)
                {
                    results.Add(Run(ItemChangeReason.Split, tx =>
                    {
                        tx.Set(at, item.WithQuantity(settings.MaxStack));
                        return AddStacks(tx, stash, item.Item, item.Quantity - settings.MaxStack, item.Id);
                    }));
                }
            }
        }

        private InventoryError AddStacks(InventoryTransaction tx, CharacterStash stash, int item, int units, Guid related)
        {
            while (units > 0)
            {
                var free = stash.Items.FirstFree(stash.UsableSlots);
                if (free < 0)
                {
                    return InventoryError.NoSpace;
                }

                var stack = new ItemInstance(tx.Mint(), item, Math.Min(units, Catalog[item].MaxStack));
                tx.Set(new SlotAddress(stash.Items.Id, free), stack);
                tx.Relate(stack.Id, related);
                units -= stack.Quantity;
            }

            return InventoryError.None;
        }
    }
}
