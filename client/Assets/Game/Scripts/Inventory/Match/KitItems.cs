using System;
using System.Collections.Generic;
using Game.Net.Combat;

namespace Game.Inventory.Match
{
    /// <summary>The starter kit as items (ADR 007 Q3).</summary>
    internal static class KitItems
    {
        /// <summary>Full magazines a dev weapon gets besides the loaded one when the kit has no rounds for it.</summary>
        private const int DevMagazines = 3;

        /// <param name="devWeapon">Weapon index that replaces the kit's weapon of its slot and is in the hands, or -1.</param>
        public static List<ItemSpec> Of(ItemContent content, int devWeapon, out int startItem)
        {
            var items = new List<ItemSpec>();
            startItem = -1;
            var weapons = content.Weapons;
            var kit = weapons.StarterKit;
            if (kit == null)
            {
                return items;
            }

            var dev = devWeapon >= 0 && devWeapon < weapons.Weapons.Length ? weapons.Weapons[devWeapon] : null;
            var devSlot = kit.OverrideSlot(dev);
            for (var slot = WeaponSlot.Primary; slot <= WeaponSlot.Melee; slot++)
            {
                var weapon = (int)slot == devSlot ? dev : kit.Get(slot);
                var item = weapon != null ? content.Catalog.IndexOf(weapon.Id) : -1;
                if (item < 0)
                {
                    continue;
                }

                items.Add(new ItemSpec(item, 1, content.Catalog[item].MagazineSize));
                if ((int)slot == devSlot || devSlot < 0 && slot == kit.StartSlot)
                {
                    startItem = item;
                }
            }

            foreach (var reserve in kit.Reserves)
            {
                if (reserve.Ammo != null)
                {
                    AddRounds(content, items, reserve.Ammo.Id, reserve.Rounds);
                }
            }

            if (dev != null && !dev.IsMelee && kit.ReserveOf(dev.AmmoId) == 0)
            {
                AddRounds(content, items, dev.AmmoId, dev.MagazineSize * DevMagazines);
            }

            return items;
        }

        private static void AddRounds(ItemContent content, List<ItemSpec> items, string ammoId, int rounds) =>
            Add(content, items, ammoId, rounds);

        /// <summary>Full stacks first. False when there is no such item.</summary>
        internal static bool Add(ItemContent content, List<ItemSpec> items, string id, int amount)
        {
            var item = content.Catalog.IndexOf(id);
            while (item >= 0 && amount > 0)
            {
                var stack = Math.Min(amount, content.Catalog[item].MaxStack);
                items.Add(new ItemSpec(item, stack, content.Catalog[item].MagazineSize));
                amount -= stack;
            }

            return item >= 0;
        }
    }
}
