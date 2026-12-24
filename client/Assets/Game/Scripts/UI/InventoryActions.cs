using System.Collections.Generic;
using System.Globalization;
using Game.Inventory;
using Game.Net;
using Game.Net.Combat;
using Game.Weapons;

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

        /// <summary>The places for parts of the chosen weapon (ADR 034); the slot is the place.</summary>
        Parts,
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

        /// <summary>The weapon a part goes on.</summary>
        public uint Weapon;

        public static ItemPlan Nothing => default;

        public static ItemPlan Refused(InventoryError reason) => new ItemPlan { Reason = reason };

        public static ItemPlan Ask(InventoryRequestKind kind, uint handle, int amount = 0) =>
            new ItemPlan { Valid = true, Kind = kind, Handle = handle, Amount = amount };

        public static ItemPlan Move(uint handle, InventoryPlace place, int slot, int amount = 0) =>
            new ItemPlan { Valid = true, Kind = InventoryRequestKind.Move, Handle = handle, Place = place, Slot = slot, Amount = amount };

        public bool Send(ClientInventory inventory) => Valid && inventory.Request(Kind, Handle, Amount, Place, Slot, Weapon);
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
        /// <param name="chosen">The weapon a part goes on first.</param>
        public static ItemPlan Transfer(ClientInventory inventory, ItemContent content, ItemSpot from, in ItemView item, bool intoOpen,
            int inHands = -1, uint chosen = 0u)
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
                case ItemArea.Parts:
                    return Unfit(item.Handle, from.Slot);
                case ItemArea.Backpack:
                    return !intoOpen && content.Catalog[item.Item].PartNumber > 0
                        ? Fit(inventory, content, from, item, WeaponFor(inventory, content, item.Item, chosen))
                        : intoOpen ? Into(inventory, content, ItemArea.Open, item, 0)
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

        // ---- Parts on weapons (ADR 034)

        /// <summary>What a place for parts is called, in the order of <see cref="WeaponParts"/>.</summary>
        public static readonly string[] PlaceNames = { "Sight", "Muzzle", "Grip", "Magazine", "Stock" };

        /// <summary>One of the player's own weapons, worn or in the backpack; empty when it is neither.</summary>
        public static ItemView OwnWeapon(ClientInventory inventory, ItemContent content, uint handle)
        {
            foreach (var items in new[] { inventory.Equipment, inventory.Backpack })
            {
                for (var i = 0; handle != 0u && i < items.Count; i++)
                {
                    if (items[i].Handle == handle && content.WeaponOf(items[i].Item) >= 0)
                    {
                        return items[i];
                    }
                }
            }

            return default;
        }

        /// <summary>The part this weapon comes with in a place, as an item; -1 for none.</summary>
        public static int OwnPart(ItemContent content, int weapon, int place)
        {
            for (var item = 0; item < content.Catalog.Count; item++)
            {
                if (content.Catalog[item].PartNumber > 0 && content.Catalog[item].PartPlace == place && content.Catalog.ComesWith(weapon, item))
                {
                    return item;
                }
            }

            return -1;
        }

        /// <summary>The items that go in a place of this weapon, without the one it comes with.</summary>
        public static IEnumerable<int> PartsFor(ItemContent content, int weapon, int place)
        {
            for (var item = 0; item < content.Catalog.Count; item++)
            {
                var settings = content.Catalog[item];
                if (settings.PartNumber > 0 && (place < 0 || settings.PartPlace == place) && content.Catalog.PartGoesOn(weapon, item))
                {
                    yield return item;
                }
            }
        }

        /// <summary>The part in a place of a weapon as a thing of its own, with the weapon's handle; empty for none.</summary>
        public static ItemView PartOn(ItemContent content, in ItemView weapon, int place)
        {
            var part = weapon.IsEmpty ? -1 : content.Catalog.PartItem(weapon.Parts[place]);
            return part >= 0 ? new ItemView { Handle = weapon.Handle, Item = part, Quantity = 1 } : default;
        }

        /// <summary>The first part in the backpack that goes in a place of this weapon, and how many there are.</summary>
        public static int PartsInPack(ClientInventory inventory, ItemContent content, in ItemView weapon, int place, out ItemView first)
        {
            first = default;
            var count = 0;
            for (var i = 0; !weapon.IsEmpty && i < inventory.Backpack.Count; i++)
            {
                var item = inventory.Backpack[i];
                if (item.IsEmpty || !content.Catalog.IsItem(item.Item) || content.Catalog[item.Item].PartNumber == 0 ||
                    content.Catalog[item.Item].PartPlace != place || !content.Catalog.PartGoesOn(weapon.Item, item.Item))
                {
                    continue;
                }

                first = count++ == 0 ? item : first;
            }

            return count;
        }

        /// <summary>The weapon a part would go on: the chosen one, else the first it fits, worn ones before those in the backpack.</summary>
        private static uint WeaponFor(ClientInventory inventory, ItemContent content, int part, uint chosen)
        {
            var weapon = OwnWeapon(inventory, content, chosen);
            if (!weapon.IsEmpty && content.Catalog.PartGoesOn(weapon.Item, part))
            {
                return chosen;
            }

            var own = 0u; // a weapon that comes with it: only so that the player reads why
            foreach (var items in new[] { inventory.Equipment, inventory.Backpack })
            {
                for (var i = 0; i < items.Count; i++)
                {
                    if (items[i].IsEmpty || !content.Catalog.PartFits(items[i].Item, part))
                    {
                        continue;
                    }

                    if (!content.Catalog.ComesWith(items[i].Item, part))
                    {
                        return items[i].Handle;
                    }

                    own = own == 0u ? items[i].Handle : own;
                }
            }

            return own;
        }

        /// <summary>A part goes on a weapon; one that is there comes off and goes into the backpack.</summary>
        public static ItemPlan Fit(ClientInventory inventory, ItemContent content, ItemSpot from, in ItemView part, uint weapon)
        {
            var gun = OwnWeapon(inventory, content, weapon);
            if (part.IsEmpty || gun.IsEmpty || !content.Catalog.PartFits(gun.Item, part.Item))
            {
                return ItemPlan.Refused(InventoryError.DoesNotFit);
            }

            if (content.Catalog.ComesWith(gun.Item, part.Item))
            {
                return new ItemPlan { Reason = InventoryError.NothingToDo, Weapon = weapon };
            }

            if (from.Area != ItemArea.Backpack)
            {
                return ItemPlan.Ask(InventoryRequestKind.Pickup, part.Handle); // it has to be the player's own first
            }

            var settings = content.Catalog[part.Item];
            return gun.Parts[settings.PartPlace] == settings.PartNumber
                ? ItemPlan.Nothing // the same one is on it
                : new ItemPlan { Valid = true, Kind = InventoryRequestKind.Fit, Handle = part.Handle, Weapon = weapon };
        }

        public static ItemPlan Unfit(uint weapon, int place) =>
            new ItemPlan { Valid = true, Kind = InventoryRequestKind.Unfit, Handle = weapon, Slot = place };

        /// <summary>Why a part did not go on or come off; null = the usual words do.</summary>
        public static string PartNotice(InventoryReply reply) => reply switch
        {
            (InventoryReply)InventoryError.DoesNotFit => "It does not fit on this weapon",
            (InventoryReply)InventoryError.NothingToDo => "This weapon has one already",
            (InventoryReply)InventoryError.NoSpace => "No room in the backpack for what comes off",
            InventoryReply.WeaponBusy => "Not while the weapon is busy",
            InventoryReply.PartsOff => "Parts cannot be changed right now. Nothing is lost",
            _ => null,
        };

        /// <summary>The names of the parts on a weapon, "Silencer, Red dot sight"; empty for none.</summary>
        public static string PartNames(ItemContent content, WeaponParts parts)
        {
            var names = string.Empty;
            for (var place = 0; place < WeaponParts.Places; place++)
            {
                var part = content.Catalog.PartItem(parts[place]);
                names += part < 0 ? string.Empty : (names.Length > 0 ? ", " : string.Empty) + content.NameOf(part);
            }

            return names;
        }

        /// <summary>
        /// A gun in one line with its rounds and its parts, for a list outside the match, where the API tells the parts as
        /// ids with commas ("Carbine, 12 / 40 rounds, with Silencer"). Ids this version does not know are left out.
        /// </summary>
        /// <param name="isSizeKnown">False = without the size of the magazine: the server may play with other numbers (ADR 040).</param>
        public static string GunLine(ItemContent content, int weapon, int rounds, string attachments, bool isSizeKnown = true)
        {
            var parts = default(WeaponParts);
            foreach (var id in (attachments ?? string.Empty).Split(','))
            {
                var item = content.Catalog.IndexOf(id.Trim());
                if (item >= 0 && content.Catalog[item].PartNumber > 0)
                {
                    parts = parts.With(content.Catalog[item].PartPlace, content.Catalog[item].PartNumber);
                }
            }

            var line = $"{content.NameOf(weapon)}, " + (isSizeKnown ? $"{rounds} / {content.Catalog.MagazineSize(weapon, parts)} rounds"
                : rounds == 1 ? "1 round" : $"{rounds} rounds");
            return parts.IsEmpty ? line : line + ", with " + PartNames(content, parts);
        }

        /// <summary>
        /// Does this version know every part on a stored weapon (the API's ids with commas, null or empty for none)? If not, the
        /// character cannot come in with it.
        /// </summary>
        public static bool KnowsParts(ItemContent content, string attachments)
        {
            foreach (var id in string.IsNullOrEmpty(attachments) ? System.Array.Empty<string>() : attachments.Split(','))
            {
                var item = content.Catalog.IndexOf(id);
                if (item < 0 || content.Catalog[item].PartNumber == 0)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>What a part changes, in the player's words: "Heard 70 % less far, no flash, damage -8 %".</summary>
        /// <param name="content">Its weapons, as they are now: spread is named only for guns that have some (ADR 009).</param>
        public static string PartEffect(ItemContent content, AttachmentDefinition part)
        {
            if (part == null)
            {
                return string.Empty;
            }

            var words = new List<string>();
            var e = part.Effects;
            if (part.Zooms != null && part.Zooms.Length > 0)
            {
                words.Add("zoom " + string.Join(" and ", System.Array.ConvertAll(part.Zooms, z => z.ToString("0.#", CultureInfo.InvariantCulture) + "x")));
            }

            if (e.MagazineRounds != 0) words.Add($"{(e.MagazineRounds > 0 ? "+" : string.Empty)}{e.MagazineRounds} rounds");
            if (e.Noise != 0) words.Add($"heard {Share(e.Noise)} % {(e.Noise < 0 ? "less far" : "further")}");
            if (e.Silenced) words.Add("no flash");
            Change("recoil", e.Recoil);
            ChangeOnSome("spread", e.Spread, w => w.SpreadHipMillideg > 0 || w.SpreadAdsMillideg > 0 || w.SpreadMovingMillidegPerMps > 0);
            ChangeOnSome("spread per shot", e.Bloom, w => w.BloomPerShotMillideg > 0 && w.BloomMaxMillideg > 0);
            Change("damage", e.Damage);
            Change("bullet speed", e.Velocity);
            if (e.Handling != 0) words.Add($"{Share(e.Handling)} % {(e.Handling > 0 ? "slower" : "faster")} to draw");
            if (e.Reload != 0) words.Add($"{Share(e.Reload)} % {(e.Reload > 0 ? "slower" : "faster")} to reload");
            var line = string.Join(", ", words);
            return line.Length > 0 ? char.ToUpperInvariant(line[0]) + line.Substring(1) : line;

            void Change(string what, int permille)
            {
                if (permille != 0)
                {
                    words.Add($"{what} {(permille > 0 ? "+" : "-")}{Share(permille)} %");
                }
            }

            // A part takes a share of what the gun has, and a share of nothing is nothing.
            void ChangeOnSome(string what, int permille, System.Predicate<WeaponDefinition> has)
            {
                var guns = permille != 0 ? OnWhichGuns(content, part, has) : null;
                if (guns != null)
                {
                    Change(what + guns, permille);
                }
            }

            static string Share(int permille) => Percent(System.Math.Abs(permille));
        }

        /// <summary>
        /// Empty when every gun the part changes has it, " on shotguns" when only some do, null when none does. A gun that comes
        /// with the part does not count: there it changes nothing.
        /// </summary>
        private static string OnWhichGuns(ItemContent content, AttachmentDefinition part, System.Predicate<WeaponDefinition> has)
        {
            var guns = new List<WeaponDefinition>();
            foreach (var weapon in content.Weapons.Weapons)
            {
                if (part.Fits(weapon) && content.Parts.StandardOf(weapon, part.Slot) != part)
                {
                    guns.Add(weapon);
                }
            }

            var with = guns.FindAll(has);
            if (with.Count == 0 || with.Count == guns.Count)
            {
                return with.Count == 0 ? null : string.Empty;
            }

            var names = new List<string>();
            foreach (var type in WeaponWords.Types)
            {
                var some = with.FindAll(w => w.Class == type);
                if (some.Count > 0 && some.Count == guns.FindAll(w => w.Class == type).Count)
                {
                    names.Add(WeaponWords.Type(type).ToLowerInvariant() + "s");
                }
                else
                {
                    names.AddRange(some.ConvertAll(WeaponWords.Name));
                }
            }

            return " on " + (names.Count > 3 ? "some guns" : string.Join(" and ", names));
        }

        /// <summary>The weapons a part goes on: names for a few, "every gun" for all.</summary>
        public static string FitsOn(ItemContent content, int part)
        {
            var names = new List<string>();
            var own = new List<string>();
            var guns = 0;
            for (var item = 0; item < content.Catalog.Count; item++)
            {
                guns += content.Catalog[item].MagazineSize > 0 ? 1 : 0;
                if (content.Catalog.PartFits(item, part))
                {
                    (content.Catalog.ComesWith(item, part) ? own : names).Add(content.NameOf(item));
                }
            }

            return names.Count == 0 && own.Count > 0 ? $"{string.Join(", ", own)}: has one already"
                : names.Count == guns ? "Fits every gun"
                : names.Count > 3 ? $"Fits {names[0]}, {names[1]} and {names.Count - 2} more"
                : "Fits " + string.Join(", ", names);
        }

        /// <summary>The weight of the parts on a weapon.</summary>
        public static long PartGrams(ItemContent content, WeaponParts parts)
        {
            var grams = 0L;
            for (var place = 0; place < WeaponParts.Places; place++)
            {
                var part = content.Catalog.PartItem(parts[place]);
                grams += part >= 0 ? content.Catalog[part].WeightGrams : 0;
            }

            return grams;
        }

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
        /// <param name="chosen">The weapon whose places are shown (<see cref="ItemArea.Parts"/>).</param>
        public static ItemPlan Drag(ClientInventory inventory, ItemContent content, ItemSpot from, in ItemView item, ItemSpot to, bool half,
            uint chosen = 0u)
        {
            if (item.IsEmpty || !content.Catalog.IsItem(item.Item) || to.Area == ItemArea.None)
            {
                return ItemPlan.Nothing;
            }

            if (from.Area == ItemArea.Parts)
            {
                // It always comes off into the backpack; from there it can go anywhere.
                return to.Area == ItemArea.Parts || to.Area == ItemArea.Open ? ItemPlan.Nothing : Unfit(item.Handle, from.Slot);
            }

            var thing = content.Catalog[item.Item];
            if (to.Area == ItemArea.Parts)
            {
                return thing.PartNumber > 0 && thing.PartPlace == to.Slot ? Fit(inventory, content, from, item, chosen)
                    : ItemPlan.Refused(InventoryError.DoesNotFit);
            }

            if (thing.PartNumber > 0 && to.IsOwn && to.Slot >= 0)
            {
                var under = At(inventory, to); // dropped on a weapon it goes on that weapon
                if (!under.IsEmpty && (to.Area == ItemArea.Equipment || content.Catalog.PartFits(under.Item, item.Item)))
                {
                    return Fit(inventory, content, from, item, under.Handle);
                }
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
                var parts = PartNames(content, item.Parts);
                return settings.MagazineSize > 0
                    ? $"{item.LoadedRounds} / {content.Catalog.MagazineSize(item.Item, item.Parts)} loaded, uses {content.NameOf(content.Catalog.DefaultAmmo(item.Item))}" +
                      (parts.Length > 0 ? "\nWith " + parts : string.Empty)
                    : "Melee, never runs dry";
            }

            if (settings.PartNumber > 0)
            {
                var effect = PartEffect(content, content.PartOf(settings.PartNumber));
                return (effect.Length > 0 ? effect + "\n" : string.Empty) + FitsOn(content, item.Item);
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
