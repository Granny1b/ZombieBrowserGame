using System;
using System.Collections.Generic;
using Game.Contracts.Characters;
using Game.Contracts.GameServer;
using Game.Contracts.Items;
using Game.Inventory;
using Game.Inventory.Server;

namespace Game.Persistence
{
    /// <summary>Between the game's own item types and the contract's.</summary>
    public static class JournalEntries
    {
        /// <summary>
        /// The entry for one change. Null when nothing happened in the contract's terms: the API does not know where in the
        /// world something lies, so from one world place to another is no change.
        /// </summary>
        public static JournalEntryDto Of(in ItemChange change, InventoryWorld world)
        {
            if (change.FromOwner.Kind == OwnerKind.World && change.ToOwner.Kind == OwnerKind.World &&
                !change.Created && !change.Destroyed && change.Before.Equals(change.After))
            {
                return null;
            }

            var item = change.Created ? change.After.Item : change.Before.Item;
            return new JournalEntryDto
            {
                kind = JournalKinds.Item,
                characterId = string.Empty,
                item = new ItemChangeDto
                {
                    itemId = IdOf(change.ItemId),
                    definitionId = world.Catalog[item].Id,
                    reason = ReasonOf(change.Reason),
                    relatedId = change.Related == Guid.Empty ? string.Empty : IdOf(change.Related),
                    before = StateOf(change.Before, change.From, change.FromOwner, world),
                    after = StateOf(change.After, change.To, change.ToOwner, world),
                },
            };
        }

        public static JournalEntryDto State(Guid character, CharacterStateDto state) =>
            new JournalEntryDto { kind = JournalKinds.State, characterId = IdOf(character), state = state };

        public static JournalEntryDto Died(Guid character) =>
            new JournalEntryDto { kind = JournalKinds.Died, characterId = IdOf(character) };

        public static JournalEntryDto Left(Guid character) =>
            new JournalEntryDto { kind = JournalKinds.Left, characterId = IdOf(character) };

        /// <summary>Only for an API that lists the kind (<see cref="SaveLink.KnowsKind"/>).</summary>
        public static JournalEntryDto Mission(Guid character, MissionProgressDto progress) =>
            new JournalEntryDto { kind = JournalKinds.Mission, characterId = IdOf(character), mission = progress };

        /// <summary>
        /// The items of a redeemed ticket, for <see cref="InventoryWorld.LoadCharacter"/>. False, with the reason, when this
        /// build does not know one of them or the answer makes no sense.
        /// </summary>
        public static bool TryRead(IReadOnlyList<ItemDto> items, ItemCatalog catalog, List<StoredItem> into, out string problem)
        {
            into.Clear();
            problem = null;
            for (var i = 0; items != null && i < items.Count; i++)
            {
                var dto = items[i];
                if (!IsKnown(dto, catalog, out problem))
                {
                    return false;
                }

                var equipped = dto.container == ItemContainers.Equipment;
                if (!TryRead(dto, catalog, out var item) || dto.slot < 0 ||
                    (equipped ? dto.slot >= CarryRules.EquipSlotCount : dto.container != ItemContainers.Backpack))
                {
                    problem = $"item {dto.itemId} ({dto.definitionId}) in {dto.container}[{dto.slot}] makes no sense";
                    return false;
                }

                into.Add(new StoredItem(equipped, dto.slot, item));
            }

            return true;
        }

        /// <summary>
        /// The stash of a redeemed ticket, for <see cref="InventoryWorld.LoadStash"/>. What this build cannot read is held
        /// back (ADR 020 Z3): the stash never keeps anybody out.
        /// </summary>
        public static void ReadStash(IReadOnlyList<ItemDto> items, ItemCatalog catalog, List<StoredItem> into, List<HeldBackItem> heldBack)
        {
            into.Clear();
            heldBack.Clear();
            for (var i = 0; items != null && i < items.Count; i++)
            {
                var dto = items[i];
                if (!IsKnown(dto, catalog, out var problem))
                {
                    heldBack.Add(new HeldBackItem(dto.slot, HeldBackReason.UnknownItem, $"item {dto.itemId}: {problem}"));
                }
                else if (!TryRead(dto, catalog, out var item))
                {
                    heldBack.Add(new HeldBackItem(dto.slot, HeldBackReason.Wrong, $"item {dto.itemId} ({dto.definitionId}) makes no sense"));
                }
                else
                {
                    into.Add(new StoredItem(false, dto.slot, item));
                }
            }
        }

        private static bool IsKnown(ItemDto dto, ItemCatalog catalog, out string problem)
        {
            var unknown = catalog.IndexOf(dto.definitionId) < 0 ? dto.definitionId
                : dto.loadedRounds > 0 && catalog.IndexOf(dto.loadedAmmoId) < 0 ? dto.loadedAmmoId
                : Array.Find(PartsOf(dto), id => catalog.IndexOf(id) < 0 || catalog[catalog.IndexOf(id)].PartNumber == 0);
            problem = unknown != null ? $"this build has no '{unknown}'" : null;
            return unknown == null;
        }

        private static bool TryRead(ItemDto dto, ItemCatalog catalog, out ItemInstance item)
        {
            item = default;
            if (!Guid.TryParse(dto.itemId, out var id) || id == Guid.Empty || dto.quantity < 1)
            {
                return false;
            }

            var ids = PartsOf(dto);
            if (ids.Length > WeaponParts.Places || ids.Length > 0 && dto.quantity > 1)
            {
                return false; // more than there are places, or a stack of weapons
            }

            // The content may have moved a part to a place that another one has. It waits in a free place, where it does not
            // belong, and InventoryWorld.Repair takes it off: no reason to keep a player out.
            var parts = default(WeaponParts);
            var clashing = new List<int>();
            foreach (var part in ids)
            {
                var settings = catalog[catalog.IndexOf(part)];
                if (parts[settings.PartPlace] != 0)
                {
                    clashing.Add(settings.PartNumber);
                }
                else
                {
                    parts = parts.With(settings.PartPlace, settings.PartNumber);
                }
            }

            foreach (var number in clashing)
            {
                var place = 0;
                while (parts[place] != 0)
                {
                    place++;
                }

                parts = parts.With(place, number);
            }

            item = new ItemInstance(id, catalog.IndexOf(dto.definitionId), dto.quantity, dto.durability,
                dto.loadedRounds > 0 ? catalog.IndexOf(dto.loadedAmmoId) : -1, dto.loadedRounds).WithParts(parts);
            return true;
        }

        /// <summary>The ids of the parts on a stored weapon (ADR 034). An API from before the parts sends null.</summary>
        private static string[] PartsOf(ItemDto dto) =>
            string.IsNullOrEmpty(dto.attachments) ? Array.Empty<string>() : dto.attachments.Split(',');

        /// <summary>The contract's text for the parts on a weapon: their ids in the order of the places, empty for none.</summary>
        private static string TextOf(WeaponParts parts, ItemCatalog catalog)
        {
            if (parts.IsEmpty)
            {
                return string.Empty;
            }

            var ids = new List<string>();
            for (var place = 0; place < WeaponParts.Places; place++)
            {
                if (parts[place] != 0)
                {
                    ids.Add(catalog[catalog.PartItem(parts[place])].Id);
                }
            }

            return string.Join(",", ids);
        }

        public static string IdOf(Guid id) => id.ToString("D");

        private static ItemStateDto StateOf(in ItemInstance item, SlotAddress at, ItemOwner owner, InventoryWorld world)
        {
            if (item.IsEmpty)
            {
                return new ItemStateDto
                {
                    owner = ItemOwners.None, ownerId = string.Empty, container = string.Empty, loadedAmmoId = string.Empty,
                    attachments = string.Empty,
                };
            }

            var isCharacter = owner.Kind == OwnerKind.Character;
            var isWorld = owner.Kind == OwnerKind.World;
            return new ItemStateDto
            {
                owner = isCharacter ? ItemOwners.Character : isWorld ? ItemOwners.World : ItemOwners.Stash,
                ownerId = isWorld ? string.Empty : IdOf(owner.Id),
                container = !isCharacter ? string.Empty
                    : world.FindContainer(at.Container).Kind == ContainerKind.Equipment ? ItemContainers.Equipment
                    : ItemContainers.Backpack,
                slot = isWorld ? 0 : at.Slot,
                quantity = item.Quantity,
                durability = item.Durability,
                loadedAmmoId = item.LoadedRounds > 0 ? world.Catalog[item.LoadedAmmo].Id : string.Empty,
                loadedRounds = item.LoadedRounds,
                attachments = TextOf(item.Parts, world.Catalog),
            };
        }

        private static string ReasonOf(ItemChangeReason reason) => reason switch
        {
            ItemChangeReason.LootSpawn => ItemReasons.LootSpawn,
            ItemChangeReason.StarterKit => ItemReasons.StarterKit,
            ItemChangeReason.Pickup => ItemReasons.Pickup,
            ItemChangeReason.Drop => ItemReasons.Drop,
            ItemChangeReason.Move => ItemReasons.Move,
            ItemChangeReason.Split => ItemReasons.Split,
            ItemChangeReason.Loaded => ItemReasons.Loaded,
            ItemChangeReason.Unloaded => ItemReasons.Unloaded,
            ItemChangeReason.Fired => ItemReasons.Fired,
            ItemChangeReason.Used => ItemReasons.Used,
            ItemChangeReason.Worn => ItemReasons.Worn,
            ItemChangeReason.Death => ItemReasons.Death,
            ItemChangeReason.Expired => ItemReasons.Expired,
            ItemChangeReason.Trade => ItemReasons.Trade,
            ItemChangeReason.Fit => ItemReasons.Fit,
            ItemChangeReason.Unfit => ItemReasons.Unfit,
            _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "No text for this reason."),
        };
    }
}
