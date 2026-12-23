using System;
using System.Collections.Generic;

namespace Game.Inventory.Server
{
    /// <summary>The operations (ADR 007 I5, I6, I8).</summary>
    public sealed partial class InventoryWorld
    {
        // ------------------------------------------------------------------ requests of a player

        /// <summary>
        /// Takes an item from the world. Worn at once when the whole item fits an empty equipment slot
        /// (<paramref name="autoEquip"/>, ADR 007 Q6), else it joins stacks of its kind and then a free slot. Takes as much
        /// of a stack as slots and weight allow; <see cref="InventoryResult.Amount"/> tells how much.
        /// </summary>
        public InventoryResult Pickup(Guid actor, Guid item, int amount = All, bool autoEquip = true)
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

            return ContainerAt(from).Owner.Kind != OwnerKind.World
                ? Refuse(InventoryError.NotYours)
                : TakeUp(character, from, source, amount, autoEquip, ItemChangeReason.Pickup);
        }

        /// <summary>From a place the character may take from: worn, or as much as fits in the backpack.</summary>
        private InventoryResult TakeUp(CharacterInventory character, SlotAddress from, in ItemInstance source, int amount,
            bool autoEquip, ItemChangeReason reason)
        {
            if (amount < 1)
            {
                return Refuse(InventoryError.InvalidAmount);
            }

            amount = Math.Min(amount, source.Quantity);
            var settings = Catalog[source.Item];
            if (autoEquip && amount == source.Quantity)
            {
                var slot = FindEquipSlot(character, settings, emptyOnly: true);
                if (slot >= 0)
                {
                    return Run(reason,
                        tx => Relocate(tx, from, new SlotAddress(character.Equipment.Id, slot), amount));
                }
            }

            var free = character.LimitGrams - character.CarriedGrams;
            var unitGrams = settings.MaxStack > 1 ? settings.WeightGrams : CarryRules.WeightGrams(Catalog, source);
            if (unitGrams > 0)
            {
                amount = (int)Math.Min(amount, Math.Max(0, free) / unitGrams);
            }

            return amount == 0
                ? Refuse(InventoryError.TooHeavy)
                : Run(reason, tx => Store(tx, from, character.Backpack, character.UsableSlots, amount));
        }

        /// <summary>
        /// Puts an item, or part of a stack, on the ground. The caller gives it a position
        /// (<see cref="InventoryResult.Item"/>). Bring a weapon's rounds up to date first (<see cref="SetLoadedRounds"/>).
        /// </summary>
        public InventoryResult Drop(Guid actor, Guid item, int amount = All)
        {
            var error = FindOwn(actor, item, out _, out var from, out var source);
            if (error == InventoryError.None && amount < 1)
            {
                error = InventoryError.InvalidAmount;
            }

            return error != InventoryError.None
                ? Refuse(error)
                : Run(ItemChangeReason.Drop, tx => Relocate(tx, from,
                    new SlotAddress(Ground.Id, tx.FreeSlot(Ground, Ground.SlotCount)), Math.Min(amount, source.Quantity)));
        }

        /// <summary>
        /// Moves an item between slots of the character, of its stash and of world containers. Depending on the target this is a plain
        /// move, a split (part of a stack to an empty slot), a merge (onto a stack of the same kind, as much as fits) or a
        /// swap (onto something else). Equipping and unequipping are moves too. Putting something on the ground is
        /// <see cref="Drop"/>, because it needs a position.
        /// </summary>
        public InventoryResult Move(Guid actor, Guid item, SlotAddress to, int amount = All)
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

            var target = FindContainer(to.Container);
            if (target == null)
            {
                return Refuse(InventoryError.UnknownContainer);
            }

            if (!MayUse(actor, ContainerAt(from)) || !MayUse(actor, target))
            {
                return Refuse(InventoryError.NotYours);
            }

            if (target == Ground || to.Slot < 0 || to.Slot >= UsableSlots(character, target) || target.IsLocked(to.Slot))
            {
                return Refuse(InventoryError.InvalidSlot);
            }

            if (amount < 1)
            {
                return Refuse(InventoryError.InvalidAmount);
            }

            if (from.Equals(to))
            {
                return Refuse(InventoryError.NothingToDo);
            }

            amount = Math.Min(amount, source.Quantity);
            var there = target[to.Slot];
            if (there.IsEmpty)
            {
                return Run(ItemChangeReason.Move, tx => Relocate(tx, from, to, amount));
            }

            var maxStack = Catalog[source.Item].MaxStack;
            if (there.Item == source.Item && maxStack > 1)
            {
                amount = Math.Min(amount, maxStack - there.Quantity);
                return amount == 0
                    ? Refuse(InventoryError.StackFull)
                    : Run(ItemChangeReason.Move, tx => Merge(tx, from, to, amount));
            }

            // A swap with something on the ground would put the player's item there without a position.
            if (amount < source.Quantity || ContainerAt(from) == Ground)
            {
                return Refuse(InventoryError.SlotOccupied);
            }

            // Above the limit of the stash things only come out.
            if (from.Container == character.Stash?.Items.Id && from.Slot >= character.Stash.UsableSlots)
            {
                return Refuse(InventoryError.NoSpace);
            }

            return Run(ItemChangeReason.Move, tx =>
            {
                tx.Set(to, source);
                tx.Set(from, there);
                tx.Amount = amount;
                tx.ResultItem = source.Id;
                return InventoryError.None;
            });
        }

        /// <summary>
        /// Puts an item, or part of a stack, in the character's backpack, its stash or a world container without naming a slot: onto
        /// stacks of its kind, then a free slot. Takes what fits, at least one unit, and never swaps.
        /// </summary>
        public InventoryResult Put(Guid actor, Guid item, int container, int amount = All)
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

            var target = FindContainer(container);
            if (target == null || target == Ground || target == character.Equipment)
            {
                return Refuse(InventoryError.UnknownContainer);
            }

            if (!MayUse(actor, ContainerAt(from)) || !MayUse(actor, target))
            {
                return Refuse(InventoryError.NotYours);
            }

            if (amount < 1)
            {
                return Refuse(InventoryError.InvalidAmount);
            }

            if (from.Container == target.Id)
            {
                return Refuse(InventoryError.NothingToDo);
            }

            // A backpack that is taken off takes its own slots with it.
            var usable = target != character.Backpack ? UsableSlots(character, target)
                : from.Equals(new SlotAddress(character.Equipment.Id, (int)EquipSlot.Backpack)) ? Carry.BaseSlots
                : character.UsableSlots;
            return Run(ItemChangeReason.Move, tx => Store(tx, from, target, usable, Math.Min(amount, source.Quantity)));
        }

        /// <summary>Puts an item on: in an empty slot it fits, else in exchange for what is worn there.</summary>
        public InventoryResult Equip(Guid actor, Guid item)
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

            if (from.Container == character.Equipment.Id)
            {
                return Refuse(InventoryError.NothingToDo);
            }

            var slot = FindEquipSlot(character, Catalog[source.Item], emptyOnly: true);
            if (slot < 0)
            {
                slot = FindEquipSlot(character, Catalog[source.Item], emptyOnly: false);
            }

            return slot < 0
                ? Refuse(InventoryError.WrongSlot)
                : Move(actor, item, new SlotAddress(character.Equipment.Id, slot));
        }

        /// <summary>Takes part of a stack into the first free slot of the same backpack.</summary>
        public InventoryResult Split(Guid actor, Guid item, int amount)
        {
            var error = FindOwn(actor, item, out var character, out var from, out var source);
            if (error != InventoryError.None)
            {
                return Refuse(error);
            }

            if (amount < 1 || amount >= source.Quantity)
            {
                return Refuse(InventoryError.InvalidAmount);
            }

            var free = character.Backpack.FirstFree(character.UsableSlots);
            return free < 0
                ? Refuse(InventoryError.NoSpace)
                : Run(ItemChangeReason.Split, tx => Relocate(tx, from, new SlotAddress(character.Backpack.Id, free), amount));
        }

        /// <summary>Uses up units of an item (a bandage). The effect is the caller's.</summary>
        public InventoryResult Use(Guid actor, Guid item, int amount = 1)
        {
            var error = FindOwn(actor, item, out _, out var at, out var source);
            if (error != InventoryError.None)
            {
                return Refuse(error);
            }

            if (!Catalog[source.Item].Usable)
            {
                return Refuse(InventoryError.NotUsable);
            }

            if (amount < 1 || amount > source.Quantity)
            {
                return Refuse(InventoryError.InvalidAmount);
            }

            return Run(ItemChangeReason.Used, tx =>
            {
                tx.Use(source.Item, amount);
                tx.Set(at, amount == source.Quantity ? default : source.WithQuantity(source.Quantity - amount));
                tx.Amount = amount;
                tx.ResultItem = source.Id;
                return InventoryError.None;
            });
        }

        // ------------------------------------------------------------------ weapons and ammo (ADR 007 I5)

        /// <summary>
        /// A reload: moves up to <paramref name="rounds"/> of <paramref name="ammo"/> from the backpack into a weapon of the
        /// same character, smallest stack first. Other rounds in the weapon go back to the backpack, and if they do not fit
        /// nothing happens.
        /// </summary>
        public InventoryResult Load(Guid actor, Guid weapon, int ammo, int rounds)
        {
            var error = FindOwn(actor, weapon, out var character, out var at, out var gun);
            if (error != InventoryError.None)
            {
                return Refuse(error);
            }

            var magazine = Catalog.MagazineSize(gun);
            if (magazine == 0)
            {
                return Refuse(InventoryError.NotAWeapon);
            }

            if (!Catalog.IsItem(ammo) || !Catalog.Accepts(gun.Item, ammo))
            {
                return Refuse(InventoryError.WrongAmmo);
            }

            if (rounds < 1)
            {
                return Refuse(InventoryError.InvalidAmount);
            }

            var otherAmmo = gun.LoadedRounds > 0 && gun.LoadedAmmo != ammo;
            var loaded = otherAmmo ? 0 : gun.LoadedRounds;
            if (loaded == magazine)
            {
                return Refuse(InventoryError.MagazineFull);
            }

            rounds = Math.Min(Math.Min(rounds, magazine - loaded), character.CountInBackpack(ammo));
            if (rounds == 0)
            {
                return Refuse(InventoryError.NoAmmo);
            }

            return Run(ItemChangeReason.Loaded, tx =>
            {
                for (var left = rounds; left > 0;)
                {
                    var from = SmallestStack(character.Backpack, ammo);
                    var stack = tx[from];
                    var n = Math.Min(left, stack.Quantity);
                    tx.Set(from, n == stack.Quantity ? default : stack.WithQuantity(stack.Quantity - n));
                    tx.Relate(stack.Id, gun.Id);
                    left -= n;
                }

                tx.Set(at, gun.WithLoaded(ammo, loaded + rounds));
                tx.Amount = rounds;
                tx.ResultItem = gun.Id;

                // Last, so the old rounds can take a slot the new ones just left.
                return otherAmmo
                    ? PutUnits(tx, character, gun.LoadedAmmo, gun.LoadedRounds, gun.Id)
                    : InventoryError.None;
            });
        }

        /// <summary>Takes all rounds out of a weapon into the backpack.</summary>
        public InventoryResult Unload(Guid actor, Guid weapon)
        {
            var error = FindOwn(actor, weapon, out var character, out var at, out var gun);
            if (error != InventoryError.None)
            {
                return Refuse(error);
            }

            if (gun.LoadedRounds == 0)
            {
                return Refuse(Catalog[gun.Item].MagazineSize == 0 ? InventoryError.NotAWeapon : InventoryError.NothingToDo);
            }

            return Run(ItemChangeReason.Unloaded, tx =>
            {
                tx.Set(at, gun.WithLoaded(-1, 0));
                tx.Amount = gun.LoadedRounds;
                tx.ResultItem = gun.Id;
                return PutUnits(tx, character, gun.LoadedAmmo, gun.LoadedRounds, gun.Id);
            });
        }

        /// <summary>
        /// Fits a part to a weapon of the same character (ADR 034): the item is used up and the weapon has the part. What was in
        /// its place, and rounds the magazine no longer holds, go to the backpack; if they do not fit nothing happens.
        /// </summary>
        public InventoryResult Fit(Guid actor, Guid part, Guid weapon)
        {
            var error = FindOwn(actor, part, out var character, out var partAt, out var item);
            if (error != InventoryError.None)
            {
                return Refuse(error);
            }

            error = FindOwn(actor, weapon, out _, out var at, out var gun);
            if (error != InventoryError.None)
            {
                return Refuse(error);
            }

            var settings = Catalog[item.Item];
            if (settings.PartNumber == 0 || !Catalog.PartFits(gun.Item, item.Item))
            {
                return Refuse(InventoryError.DoesNotFit);
            }

            if (gun.Parts[settings.PartPlace] == settings.PartNumber || Catalog.ComesWith(gun.Item, item.Item))
            {
                return Refuse(InventoryError.NothingToDo);
            }

            return Run(ItemChangeReason.Fit, tx =>
            {
                tx.Set(partAt, default); // first: the old part can take its slot
                tx.Relate(item.Id, gun.Id);
                return ChangePart(tx, character, at, settings.PartPlace, settings.PartNumber);
            });
        }

        /// <summary>Takes the part in one place off a weapon: it becomes a new item in the backpack, with the surplus rounds.</summary>
        public InventoryResult Unfit(Guid actor, Guid weapon, int place)
        {
            var error = FindOwn(actor, weapon, out var character, out var at, out var gun);
            if (error != InventoryError.None)
            {
                return Refuse(error);
            }

            if (place < 0 || place >= WeaponParts.Places)
            {
                return Refuse(InventoryError.InvalidSlot);
            }

            return gun.Parts[place] == 0
                ? Refuse(InventoryError.NothingToDo)
                : Run(ItemChangeReason.Unfit, tx => ChangePart(tx, character, at, place, 0));
        }

        /// <summary>
        /// Brings a weapon's rounds up to date with the simulated magazine; the difference was fired. It can only go down:
        /// rounds come from <see cref="Load"/>. For the server, not a request.
        /// </summary>
        public InventoryResult SetLoadedRounds(Guid weapon, int rounds)
        {
            if (!TryFind(weapon, out var at, out var gun))
            {
                return Refuse(InventoryError.ItemGone);
            }

            if (rounds < 0 || rounds > gun.LoadedRounds)
            {
                return Refuse(InventoryError.InvalidAmount);
            }

            return Run(ItemChangeReason.Fired, tx =>
            {
                if (rounds < gun.LoadedRounds)
                {
                    tx.Use(gun.LoadedAmmo, gun.LoadedRounds - rounds);
                    tx.Set(at, gun.WithLoaded(gun.LoadedAmmo, rounds));
                }

                tx.Amount = gun.LoadedRounds - rounds;
                tx.ResultItem = gun.Id;
                return InventoryError.None;
            });
        }

        /// <summary>Wears an item (armor that stopped a hit), down to 0 at most. For the server, not a request.</summary>
        public InventoryResult Wear(Guid item, int amount)
        {
            if (!TryFind(item, out var at, out var worn))
            {
                return Refuse(InventoryError.ItemGone);
            }

            if (amount < 1)
            {
                return Refuse(InventoryError.InvalidAmount);
            }

            if (worn.Durability == 0)
            {
                return Refuse(InventoryError.NothingToDo);
            }

            return Run(ItemChangeReason.Worn, tx =>
            {
                tx.Amount = Math.Min(amount, worn.Durability);
                tx.ResultItem = worn.Id;
                tx.Set(at, worn.WithDurability(worn.Durability - tx.Amount));
                return InventoryError.None;
            });
        }

        // ------------------------------------------------------------------ server events

        /// <summary>Puts exactly these new items in a world container, all or none. Loot rolls go through <see cref="Refill"/>.</summary>
        public InventoryResult Spawn(int container, IReadOnlyList<ItemSpec> items)
        {
            var target = FindContainer(container);
            if (target == null || target.Owner.Kind != OwnerKind.World)
            {
                return Refuse(InventoryError.UnknownContainer);
            }

            return Run(ItemChangeReason.LootSpawn, tx =>
            {
                foreach (var spec in items)
                {
                    var error = Create(tx, spec, () => new SlotAddress(target.Id, tx.FreeSlot(target, target.SlotCount)));
                    if (error != InventoryError.None)
                    {
                        return error;
                    }
                }

                return InventoryError.None;
            });
        }

        /// <summary>
        /// A loot spot's refill: puts rolled loot in a world container. Equal stacks are joined first. What then finds no
        /// slot is left out and never existed, so a rich roll fills a small crate instead of being refused.
        /// <see cref="InventoryResult.Amount"/> tells how many units came in. Invalid items still refuse the whole refill.
        /// </summary>
        public InventoryResult Refill(int container, IReadOnlyList<ItemSpec> loot)
        {
            var target = FindContainer(container);
            if (target == null || target.Owner.Kind != OwnerKind.World)
            {
                return Refuse(InventoryError.UnknownContainer);
            }

            return Run(ItemChangeReason.LootSpawn, tx =>
            {
                foreach (var spec in loot)
                {
                    if (!IsValid(spec))
                    {
                        return InventoryError.InvalidAmount;
                    }

                    var left = spec.Quantity - TopUp(tx, target, spec.Item, spec.Quantity);
                    if (left > 0)
                    {
                        // NoSpace only means that the rest is left out.
                        Create(tx, new ItemSpec(spec.Item, left, spec.LoadedRounds, spec.Durability),
                            () => new SlotAddress(target.Id, tx.FreeSlot(target, target.SlotCount)));
                    }
                }

                return InventoryError.None;
            });
        }

        /// <summary>
        /// Gives a character new items: worn when they fit an empty slot, else in the backpack. What finds no slot is left out,
        /// and the weight does not matter: somebody who packed for a new life in the menu still gets a weapon.
        /// </summary>
        public InventoryResult GiveKit(Guid character, IReadOnlyList<ItemSpec> items)
        {
            var target = FindCharacter(character);
            if (target == null)
            {
                return Refuse(InventoryError.UnknownCharacter);
            }

            return Run(ItemChangeReason.StarterKit, tx =>
            {
                tx.IgnoreWeight = true;
                foreach (var spec in items)
                {
                    var error = Create(tx, spec, () =>
                    {
                        var slot = FindEquipSlot(target, Catalog[spec.Item], emptyOnly: true);
                        return slot >= 0
                            ? new SlotAddress(target.Equipment.Id, slot)
                            : new SlotAddress(target.Backpack.Id, target.Backpack.FirstFree(target.UsableSlots));
                    });
                    if (error != InventoryError.None && error != InventoryError.NoSpace)
                    {
                        return error;
                    }
                }

                return InventoryError.None;
            });
        }

        /// <summary>
        /// Death: everything the character carries moves to a new body, equipment in the first
        /// <see cref="CarryRules.EquipSlotCount"/> slots and the backpack after it. Bring the weapons' rounds up to date
        /// first. <paramref name="body"/> is null when refused.
        /// </summary>
        public InventoryResult MoveToBody(Guid character, out ItemContainer body)
        {
            body = null;
            var dead = FindCharacter(character);
            if (dead == null)
            {
                return Refuse(InventoryError.UnknownCharacter);
            }

            var target = AddContainer(ContainerKind.Body, ItemOwner.World, dead.Equipment.SlotCount + dead.Backpack.SlotCount);
            try
            {
                var result = Run(ItemChangeReason.Death, tx =>
                {
                    MoveAll(tx, dead.Equipment, target, 0);
                    MoveAll(tx, dead.Backpack, target, dead.Equipment.SlotCount);
                    tx.ResultItem = Guid.Empty;
                    return InventoryError.None;
                });
                body = result.Ok ? target : null;
                return result;
            }
            finally
            {
                if (body == null)
                {
                    _containers.Remove(target.Id);
                }
            }
        }

        /// <summary>Removes an item from the world for good (ground loot that lay too long).</summary>
        public InventoryResult Expire(Guid item)
        {
            if (!TryFind(item, out var at, out _))
            {
                return Refuse(InventoryError.ItemGone);
            }

            return ContainerAt(at).Owner.Kind != OwnerKind.World
                ? Refuse(InventoryError.NotYours)
                : Run(ItemChangeReason.Expired, tx =>
                {
                    Destroy(tx, at);
                    return InventoryError.None;
                });
        }

        // ------------------------------------------------------------------ steps inside a transaction

        private bool MayUse(Guid actor, ItemContainer container) =>
            container.Owner.Kind == OwnerKind.World || container.Owner.IsCharacter(actor) ||
            container == FindCharacter(actor)?.Stash?.Items;

        private static int UsableSlots(CharacterInventory character, ItemContainer container) =>
            container == character.Backpack ? character.UsableSlots
            : container == character.Stash?.Items ? character.Stash.UsableSlots
            : container.SlotCount;

        private InventoryError FindOwn(Guid actor, Guid item, out CharacterInventory character, out SlotAddress at,
            out ItemInstance value)
        {
            at = default;
            value = default;
            character = FindCharacter(actor);
            if (character == null)
            {
                return InventoryError.UnknownCharacter;
            }

            if (!TryFind(item, out at, out value))
            {
                return InventoryError.ItemGone;
            }

            return ContainerAt(at).Owner.IsCharacter(actor) ? InventoryError.None : InventoryError.NotYours;
        }

        private static int FindEquipSlot(CharacterInventory character, ItemSettings item, bool emptyOnly)
        {
            for (var slot = 0; slot < CarryRules.EquipSlotCount; slot++)
            {
                if (CarryRules.Fits(item, (EquipSlot)slot) && (!emptyOnly || character.Equipment[slot].IsEmpty))
                {
                    return slot;
                }
            }

            return -1;
        }

        private static SlotAddress SmallestStack(ItemContainer container, int item)
        {
            var best = -1;
            for (var slot = 0; slot < container.SlotCount; slot++)
            {
                if (!container[slot].IsEmpty && container[slot].Item == item &&
                    (best < 0 || container[slot].Quantity < container[best].Quantity))
                {
                    best = slot;
                }
            }

            return new SlotAddress(container.Id, best);
        }

        /// <summary>To an empty slot: all of it keeps its id, a part gets a new one.</summary>
        private static InventoryError Relocate(InventoryTransaction tx, SlotAddress from, SlotAddress to, int amount)
        {
            var source = tx[from];
            tx.Amount += amount;
            if (amount == source.Quantity)
            {
                tx.Set(to, source);
                tx.Set(from, default);
                tx.ResultItem = source.Id;
                return InventoryError.None;
            }

            var part = new ItemInstance(tx.Mint(), source.Item, amount);
            tx.Set(to, part);
            tx.Set(from, source.WithQuantity(source.Quantity - amount));
            tx.Relate(part.Id, source.Id);
            tx.Relate(source.Id, part.Id);
            tx.ResultItem = part.Id;
            return InventoryError.None;
        }

        /// <summary>Onto a stack of the same kind with room for it.</summary>
        private static InventoryError Merge(InventoryTransaction tx, SlotAddress from, SlotAddress to, int amount)
        {
            var source = tx[from];
            var target = tx[to];
            tx.Set(to, target.WithQuantity(target.Quantity + amount));
            tx.Set(from, amount == source.Quantity ? default : source.WithQuantity(source.Quantity - amount));
            tx.Relate(target.Id, source.Id);
            tx.Relate(source.Id, target.Id);
            tx.Amount += amount;
            tx.ResultItem = target.Id;
            return InventoryError.None;
        }

        /// <summary>Into a container: onto stacks of its kind, then a free slot. Takes what fits, at least one unit.</summary>
        private InventoryError Store(InventoryTransaction tx, SlotAddress from, ItemContainer target, int usable, int amount)
        {
            var item = tx[from].Item;
            var maxStack = Catalog[item].MaxStack;
            var left = amount;
            for (var slot = 0; slot < usable && left > 0 && maxStack > 1; slot++)
            {
                var there = target[slot];
                if (!there.IsEmpty && there.Item == item && there.Quantity < maxStack)
                {
                    var n = Math.Min(left, maxStack - there.Quantity);
                    Merge(tx, from, new SlotAddress(target.Id, slot), n);
                    left -= n;
                }
            }

            var free = left > 0 ? target.FirstFree(usable) : -1;
            if (free >= 0)
            {
                Relocate(tx, from, new SlotAddress(target.Id, free), left);
            }

            return tx.Amount > 0 ? InventoryError.None : InventoryError.NoSpace;
        }

        /// <summary>Units that already exist (rounds from a weapon) into the backpack: all of them or an error.</summary>
        private InventoryError PutUnits(InventoryTransaction tx, CharacterInventory character, int item, int units, Guid related)
        {
            var maxStack = Catalog[item].MaxStack;
            var backpack = character.Backpack;
            var usable = character.UsableSlots;
            for (var slot = 0; slot < usable && units > 0; slot++)
            {
                var there = backpack[slot];
                if (!there.IsEmpty && there.Item == item && there.Quantity < maxStack)
                {
                    var n = Math.Min(units, maxStack - there.Quantity);
                    tx.Set(new SlotAddress(backpack.Id, slot), there.WithQuantity(there.Quantity + n));
                    tx.Relate(there.Id, related);
                    units -= n;
                }
            }

            while (units > 0)
            {
                var free = backpack.FirstFree(usable);
                if (free < 0)
                {
                    return InventoryError.NoSpace;
                }

                var stack = new ItemInstance(tx.Mint(), item, Math.Min(units, maxStack));
                tx.Set(new SlotAddress(backpack.Id, free), stack);
                tx.Relate(stack.Id, related);
                units -= stack.Quantity;
            }

            return InventoryError.None;
        }

        /// <summary>Another part, or none, in one place. The part that was there and the surplus rounds go to the backpack.</summary>
        private InventoryError ChangePart(InventoryTransaction tx, CharacterInventory character, SlotAddress at, int place, int number)
        {
            var gun = tx[at];
            var parts = gun.Parts.With(place, number);
            var surplus = Math.Max(0, gun.LoadedRounds - Catalog.MagazineSize(gun.Item, parts));
            tx.Set(at, gun.WithParts(parts).WithLoaded(gun.LoadedAmmo, gun.LoadedRounds - surplus));
            tx.Amount = 1;
            tx.ResultItem = gun.Id;
            var error = gun.Parts[place] != 0
                ? PutUnits(tx, character, Catalog.PartItem(gun.Parts[place]), 1, gun.Id)
                : InventoryError.None;
            return error == InventoryError.None && surplus > 0
                ? PutUnits(tx, character, gun.LoadedAmmo, surplus, gun.Id)
                : error;
        }

        private bool IsValid(in ItemSpec spec) =>
            Catalog.IsItem(spec.Item) && spec.Quantity >= 1 && spec.LoadedRounds >= 0 &&
            spec.LoadedRounds <= Catalog[spec.Item].MagazineSize && spec.Durability <= Catalog[spec.Item].MaxDurability;

        /// <summary>New units onto stacks of their kind that have room; returns how many. Not on the ground: those lie apart.</summary>
        private int TopUp(InventoryTransaction tx, ItemContainer container, int item, int units)
        {
            var maxStack = Catalog[item].MaxStack;
            var left = units;
            for (var slot = 0; container != Ground && slot < container.SlotCount && left > 0; slot++)
            {
                var there = container[slot];
                if (!there.IsEmpty && there.Item == item && there.Quantity < maxStack)
                {
                    var n = Math.Min(left, maxStack - there.Quantity);
                    tx.Create(item, n);
                    tx.Set(new SlotAddress(container.Id, slot), there.WithQuantity(there.Quantity + n));
                    tx.Amount += n;
                    left -= n;
                }
            }

            return units - left;
        }

        /// <summary>New items; <paramref name="nextSlot"/> gives a free slot for each stack (slot -1 = none left).</summary>
        private InventoryError Create(InventoryTransaction tx, ItemSpec spec, Func<SlotAddress> nextSlot)
        {
            if (!IsValid(spec))
            {
                return InventoryError.InvalidAmount;
            }

            var settings = Catalog[spec.Item];
            var ammo = Catalog.DefaultAmmo(spec.Item);
            for (var left = spec.Quantity; left > 0;)
            {
                var at = nextSlot();
                if (at.Slot < 0)
                {
                    return InventoryError.NoSpace;
                }

                var item = new ItemInstance(tx.Mint(), spec.Item, Math.Min(left, settings.MaxStack),
                    spec.Durability < 0 ? settings.MaxDurability : spec.Durability, ammo, spec.LoadedRounds);
                tx.Create(item.Item, item.Quantity);
                if (item.LoadedRounds > 0)
                {
                    tx.Create(ammo, item.LoadedRounds);
                }

                tx.Set(at, item);
                tx.Amount += item.Quantity;
                left -= item.Quantity;
            }

            return InventoryError.None;
        }

        private void Destroy(InventoryTransaction tx, SlotAddress at)
        {
            var item = tx[at];
            if (item.IsEmpty)
            {
                return;
            }

            tx.Use(item.Item, item.Quantity);
            if (item.LoadedRounds > 0)
            {
                tx.Use(item.LoadedAmmo, item.LoadedRounds);
            }

            for (var place = 0; place < WeaponParts.Places; place++)
            {
                if (item.Parts[place] != 0)
                {
                    tx.Use(Catalog.PartItem(item.Parts[place]), 1);
                }
            }

            tx.Set(at, default);
            tx.Amount += item.Quantity;
        }

        private static void MoveAll(InventoryTransaction tx, ItemContainer from, ItemContainer to, int firstSlot)
        {
            for (var slot = 0; slot < from.SlotCount; slot++)
            {
                if (!from[slot].IsEmpty)
                {
                    Relocate(tx, new SlotAddress(from.Id, slot), new SlotAddress(to.Id, firstSlot + slot), from[slot].Quantity);
                }
            }
        }
    }
}
