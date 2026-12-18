using System.Collections.Generic;
using System.Globalization;
using Game.Inventory;
using Game.Net;

namespace Game.UI
{
    /// <summary>The parts of the inventory screen.</summary>
    public enum ItemArea : byte
    {
        None = 0,

        /// <summary>What lies on the ground in reach. Has no slots.</summary>
        Ground,

        /// <summary>The open body or crate, or the open stash.</summary>
        Open,
        Equipment,
        Backpack,
    }

    /// <summary>A place on the screen: where an item is dragged from or to. Slot -1 = anywhere in the area.</summary>
    public readonly struct ItemSpot
    {
        public readonly ItemArea Area;
        public readonly int Slot;

        public ItemSpot(ItemArea area, int slot = -1)
        {
            Area = area;
            Slot = slot;
        }

        public bool IsOwn => Area == ItemArea.Equipment || Area == ItemArea.Backpack;
    }

    /// <summary>What the screen asks the server for, or why it does not ask.</summary>
    public struct ItemPlan
    {
        /// <summary>False: nothing to ask; <see cref="Reason"/> says why (None = there is nothing to do).</summary>
        public bool Valid;

        public InventoryError Reason;
        public InventoryRequestKind Kind;
        public uint Handle;
        public int Amount;
        public InventoryPlace Place;
        public int Slot;

        public static ItemPlan Nothing => default;

        public static ItemPlan Refused(InventoryError reason) => new ItemPlan { Reason = reason };

        public static ItemPlan Ask(InventoryRequestKind kind, uint handle, int amount = 0) =>
            new ItemPlan { Valid = true, Kind = kind, Handle = handle, Amount = amount };

        public static ItemPlan Move(uint handle, InventoryPlace place, int slot, int amount = 0) =>
            new ItemPlan { Valid = true, Kind = InventoryRequestKind.Move, Handle = handle, Place = place, Slot = slot, Amount = amount };

        public bool Send(ClientInventory inventory) => Valid && inventory.Request(Kind, Handle, Amount, Place, Slot);
    }

    /// <summary>
    /// What a drag, a right-click or a key on the inventory screen means (ADR 007 round 3). Pure: it reads the client's copy
    /// and only plans a request. The server decides; what is refused here it would refuse as well, so the player sees at
    /// once where something cannot go.
    /// </summary>
    public static class InventoryActions
    {
        /// <summary>Backpack slots the player can use now.</summary>
        public static int UsableSlots(ClientInventory inventory, ItemContent content)
        {
            var pack = inventory.Equipment[(int)EquipSlot.Backpack];
            return content.Carry.BaseSlots +
                   (!pack.IsEmpty && content.Catalog.IsItem(pack.Item) ? content.Catalog[pack.Item].ExtraSlots : 0);
        }

        public static ItemView At(ClientInventory inventory, ItemSpot spot) => spot.Area switch
        {
            ItemArea.Open => Get(inventory.OpenItems, spot.Slot),
            ItemArea.Equipment => Get(inventory.Equipment, spot.Slot),
            ItemArea.Backpack => Get(inventory.Backpack, spot.Slot),
            _ => default,
        };

        /// <summary>
        /// The quick way (right-click): take it, wear it, use it (ADR 023 D13), put it in the open crate, or take it off.
        /// <paramref name="intoOpen"/>: the player sees the open body or crate, so things go there, also what could be used.
        /// <paramref name="inHands"/>: the weapon slot in the hands (-1 = none), which is exchanged first when all are taken.
        /// </summary>
        public static ItemPlan Transfer(ClientInventory inventory, ItemContent content, ItemSpot from, in ItemView item, bool intoOpen,
            int inHands = -1)
        {
            if (item.IsEmpty || !content.Catalog.IsItem(item.Item))
            {
                return ItemPlan.Nothing;
            }

            switch (from.Area)
            {
                case ItemArea.Ground:
                case ItemArea.Open:
                    return ItemPlan.Ask(InventoryRequestKind.Pickup, item.Handle); // the server wears it or stacks it
                case ItemArea.Equipment:
                    return Into(inventory, content, intoOpen ? ItemArea.Open : ItemArea.Backpack, item, 0);
                case ItemArea.Backpack:
                    return intoOpen ? Into(inventory, content, ItemArea.Open, item, 0)
                        : CanUse(content.Catalog[item.Item]) ? Use(item)
                        : Wear(inventory, content.Catalog[item.Item], item, inHands);
                default:
                    return ItemPlan.Nothing;
            }
        }

        /// <summary>
        /// Something a use does something with (ADR 023 S3): a bandage, a medkit, food, a drink. An old usable item without
        /// an effect is not offered: using it would only throw it away.
        /// </summary>
        public static bool CanUse(ItemSettings settings) =>
            settings != null && settings.Usable && settings.HasUseEffect && settings.EquipSlots == EquipSlotFlags.None;

        /// <summary>One unit; the server starts the use, or says why not (ADR 023 S4).</summary>
        public static ItemPlan Use(in ItemView item) =>
            item.IsEmpty ? ItemPlan.Nothing : ItemPlan.Ask(InventoryRequestKind.Use, item.Handle, 1);

        /// <summary>
        /// Worn from the backpack. A free slot is the server's choice (two quick clicks must not name the same one). When
        /// every slot it fits is taken it changes places with what is there: the weapon in the hands if it fits, else the first.
        /// </summary>
        private static ItemPlan Wear(ClientInventory inventory, ItemSettings settings, in ItemView item, int inHands)
        {
            var taken = -1;
            for (var slot = 0; slot < CarryRules.EquipSlotCount; slot++)
            {
                if (!CarryRules.Fits(settings, (EquipSlot)slot))
                {
                    continue;
                }

                if (Get(inventory.Equipment, slot).IsEmpty)
                {
                    return ItemPlan.Move(item.Handle, InventoryPlace.Equipment, InventoryRequest.AnySlot);
                }

                if (taken < 0 || slot == inHands)
                {
                    taken = slot;
                }
            }

            return taken < 0 ? ItemPlan.Nothing : ItemPlan.Move(item.Handle, InventoryPlace.Equipment, taken);
        }

        /// <summary>An item dragged from one place to another; <paramref name="half"/> takes half of a stack.</summary>
        public static ItemPlan Drag(ClientInventory inventory, ItemContent content, ItemSpot from, in ItemView item, ItemSpot to, bool half)
        {
            if (item.IsEmpty || !content.Catalog.IsItem(item.Item) || to.Area == ItemArea.None)
            {
                return ItemPlan.Nothing;
            }

            var amount = half && item.Quantity > 1 ? (item.Quantity + 1) / 2 : 0;
            if (to.Area == ItemArea.Ground)
            {
                return from.IsOwn ? ItemPlan.Ask(InventoryRequestKind.Drop, item.Handle, amount) : ItemPlan.Nothing;
            }

            if (from.Area == to.Area && (to.Slot < 0 || to.Slot == from.Slot))
            {
                return ItemPlan.Nothing;
            }

            if (to.Slot < 0)
            {
                return from.IsOwn || to.Area == ItemArea.Open
                    ? Into(inventory, content, to.Area, item, amount)
                    : ItemPlan.Ask(InventoryRequestKind.Pickup, item.Handle, amount);
            }

            var settings = content.Catalog[item.Item];
            if (to.Area == ItemArea.Equipment && !CarryRules.Fits(settings, (EquipSlot)to.Slot))
            {
                return ItemPlan.Refused(InventoryError.WrongSlot);
            }

            var slots = to.Area switch
            {
                ItemArea.Equipment => CarryRules.EquipSlotCount,
                ItemArea.Backpack => UsableSlots(inventory, content),
                _ => inventory.OpenUsable,
            };
            if (to.Slot >= slots)
            {
                return ItemPlan.Refused(InventoryError.InvalidSlot);
            }

            if (to.Area == ItemArea.Open && !inventory.CanPutInto(to.Slot))
            {
                return ItemPlan.Refused(InventoryError.SlotOccupied); // a locked slot of the stash: something is in it
            }

            var there = At(inventory, to);
            if (!there.IsEmpty)
            {
                if (there.Item == item.Item && settings.MaxStack > 1)
                {
                    if (there.Quantity >= settings.MaxStack)
                    {
                        return ItemPlan.Refused(InventoryError.StackFull);
                    }
                }
                else if (from.Area == ItemArea.Ground)
                {
                    return ItemPlan.Ask(InventoryRequestKind.Pickup, item.Handle, amount); // no swap with the ground
                }
                else if (amount > 0)
                {
                    return ItemPlan.Refused(InventoryError.SlotOccupied);
                }
                else if (from.Area == ItemArea.Equipment && content.Catalog.IsItem(there.Item) &&
                         !CarryRules.Fits(content.Catalog[there.Item], (EquipSlot)from.Slot))
                {
                    return ItemPlan.Refused(InventoryError.WrongSlot); // what lies there cannot be worn in exchange
                }
                else if (from.Area == ItemArea.Open && !inventory.CanPutInto(from.Slot))
                {
                    return ItemPlan.Refused(InventoryError.SlotOccupied); // above the limit of the stash things only come out
                }
            }

            return ItemPlan.Move(item.Handle, PlaceOf(to.Area), to.Slot, amount);
        }

        /// <summary>
        /// Into the backpack or the open container without naming a slot. The server chooses it: several requests can be on
        /// their way, and two that name the same free slot would swap with each other.
        /// </summary>
        private static ItemPlan Into(ClientInventory inventory, ItemContent content, ItemArea area, in ItemView item, int amount)
        {
            var items = area == ItemArea.Open ? inventory.OpenItems : inventory.Backpack;
            var count = area == ItemArea.Open ? inventory.OpenUsable : UsableSlots(inventory, content);
            if (area == ItemArea.Backpack && inventory.Equipment[(int)EquipSlot.Backpack].Handle == item.Handle)
            {
                count = content.Carry.BaseSlots; // taken off: its own slots go with it
            }

            var max = content.Catalog[item.Item].MaxStack;
            for (var i = 0; i < count; i++)
            {
                if (area == ItemArea.Open && !inventory.CanPutInto(i))
                {
                    continue;
                }

                var there = Get(items, i);
                if (there.IsEmpty || max > 1 && there.Item == item.Item && there.Quantity < max && there.Handle != item.Handle)
                {
                    return ItemPlan.Move(item.Handle, PlaceOf(area), InventoryRequest.AnySlot, amount);
                }
            }

            return ItemPlan.Refused(InventoryError.NoSpace);
        }

        /// <summary>Why a slot of the stash cannot be used, for the player. Nothing in it is ever lost.</summary>
        public static string Describe(StashLock why) => why switch
        {
            StashLock.NeedsUpdate => "This version of the game does not know it yet. It is kept and comes back with an update.",
            StashLock.NeedsRoom => "It has to be split and there was no room. It is kept. Free some slots here, then leave and join again.",
            StashLock.Broken => "Something is wrong with it. It is kept. Please tell an admin.",
            _ => string.Empty,
        };

        /// <summary>One line about an item for the player. Empty = it speaks for itself.</summary>
        public static string Describe(ItemContent content, in ItemView item)
        {
            if (item.IsEmpty || !content.Catalog.IsItem(item.Item))
            {
                return string.Empty;
            }

            var settings = content.Catalog[item.Item];
            if (settings.Category == ItemCategory.Weapon)
            {
                return settings.MagazineSize > 0
                    ? $"{item.LoadedRounds} / {settings.MagazineSize} loaded, uses {content.NameOf(content.Catalog.DefaultAmmo(item.Item))}"
                    : "Melee, never runs dry";
            }

            if (settings.ArmorPermille > 0)
            {
                return item.Durability <= 0 ? "Worn out"
                    : $"Stops {settings.ArmorPermille / 10} % of a hit on the {(settings.Category == ItemCategory.Helmet ? "head" : "body")}\n" +
                      $"Condition {item.Durability} / {settings.MaxDurability}";
            }

            if (CanUse(settings))
            {
                return UseEffect(settings);
            }

            return settings.Category == ItemCategory.Backpack
                ? $"+{settings.ExtraSlots} slots, carries {Kilos(settings.ExtraCarryGrams)} more"
                : string.Empty;
        }

        /// <summary>What a use does and how long it takes (ADR 023 S7), e.g. "Stops bleeding, +5 HP" and "Takes 3 s, you can walk".</summary>
        public static string UseEffect(ItemSettings settings)
        {
            var effect = string.Empty;
            if (settings.StopsBleeding)
            {
                effect = "Stops bleeding";
            }

            if (settings.HealCentiHp > 0)
            {
                effect = And(effect, "+" + Hp(settings.HealCentiHp) + " HP");
            }

            if (settings.FoodPermille > 0)
            {
                effect = And(effect, "+" + Percent(settings.FoodPermille) + " % food");
            }

            if (settings.WaterPermille > 0)
            {
                effect = And(effect, "+" + Percent(settings.WaterPermille) + " % water");
            }

            var time = settings.UseTicks > 0 ? $"Takes {Seconds(settings.UseTicks)} s, you can walk" : string.Empty;
            return effect.Length == 0 ? time : time.Length == 0 ? effect : effect + "\n" + time;

            static string And(string before, string next) => before.Length == 0 ? next : before + ", " + next;
        }

        /// <summary>Server ticks as seconds, "2" or "2.5".</summary>
        public static string Seconds(int ticks) =>
            (ticks / (float)NetworkTimings.ServerTickRate).ToString("0.#", CultureInfo.InvariantCulture);

        private static string Hp(int centiHp) => (centiHp / 100f).ToString("0.##", CultureInfo.InvariantCulture);

        private static string Percent(int permille) => (permille / 10f).ToString("0.#", CultureInfo.InvariantCulture);

        /// <summary>The weight of one thing or stack: a few rounds weigh grams.</summary>
        public static string Weight(long grams) => grams < 1000 ? grams + " g" : Kilos(grams);

        public static string Kilos(long grams) =>
            (grams / 1000f).ToString(grams % 1000 == 0 ? "0" : "0.0", System.Globalization.CultureInfo.InvariantCulture) + " kg";

        private static InventoryPlace PlaceOf(ItemArea area) => area switch
        {
            ItemArea.Equipment => InventoryPlace.Equipment,
            ItemArea.Open => InventoryPlace.Open,
            _ => InventoryPlace.Backpack,
        };

        private static ItemView Get(IReadOnlyList<ItemView> items, int slot) => slot >= 0 && slot < items.Count ? items[slot] : default;
    }

    /// <summary>
    /// The cells of the left side. What is shown keeps its cell while other things come and go, so that nothing jumps under
    /// the pointer when something is taken quickly.
    /// </summary>
    public sealed class StableCells
    {
        private readonly uint[] _cells;
        private readonly HashSet<uint> _there = new HashSet<uint>();

        public StableCells(int count) => _cells = new uint[count];

        public int Count => _cells.Length;

        /// <summary>Things that have no cell because all are taken.</summary>
        public int Left { get; private set; }

        public uint this[int cell] => _cells[cell];

        public void Clear() => System.Array.Clear(_cells, 0, _cells.Length);

        public void Show(List<uint> handles)
        {
            _there.Clear();
            foreach (var handle in handles)
            {
                _there.Add(handle);
            }

            for (var i = 0; i < _cells.Length; i++)
            {
                if (_cells[i] != 0u && !_there.Remove(_cells[i]))
                {
                    _cells[i] = 0u;
                }
            }

            var next = 0;
            Left = 0;
            foreach (var handle in handles)
            {
                if (!_there.Contains(handle))
                {
                    continue;
                }

                while (next < _cells.Length && _cells[next] != 0u)
                {
                    next++;
                }

                if (next < _cells.Length)
                {
                    _cells[next] = handle;
                }
                else
                {
                    Left++;
                }
            }
        }
    }
}
