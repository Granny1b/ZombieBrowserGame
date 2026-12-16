using System;
using Game.Net;
using Game.Net.Combat;
using Game.Weapons;
using UnityEngine;

namespace Game.Inventory
{
    /// <summary>
    /// The items as the running game uses them: the baked rules catalog, and how items and the weapon catalog's indexes
    /// (what the weapon step and the wire know) belong together.
    /// </summary>
    public sealed class ItemContent : IWeaponLookup
    {
        private static ItemContent _active;

        private readonly ItemDefinition[] _items;
        private readonly int[] _weaponOfItem;
        private readonly int[] _itemOfWeapon;
        private readonly int[] _itemOfAmmo;
        private readonly int[] _ammoOfItem;
        private readonly WeaponSlotLoadout[] _weapons;

        public ItemContent(ItemCatalogDefinition definition, WeaponCatalog weapons)
        {
            _items = definition.Items;
            Weapons = weapons;
            PlaceholderMaterial = definition.PlaceholderMaterial;
            Hash = definition.ComputeHash();
            Catalog = new ItemCatalog(definition.Bake(weapons));
            Carry = new CarrySettings(definition.BaseSlots, definition.BaseCarryGrams);

            var weaponCount = weapons.Weapons.Length;
            _itemOfWeapon = new int[weaponCount];
            _itemOfAmmo = new int[weapons.Ammo.Length];
            _weaponOfItem = new int[Catalog.Count];
            _ammoOfItem = new int[Catalog.Count];
            _weapons = new WeaponSlotLoadout[weaponCount];
            Array.Fill(_weaponOfItem, -1);
            Array.Fill(_ammoOfItem, -1);
            for (var i = 0; i < _itemOfAmmo.Length; i++)
            {
                _itemOfAmmo[i] = weapons.Ammo[i] != null ? Catalog.IndexOf(weapons.Ammo[i].Id) : -1;
                if (_itemOfAmmo[i] >= 0)
                {
                    _ammoOfItem[_itemOfAmmo[i]] = i;
                }
            }

            for (var i = 0; i < weaponCount; i++)
            {
                var weapon = weapons.Weapons[i];
                _itemOfWeapon[i] = weapon != null ? Catalog.IndexOf(weapon.Id) : -1;
                if (_itemOfWeapon[i] < 0)
                {
                    continue;
                }

                _weaponOfItem[_itemOfWeapon[i]] = i;
                var settings = weapons.Bake(weapon);
                var ammo = settings.MagazineSize > 0 ? Array.FindIndex(weapons.Ammo, a => a != null && a.Id == weapon.AmmoId) : -1;
                _weapons[i] = WeaponSlotLoadout.Of(settings, 0, 0, ammo, i);
            }
        }

        /// <summary>The content of this process, from <c>Resources</c> and the active weapon catalog. Null when one is missing.</summary>
        public static ItemContent Active
        {
            get
            {
                if (_active == null || _active.Weapons != WeaponCatalog.Active)
                {
                    var definition = ItemCatalogDefinition.Load();
                    _active = definition != null && WeaponCatalog.Active != null
                        ? new ItemContent(definition, WeaponCatalog.Active)
                        : null;
                }

                return _active;
            }
        }

        public ItemCatalog Catalog { get; }
        public CarrySettings Carry { get; }
        public WeaponCatalog Weapons { get; }
        public uint Hash { get; }
        public Material PlaceholderMaterial { get; }

        /// <summary>Ammo types of the weapon catalog (the weapon step's ammo keys are 0 up to this).</summary>
        public int AmmoCount => _itemOfAmmo.Length;

        public ItemDefinition Definition(int item) => item >= 0 && item < _items.Length ? _items[item] : null;

        public string NameOf(int item)
        {
            var definition = Definition(item);
            return definition == null ? "?" : string.IsNullOrEmpty(definition.DisplayName) ? definition.Id : definition.DisplayName;
        }

        /// <summary>The weapon catalog index of an item, -1 when it is not a weapon.</summary>
        public int WeaponOf(int item) => Catalog.IsItem(item) ? _weaponOfItem[item] : -1;

        public int ItemOfWeapon(int weapon) => weapon >= 0 && weapon < _itemOfWeapon.Length ? _itemOfWeapon[weapon] : -1;

        /// <summary>The weapon step's ammo key of an item, -1 when it is not ammo.</summary>
        public int AmmoKeyOf(int item) => Catalog.IsItem(item) ? _ammoOfItem[item] : -1;

        public int ItemOfAmmo(int ammoKey) => ammoKey >= 0 && ammoKey < _itemOfAmmo.Length ? _itemOfAmmo[ammoKey] : -1;

        /// <inheritdoc/>
        public bool TryGet(int weaponIndex, out WeaponSlotLoadout entry)
        {
            entry = weaponIndex >= 0 && weaponIndex < _weapons.Length ? _weapons[weaponIndex] : default;
            return entry.HasWeapon;
        }

        public string Describe() => $"items {StableHash.Format(Hash)} ({Catalog.Count} items)";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => _active = null;
    }
}
