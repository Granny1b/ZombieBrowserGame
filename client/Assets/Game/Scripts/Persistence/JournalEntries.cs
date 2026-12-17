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
                var item = catalog.IndexOf(dto.definitionId);
                var ammo = dto.loadedRounds > 0 ? catalog.IndexOf(dto.loadedAmmoId) : -1;
                if (item < 0 || (dto.loadedRounds > 0 && ammo < 0))
                {
                    problem = $"this build has no '{(item < 0 ? dto.definitionId : dto.loadedAmmoId)}'";
                    return false;
                }

                var equipped = dto.container == ItemContainers.Equipment;
                if (!Guid.TryParse(dto.itemId, out var id) || id == Guid.Empty || dto.quantity < 1 || dto.slot < 0 ||
                    (equipped ? dto.slot >= CarryRules.EquipSlotCount : dto.container != ItemContainers.Backpack))
                {
                    problem = $"item {dto.itemId} ({dto.definitionId}) in {dto.container}[{dto.slot}] makes no sense";
                    return false;
                }

                into.Add(new StoredItem(equipped, dto.slot,
                    new ItemInstance(id, item, dto.quantity, dto.durability, ammo, dto.loadedRounds)));
            }

            return true;
        }

        public static string IdOf(Guid id) => id.ToString("D");

        private static ItemStateDto StateOf(in ItemInstance item, SlotAddress at, ItemOwner owner, InventoryWorld world)
        {
            if (item.IsEmpty)
            {
                return new ItemStateDto
                {
                    owner = ItemOwners.None, ownerId = string.Empty, container = string.Empty, loadedAmmoId = string.Empty,
                };
            }

            var isCharacter = owner.Kind == OwnerKind.Character;
            if (!isCharacter && owner.Kind != OwnerKind.World)
            {
                throw new ArgumentException($"No journal entry for an item of {owner}.", nameof(owner));
            }

            return new ItemStateDto
            {
                owner = isCharacter ? ItemOwners.Character : ItemOwners.World,
                ownerId = isCharacter ? IdOf(owner.Id) : string.Empty,
                container = !isCharacter ? string.Empty
                    : world.FindContainer(at.Container).Kind == ContainerKind.Equipment ? ItemContainers.Equipment
                    : ItemContainers.Backpack,
                slot = isCharacter ? at.Slot : 0,
                quantity = item.Quantity,
                durability = item.Durability,
                loadedAmmoId = item.LoadedRounds > 0 ? world.Catalog[item.LoadedAmmo].Id : string.Empty,
                loadedRounds = item.LoadedRounds,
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
            _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "No text for this reason."),
        };
    }
}
