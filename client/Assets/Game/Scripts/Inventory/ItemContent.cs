using System;
using System.Collections.Generic;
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
        private readonly AttachmentCatalog _parts;

        // Weapons with parts, made the first time somebody has one: a rifle has 36 combinations today.
        private readonly Dictionary<(int Weapon, ulong Parts), WeaponSlotLoadout> _fitted =
            new Dictionary<(int, ulong), WeaponSlotLoadout>();

        /// <param name="parts">Null = the game's own.</param>
        public ItemContent(ItemCatalogDefinition definition, WeaponCatalog weapons, AttachmentCatalog parts = null)
        {
            _parts = parts != null ? parts : AttachmentCatalog.Load();
            _items = definition.Items;
            Weapons = weapons;
            PlaceholderMaterial = definition.PlaceholderMaterial;
            Hash = definition.ComputeHash();
            Catalog = new ItemCatalog(definition.Bake(weapons, _parts));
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

        /// <summary>What the game's items make of other weapon numbers (ADR 040); empty = they work together.</summary>
        public static IEnumerable<string> ProblemsWith(WeaponCatalog weapons)
        {
            var definition = ItemCatalogDefinition.Load();
            return definition != null ? definition.Validate(weapons) : new List<string>();
        }

        public ItemCatalog Catalog { get; }
        public CarrySettings Carry { get; }
        public WeaponCatalog Weapons { get; }
        public uint Hash { get; }

        /// <summary>The parts of the weapons (ADR 031), null without any.</summary>
        public AttachmentCatalog Parts => _parts;

        /// <summary>What the parts do, for the check that server and page are the same version.</summary>
        public uint PartsHash => _parts != null ? _parts.ComputeHash() : 0u;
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

        /// <summary>The weapon without parts.</summary>
        public bool TryGet(int weaponIndex, out WeaponSlotLoadout entry)
        {
            entry = weaponIndex >= 0 && weaponIndex < _weapons.Length ? _weapons[weaponIndex] : default;
            return entry.HasWeapon;
        }

        /// <inheritdoc/>
        public bool TryGet(int weaponIndex, ulong parts, out WeaponSlotLoadout entry)
        {
            if (!TryGet(weaponIndex, out entry) || parts == 0UL)
            {
                return entry.HasWeapon;
            }

            if (_fitted.TryGetValue((weaponIndex, parts), out var fitted))
            {
                entry = fitted;
                return true;
            }

            var on = new WeaponParts(parts);
            if (on.Packed != parts || Catalog.FirstWrongPart(_itemOfWeapon[weaponIndex], on) >= 0)
            {
                entry = default;
                return false;
            }

            var weapon = Weapons.Weapons[weaponIndex];
            var effects = default(AttachmentEffects);
            for (var place = 0; place < WeaponParts.Places; place++)
            {
                effects += _parts.EffectsOn(weapon, PartOf(on[place]));
            }

            entry.Settings = AttachmentMath.Apply(entry.Settings, effects);
            entry.Parts = parts;
            _fitted.Add((weaponIndex, parts), entry);
            return true;
        }

        /// <summary>The part with this number (<see cref="ItemSettings.PartNumber"/>), null for 0 or one that is not there.</summary>
        public AttachmentDefinition PartOf(int number) =>
            _parts != null && number > 0 && number <= _parts.Attachments.Length ? _parts.Attachments[number - 1] : null;

        public string Describe() => $"items {StableHash.Format(Hash)} ({Catalog.Count} items)";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => _active = null;
    }
}
