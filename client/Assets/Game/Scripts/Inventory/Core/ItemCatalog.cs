using System;
using System.Collections.Generic;

namespace Game.Inventory
{
    /// <summary>
    /// Every item type of one content version. Instances refer to a type by its index here, which is only valid with this
    /// catalog: use the string id for anything stored or sent to the API.
    /// </summary>
    public sealed class ItemCatalog
    {
        /// <summary>Most rounds in a weapon: the reconciled magazine is a byte (ADR 005).</summary>
        public const int MaxMagazine = byte.MaxValue;

        public const int MaxStackLimit = 10000;
        public const int MaxWeightGrams = 1000000;
        public const int MaxExtraSlots = 100;

        /// <summary>The longest use, server ticks: one minute at 30 ticks per second (ADR 023 S3).</summary>
        public const int MaxUseTicks = 60 * 30;

        /// <summary>The most an item heals: health is 16-bit centi-HP on the wire (ADR 005).</summary>
        public const int MaxHealCentiHp = ushort.MaxValue;

        /// <summary>A full food or water bar.</summary>
        public const int MaxNeedPermille = 1000;

        private readonly ItemSettings[] _items;
        private readonly int[][] _ammo;
        private readonly int[][] _partWeapons;
        private readonly int[] _partItems = new int[WeaponParts.MaxNumber + 1];
        private readonly Dictionary<string, int> _index = new Dictionary<string, int>(StringComparer.Ordinal);

        /// <exception cref="ArgumentException">The items have problems (<see cref="Validate"/>).</exception>
        public ItemCatalog(IReadOnlyList<ItemSettings> items)
        {
            var problems = Validate(items);
            if (problems.Count > 0)
            {
                throw new ArgumentException("Invalid item catalog:\n" + string.Join("\n", problems), nameof(items));
            }

            _items = new ItemSettings[items.Count];
            _ammo = new int[items.Count][];
            _partWeapons = new int[items.Count][];
            Array.Fill(_partItems, -1);
            for (var i = 0; i < items.Count; i++)
            {
                _items[i] = items[i].Copy();
                _index.Add(_items[i].Id, i);
                MaxBackpackExtraSlots = Math.Max(MaxBackpackExtraSlots, _items[i].ExtraSlots);
            }

            for (var i = 0; i < _items.Length; i++)
            {
                _ammo[i] = Array.ConvertAll(_items[i].AmmoIds, IndexOf);
                _partWeapons[i] = Array.ConvertAll(_items[i].PartWeaponIds, IndexOf);
                if (_items[i].PartNumber > 0)
                {
                    _partItems[_items[i].PartNumber] = i;
                }
            }
        }

        public int Count => _items.Length;

        public ItemSettings this[int item] => _items[item];

        /// <summary>The most slots any backpack adds (the size backpack containers are allocated with).</summary>
        public int MaxBackpackExtraSlots { get; }

        /// <summary>-1 when there is no such item.</summary>
        public int IndexOf(string id) => id != null && _index.TryGetValue(id, out var i) ? i : -1;

        public bool IsItem(int item) => item >= 0 && item < _items.Length;

        /// <summary>The usual ammo of a weapon, -1 for an item that loads none.</summary>
        public int DefaultAmmo(int weapon) => _ammo[weapon].Length > 0 ? _ammo[weapon][0] : -1;

        public bool Accepts(int weapon, int ammo) => Array.IndexOf(_ammo[weapon], ammo) >= 0;

        // ---- Parts on weapons (ADR 034)

        /// <summary>The item that is this part when it is not on a weapon, -1 when there is no such part.</summary>
        public int PartItem(int number) => number > 0 && number < _partItems.Length ? _partItems[number] : -1;

        /// <summary>Does this item go on this weapon?</summary>
        public bool PartFits(int weapon, int part) => Array.IndexOf(_partWeapons[part], weapon) >= 0;

        /// <summary>Does this weapon come with this part (the sniper's own scope)?</summary>
        public bool ComesWith(int weapon, int part) =>
            IsItem(weapon) && Array.IndexOf(_items[part].PartStandardOnIds, _items[weapon].Id) >= 0;

        /// <summary>It fits, and it is not what the weapon has anyway: worth putting on.</summary>
        public bool PartGoesOn(int weapon, int part) => PartFits(weapon, part) && !ComesWith(weapon, part);

        /// <summary>The first place with a part that does not belong there on this item, -1 when all is well.</summary>
        public int FirstWrongPart(int item, WeaponParts parts)
        {
            for (var place = 0; place < WeaponParts.Places && !parts.IsEmpty; place++)
            {
                if (parts[place] != 0 && !IsRight(item, parts, place))
                {
                    return place;
                }
            }

            return -1;
        }

        private bool IsRight(int item, WeaponParts parts, int place)
        {
            var part = PartItem(parts[place]);
            return part >= 0 && _items[part].PartPlace == place && PartFits(item, part);
        }

        /// <summary>The rounds a weapon holds with its parts; a part that does not belong on it does not count.</summary>
        public int MagazineSize(int weapon, WeaponParts parts)
        {
            var size = _items[weapon].MagazineSize;
            if (size == 0 || parts.IsEmpty)
            {
                return size;
            }

            for (var place = 0; place < WeaponParts.Places; place++)
            {
                size += parts[place] != 0 && IsRight(weapon, parts, place) ? _items[PartItem(parts[place])].PartRounds : 0;
            }

            return Math.Max(1, Math.Min(MaxMagazine, size)); // as AttachmentMath.Apply
        }

        /// <summary>The rounds this very weapon holds.</summary>
        public int MagazineSize(in ItemInstance weapon) => MagazineSize(weapon.Item, weapon.Parts);

        /// <summary>Every problem, in plain words (empty = fine). Also what the Item Editor shows.</summary>
        public static List<string> Validate(IReadOnlyList<ItemSettings> items)
        {
            var problems = new List<string>();
            var categories = new Dictionary<string, ItemCategory>(StringComparer.Ordinal);
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item == null)
                {
                    problems.Add($"Item {i} is missing.");
                    continue;
                }

                if (!IsId(item.Id))
                {
                    problems.Add($"Id '{item.Id}' must look like 'kind.name': lower-case letters, digits, '_' and '.'.");
                }
                else if (categories.ContainsKey(item.Id))
                {
                    problems.Add($"{item.Id} is listed twice.");
                }
                else
                {
                    categories.Add(item.Id, item.Category);
                }
            }

            var parts = new HashSet<int>();
            foreach (var item in items)
            {
                if (item == null)
                {
                    continue;
                }

                ValidateItem(item, categories, problems);
                if (item.PartNumber > 0 && !parts.Add(item.PartNumber))
                {
                    problems.Add($"{item.Id}: another part has the number {item.PartNumber} already.");
                }
            }

            return problems;
        }

        private static void ValidateItem(ItemSettings item, Dictionary<string, ItemCategory> categories, List<string> problems)
        {
            void Range(string what, int value, int min, int max)
            {
                if (value < min || value > max)
                {
                    problems.Add($"{item.Id}: {what} {value} must be {min}..{max}.");
                }
            }

            Range("stack size", item.MaxStack, 1, MaxStackLimit);
            Range("weight", item.WeightGrams, 0, MaxWeightGrams);
            Range("magazine size", item.MagazineSize, 0, MaxMagazine);
            Range("durability", item.MaxDurability, 0, 1000000);
            Range("armor", item.ArmorPermille, 0, 1000);
            Range("extra slots", item.ExtraSlots, 0, MaxExtraSlots);
            Range("extra carry weight", item.ExtraCarryGrams, 0, MaxWeightGrams);
            Range("use time (ticks)", item.UseTicks, 0, MaxUseTicks);
            Range("heal (centi-HP)", item.HealCentiHp, 0, MaxHealCentiHp);
            Range("food (per mille)", item.FoodPermille, 0, MaxNeedPermille);
            Range("water (per mille)", item.WaterPermille, 0, MaxNeedPermille);

            // A stack is one quantity: it has no room for a state or a place per unit.
            if (item.MaxStack > 1 && (item.EquipSlots != 0 || item.MaxDurability > 0 || item.MagazineSize > 0))
            {
                problems.Add($"{item.Id}: an item that is worn, wears out or holds rounds cannot stack.");
            }

            var isBackpack = item.Category == ItemCategory.Backpack;
            if (isBackpack != (item.EquipSlots == EquipSlotFlags.Backpack) ||
                (!isBackpack && (item.EquipSlots & EquipSlotFlags.Backpack) != 0))
            {
                problems.Add($"{item.Id}: backpacks, and only backpacks, go in the backpack slot.");
            }

            if (!isBackpack && (item.ExtraSlots > 0 || item.ExtraCarryGrams > 0))
            {
                problems.Add($"{item.Id}: only a backpack adds slots or carry weight.");
            }

            ValidateUse(item, problems);
            ValidatePart(item, categories, problems);

            var ammo = item.AmmoIds ?? Array.Empty<string>();
            if (item.Category != ItemCategory.Weapon && (item.MagazineSize > 0 || ammo.Length > 0))
            {
                problems.Add($"{item.Id}: only a weapon holds rounds.");
            }
            else if (item.MagazineSize > 0 != ammo.Length > 0)
            {
                problems.Add($"{item.Id}: a weapon has both a magazine and ammo, or neither (melee).");
            }

            foreach (var id in ammo)
            {
                if (id == null || !categories.TryGetValue(id, out var category) || category != ItemCategory.Ammo)
                {
                    problems.Add($"{item.Id}: '{id}' is not an ammo item.");
                }
            }
        }

        /// <summary>A part for a weapon (ADR 034): one per slot, so that fitting it always uses up a whole item.</summary>
        private static void ValidatePart(ItemSettings item, Dictionary<string, ItemCategory> categories, List<string> problems)
        {
            var weapons = item.PartWeaponIds ?? Array.Empty<string>();
            if (item.Category != ItemCategory.Attachment)
            {
                if (item.PartNumber != 0 || item.PartRounds != 0 || weapons.Length > 0)
                {
                    problems.Add($"{item.Id}: only an attachment goes on a weapon.");
                }

                return;
            }

            if (item.PartNumber < 1 || item.PartNumber > WeaponParts.MaxNumber)
            {
                problems.Add($"{item.Id}: it is not in the list of attachments, or too far down in it.");
            }

            if (item.PartPlace < 0 || item.PartPlace >= WeaponParts.Places)
            {
                problems.Add($"{item.Id}: place {item.PartPlace} is not one of the {WeaponParts.Places} places of a weapon.");
            }

            if (item.MaxStack != 1 || item.EquipSlots != 0 || item.MaxDurability != 0 || item.Usable)
            {
                problems.Add($"{item.Id}: an attachment does not stack, is not worn, does not wear and is not used up.");
            }

            foreach (var id in weapons)
            {
                if (id == null || !categories.TryGetValue(id, out var category) || category != ItemCategory.Weapon)
                {
                    problems.Add($"{item.Id}: '{id}' is not a weapon.");
                }
            }
        }

        /// <summary>What using it does (ADR 023 S3): only usable things that are carried, never worn, have it.</summary>
        private static void ValidateUse(ItemSettings item, List<string> problems)
        {
            if (!item.HasUseEffect)
            {
                return;
            }

            if (!item.Usable)
            {
                problems.Add($"{item.Id}: only a usable item has a use time or does something when used.");
            }

            if (item.EquipSlots != 0)
            {
                problems.Add($"{item.Id}: a worn item cannot have a use time or do something when used.");
            }
            else if (item.Category == ItemCategory.Weapon || item.Category == ItemCategory.Ammo)
            {
                // The weapon step owns those; a use must never change it.
                problems.Add($"{item.Id}: weapons and ammo have no use time and do nothing when used.");
            }

            if (item.UseTicks <= 0)
            {
                problems.Add($"{item.Id}: an item that heals, stops bleeding, feeds or quenches thirst needs a use time.");
            }
        }

        private static bool IsId(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return false;
            }

            foreach (var c in id)
            {
                if (!(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '_' || c == '.'))
                {
                    return false;
                }
            }

            var dot = id.IndexOf('.');
            return dot > 0 && id[id.Length - 1] != '.' && id.IndexOf("..", StringComparison.Ordinal) < 0;
        }
    }
}
