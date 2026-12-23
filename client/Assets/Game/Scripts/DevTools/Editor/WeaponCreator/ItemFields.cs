using System;
using System.Collections.Generic;
using System.Linq;
using Game.Inventory;
using Game.Net;
using Game.Weapons;
using UnityEngine;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>One number of an item as the owner sees it: a name, a unit and limits the game accepts.</summary>
    public sealed class ItemField
    {
        public readonly string Name, Unit, Help;
        public readonly float Min, Max;
        private readonly ItemCategory[] _kinds;
        private readonly Func<ItemDefinition, float> _get;
        private readonly Action<ItemDefinition, float> _set;

        public ItemField(string name, string unit, string help, float min, float max, Func<ItemDefinition, float> get, Action<ItemDefinition, float> set,
            params ItemCategory[] kinds)
        {
            (Name, Unit, Help, Min, Max, _get, _set, _kinds) = (name, unit, help, min, max, get, set, kinds);
        }

        public bool IsFor(ItemDefinition item) => _kinds.Length == 0 || _kinds.Contains(item.Category);

        public float Get(ItemDefinition item) => _get(item);

        /// <summary>Puts the value inside the limits; something that is not a number changes nothing.</summary>
        public void Set(ItemDefinition item, float value)
        {
            if (!float.IsNaN(value))
            {
                _set(item, Mathf.Clamp(value, Min, Max));
            }
        }
    }

    /// <summary>What can be changed on an item that is no weapon and no ammo, and the words for it.</summary>
    public static class ItemFields
    {
        public static readonly ItemCategory[] Kinds =
        {
            ItemCategory.Medical, ItemCategory.Food, ItemCategory.Drink, ItemCategory.Armor, ItemCategory.Helmet, ItemCategory.Backpack,
            ItemCategory.Attachment, ItemCategory.Misc,
        };

        private static readonly ItemCategory[] Used = { ItemCategory.Medical, ItemCategory.Food, ItemCategory.Drink };

        private static float LongestUse => ItemCatalog.MaxUseTicks / (float)NetworkTimings.ServerTickRate;

        public static readonly IReadOnlyList<ItemField> All = new[]
        {
            new ItemField("Weight of one", "kg", null, 0f, ItemCatalog.MaxWeightGrams / 1000f, i => i.WeightGrams / 1000f, (i, v) => i.WeightGrams = Mathf.RoundToInt(v * 1000f)),
            new ItemField("In one place", "pieces", "How many fit in one field of the backpack.", 1f, 250f, i => i.MaxStack, (i, v) => i.MaxStack = Mathf.RoundToInt(v),
                ItemCategory.Medical, ItemCategory.Food, ItemCategory.Drink, ItemCategory.Misc),
            new ItemField("Using it takes", "seconds", "The player can walk meanwhile. Shooting stops it.", 0.1f, LongestUse, i => i.UseSeconds, (i, v) => i.UseSeconds = v, Used),
            new ItemField("Gives back", "health points", "A player has 100.", 0f, ItemCatalog.MaxHealCentiHp / 100, i => i.HealHp, (i, v) => i.HealHp = Mathf.RoundToInt(v), Used),
            new ItemField("Food", "%", "Of a full bar.", 0f, 100f, i => i.FoodPercent, (i, v) => i.FoodPercent = Mathf.RoundToInt(v), Used),
            new ItemField("Water", "%", "Of a full bar.", 0f, 100f, i => i.WaterPercent, (i, v) => i.WaterPercent = Mathf.RoundToInt(v), Used),
            new ItemField("Stops", "%", "Of the damage of a hit. Ammo that goes through vests lowers this.", 0f, 100f, i => i.ArmorPermille / 10f,
                (i, v) => i.ArmorPermille = Mathf.RoundToInt(v * 10f), ItemCategory.Armor, ItemCategory.Helmet),
            new ItemField("Lasts for", "health points", "It is broken after it stopped this much damage. 0 = it never breaks.", 0f, 100000f, i => i.MaxDurability,
                (i, v) => i.MaxDurability = Mathf.RoundToInt(v), ItemCategory.Armor, ItemCategory.Helmet),
            new ItemField("More places", string.Empty, "On top of what a player has without a backpack.", 0f, ItemCatalog.MaxExtraSlots, i => i.ExtraSlots,
                (i, v) => i.ExtraSlots = Mathf.RoundToInt(v), ItemCategory.Backpack),
            new ItemField("More weight", "kg", "On top of what a player can carry without a backpack.", 0f, ItemCatalog.MaxWeightGrams / 1000f, i => i.ExtraCarryGrams / 1000f,
                (i, v) => i.ExtraCarryGrams = Mathf.RoundToInt(v * 1000f), ItemCategory.Backpack),
        };

        public static IEnumerable<ItemField> For(ItemDefinition item) => All.Where(f => f.IsFor(item));

        public static bool IsUsed(ItemDefinition item) => Used.Contains(item.Category);

        public static string Kind(ItemCategory kind) => kind switch
        {
            ItemCategory.Medical => "Medicine",
            ItemCategory.Food => "Food",
            ItemCategory.Drink => "Drinks",
            ItemCategory.Armor => "Vests",
            ItemCategory.Helmet => "Helmets",
            ItemCategory.Backpack => "Backpacks",
            ItemCategory.Attachment => "Weapon parts",
            ItemCategory.Weapon => "Weapons",
            ItemCategory.Ammo => "Ammo",
            _ => "Other things",
        };

        /// <summary>The first part of the id, which is forever; it says the kind (<see cref="ItemDefinition.Id"/>).</summary>
        public static string Prefix(ItemCategory kind) => kind switch
        {
            ItemCategory.Medical => "med.",
            ItemCategory.Food => "food.",
            ItemCategory.Drink => "drink.",
            ItemCategory.Armor => "armor.",
            ItemCategory.Helmet => "helmet.",
            ItemCategory.Backpack => "backpack.",
            ItemCategory.Attachment => AttachmentDefinition.IdPrefix,
            ItemCategory.Weapon => "weapon.",
            ItemCategory.Ammo => "ammo.",
            _ => "misc.",
        };

        /// <summary>What one item is worth, in a line for the list.</summary>
        public static string Summary(ItemDefinition item)
        {
            var parts = new List<string>();
            Say(item.HealHp > 0, $"+{item.HealHp} health");
            Say(item.StopsBleeding, "stops bleeding");
            Say(item.FoodPercent > 0, $"+{item.FoodPercent} % food");
            Say(item.WaterPercent > 0, $"+{item.WaterPercent} % water");
            Say(item.ArmorPermille > 0, $"stops {item.ArmorPermille / 10f:0.#} %");
            Say(item.ExtraSlots > 0, $"+{item.ExtraSlots} places");
            Say(item.ExtraCarryGrams > 0, $"+{item.ExtraCarryGrams / 1000f:0.#} kg");
            return parts.Count > 0 ? string.Join(", ", parts) : $"{item.WeightGrams / 1000f:0.##} kg";

            void Say(bool so, string text)
            {
                if (so)
                {
                    parts.Add(text);
                }
            }
        }
    }
}
