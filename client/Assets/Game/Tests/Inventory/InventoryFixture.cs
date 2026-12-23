using System;
using System.Collections.Generic;
using System.Linq;
using Game.Inventory.Server;
using NUnit.Framework;

namespace Game.Inventory.Tests
{
    /// <summary>Predictable ids: 1, 2, 3, ...</summary>
    internal sealed class CountingIds : IItemIdSource
    {
        private int _last;

        public Guid Next() => Of(++_last);

        public static Guid Of(int n) => new Guid(n, 0, 0, new byte[8]);
    }

    /// <summary>
    /// Rebuilds the world from the journal alone, as Phase 5 storage would (ADR 007 V3), and keeps its own books from it.
    /// </summary>
    internal sealed class MirrorJournal : IItemJournal
    {
        public readonly List<ItemChange> All = new List<ItemChange>();
        public readonly Dictionary<Guid, (SlotAddress At, ItemInstance Item)> Items =
            new Dictionary<Guid, (SlotAddress, ItemInstance)>();

        /// <summary>Units per item type that should exist, counted from the changes only.</summary>
        public readonly Dictionary<int, long> Units = new Dictionary<int, long>();

        public bool Fails;

        public void Append(IReadOnlyList<ItemChange> changes)
        {
            if (Fails)
            {
                throw new InvalidOperationException("The journal is full.");
            }

            CountUnits(changes);
            foreach (var change in changes)
            {
                Assert.That(change.Sequence, Is.EqualTo(All.Count + 1), "sequence without gaps");
                if (change.Created)
                {
                    Assert.That(Items.ContainsKey(change.ItemId), Is.False, "created twice");
                }
                else
                {
                    Assert.That(Items[change.ItemId], Is.EqualTo((change.From, change.Before)), "before matches the last after");
                }

                if (change.Destroyed)
                {
                    Items.Remove(change.ItemId);
                }
                else
                {
                    Items[change.ItemId] = (change.To, change.After);
                }

                All.Add(change);
            }
        }

        /// <summary>Only a spawn or kit may add units and only firing, using or expiring may remove them.</summary>
        private void CountUnits(IReadOnlyList<ItemChange> changes)
        {
            var delta = new Dictionary<int, long>();
            foreach (var change in changes)
            {
                Assert.That(change.Reason, Is.EqualTo(changes[0].Reason));
                Count(delta, change.Before, -1);
                Count(delta, change.After, 1);
            }

            foreach (var pair in delta)
            {
                switch (changes[0].Reason)
                {
                    case ItemChangeReason.LootSpawn:
                    case ItemChangeReason.StarterKit:
                        Assert.That(pair.Value, Is.GreaterThanOrEqualTo(0));
                        break;
                    case ItemChangeReason.Fired:
                    case ItemChangeReason.Used:
                    case ItemChangeReason.Expired:
                        Assert.That(pair.Value, Is.LessThanOrEqualTo(0));
                        break;
                    default:
                        Assert.That(pair.Value, Is.Zero, $"{changes[0].Reason} changed the amount of item {pair.Key}");
                        break;
                }

                Units.TryGetValue(pair.Key, out var sum);
                Units[pair.Key] = sum + pair.Value;
            }
        }

        private static void Count(Dictionary<int, long> units, in ItemInstance item, int sign)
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

            for (var place = 0; place < WeaponParts.Places; place++)
            {
                if (item.Parts[place] != 0)
                {
                    var number = item.Parts[place];
                    var part = Array.FindIndex(Fixture.Items(), i => i.PartNumber == number);
                    units.TryGetValue(part, out sum);
                    units[part] = sum + sign;
                }
            }
        }
    }

    /// <summary>A small catalog with every kind of item, and helpers to build worlds and compare them.</summary>
    internal static class Fixture
    {
        public const int BaseSlots = 4;
        public const int BaseGrams = 10000;

        public static readonly CarrySettings Carry = new CarrySettings(BaseSlots, BaseGrams);
        public static readonly Guid Alice = CountingIds.Of(1000001);
        public static readonly Guid Bob = CountingIds.Of(1000002);

        public static ItemSettings[] Items() => new[]
        {
            new ItemSettings { Id = "ammo.556", Category = ItemCategory.Ammo, MaxStack = 60, WeightGrams = 12 },
            new ItemSettings { Id = "ammo.556_ap", Category = ItemCategory.Ammo, MaxStack = 60, WeightGrams = 13 },
            new ItemSettings { Id = "ammo.9mm", Category = ItemCategory.Ammo, MaxStack = 50, WeightGrams = 8 },
            new ItemSettings
            {
                Id = "weapon.ar", Category = ItemCategory.Weapon, WeightGrams = 3200, EquipSlots = EquipSlotFlags.LongGun,
                MagazineSize = 30, AmmoIds = new[] { "ammo.556", "ammo.556_ap" },
            },
            new ItemSettings
            {
                Id = "weapon.pistol", Category = ItemCategory.Weapon, WeightGrams = 900, EquipSlots = EquipSlotFlags.Sidearm,
                MagazineSize = 15, AmmoIds = new[] { "ammo.9mm" },
            },
            new ItemSettings
            {
                Id = "weapon.axe", Category = ItemCategory.Weapon, WeightGrams = 2500, EquipSlots = EquipSlotFlags.Melee,
            },
            new ItemSettings
            {
                Id = "armor.vest", Category = ItemCategory.Armor, WeightGrams = 4000, EquipSlots = EquipSlotFlags.Armor,
                MaxDurability = 100, ArmorPermille = 250,
            },
            new ItemSettings
            {
                Id = "backpack.small", Category = ItemCategory.Backpack, WeightGrams = 500,
                EquipSlots = EquipSlotFlags.Backpack, ExtraSlots = 2, ExtraCarryGrams = 3000,
            },
            new ItemSettings
            {
                Id = "backpack.large", Category = ItemCategory.Backpack, WeightGrams = 1500,
                EquipSlots = EquipSlotFlags.Backpack, ExtraSlots = 8, ExtraCarryGrams = 12000,
            },
            new ItemSettings { Id = "med.bandage", Category = ItemCategory.Medical, MaxStack = 5, WeightGrams = 50, Usable = true },
            new ItemSettings { Id = "misc.anvil", WeightGrams = 9000 },
            Part("attachment.scope", 1, 0, 0, "weapon.ar", "weapon.pistol"),
            Part("attachment.red_dot", 2, 0, 0, "weapon.ar", "weapon.pistol"),
            Part("attachment.silencer", 3, 1, 0, "weapon.pistol"),
            Part("attachment.magazine_large", 4, 3, 10, "weapon.ar"),
        };

        private static ItemSettings Part(string id, int number, int place, int rounds, params string[] weapons) => new ItemSettings
        {
            Id = id, Category = ItemCategory.Attachment, WeightGrams = 300, PartNumber = number, PartPlace = place,
            PartRounds = rounds, PartWeaponIds = weapons,
        };

        public static readonly ItemCatalog Catalog = new ItemCatalog(Items());

        public static int Item(string id)
        {
            var index = Catalog.IndexOf(id);
            Assert.That(index, Is.GreaterThanOrEqualTo(0), id);
            return index;
        }

        public static InventoryWorld World(out MirrorJournal journal)
        {
            journal = new MirrorJournal();
            return new InventoryWorld(Catalog, Carry, journal, new CountingIds());
        }

        /// <summary>A new item in a container (the ground by default).</summary>
        public static Guid Put(this InventoryWorld world, string id, int amount = 1, int loaded = 0, ItemContainer into = null)
        {
            var result = world.Spawn((into ?? world.Ground).Id, new[] { new ItemSpec(Item(id), amount, loaded) });
            Assert.That(result.Error, Is.EqualTo(InventoryError.None));
            Assert.That(result.Changes, Has.Count.EqualTo(1), "more than one stack");
            return result.Changes[0].ItemId;
        }

        /// <summary>A new item in the character's backpack, not worn.</summary>
        public static Guid Give(this InventoryWorld world, Guid character, string id, int amount = 1, int loaded = 0)
        {
            var item = world.Put(id, amount, loaded);
            var backpack = world.FindCharacter(character).Backpack;
            var slot = backpack.FirstFree(world.FindCharacter(character).UsableSlots);
            Assert.That(slot, Is.GreaterThanOrEqualTo(0), "backpack full");
            Assert.That(world.Move(character, item, new SlotAddress(backpack.Id, slot)).Error, Is.EqualTo(InventoryError.None));
            return item;
        }

        public static ItemInstance Find(this InventoryWorld world, Guid item)
        {
            Assert.That(world.TryFind(item, out _, out var value), Is.True, $"{item} is gone");
            return value;
        }

        public static SlotAddress PlaceOf(this InventoryWorld world, Guid item)
        {
            Assert.That(world.TryFind(item, out var at, out _), Is.True, $"{item} is gone");
            return at;
        }

        public static SlotAddress Slot(this ItemContainer container, int slot) => new SlotAddress(container.Id, slot);

        public static SlotAddress Slot(this ItemContainer container, EquipSlot slot) => container.Slot((int)slot);

        /// <summary>Every slot of every container, for "nothing changed" checks.</summary>
        public static List<(long, ItemInstance)> Snapshot(InventoryWorld world) =>
            world.Containers.SelectMany(c => Enumerable.Range(0, c.SlotCount).Select(s => ((long)c.Id << 32 | (uint)s, c[s])))
                .Append((world.Sequence, default)).ToList();

        /// <summary>
        /// The whole contract: the world's own check, a count done here without its index or books, and the journal's
        /// mirror.
        /// </summary>
        /// <param name="overweight">What a character above its limit may carry: the starter kit does not ask for weight.</param>
        public static void AssertSound(InventoryWorld world, MirrorJournal journal, Dictionary<Guid, long> overweight = null)
        {
            var problems = world.FindProblems();
            if (problems.Count > 0)
            {
                Assert.Fail(string.Join("\n", problems));
            }

            if (world.InternalErrors != 0)
            {
                Assert.Fail("The safety net caught a bug.");
            }

            var present = new Dictionary<Guid, (SlotAddress, ItemInstance)>();
            var units = new long[world.Catalog.Count];
            foreach (var container in world.Containers)
            {
                for (var slot = 0; slot < container.SlotCount; slot++)
                {
                    var item = container[slot];
                    if (item.IsEmpty)
                    {
                        continue;
                    }

                    if (present.ContainsKey(item.Id))
                    {
                        Assert.Fail($"{item.Id} exists twice.");
                    }

                    present.Add(item.Id, (container.Slot(slot), item));
                    units[item.Item] += item.Quantity;
                    if (item.LoadedRounds > 0)
                    {
                        units[item.LoadedAmmo] += item.LoadedRounds;
                    }

                    for (var place = 0; place < WeaponParts.Places; place++)
                    {
                        if (item.Parts[place] != 0)
                        {
                            units[world.Catalog.PartItem(item.Parts[place])]++;
                        }
                    }
                }
            }

            if (present.Count != journal.Items.Count)
            {
                Assert.Fail($"{present.Count} items in the world, {journal.Items.Count} according to the journal.");
            }

            foreach (var pair in journal.Items)
            {
                if (!present.TryGetValue(pair.Key, out var there) || !there.Equals(pair.Value))
                {
                    Assert.Fail($"The journal has {pair.Value} but the world {there}.");
                }
            }

            foreach (var character in world.Characters)
            {
                if (character.CarriedGrams > character.LimitGrams &&
                    !(overweight != null && overweight.TryGetValue(character.Id, out var allowed) && character.CarriedGrams <= allowed))
                {
                    Assert.Fail($"{character.Id} carries {character.CarriedGrams} g of {character.LimitGrams} g.");
                }
            }

            for (var item = 0; item < units.Length; item++)
            {
                journal.Units.TryGetValue(item, out var expected);
                if (units[item] != expected)
                {
                    Assert.Fail($"{world.Catalog[item].Id}: {units[item]} present, {expected} according to the journal.");
                }
            }
        }
    }
}
