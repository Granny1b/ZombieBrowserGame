using System;
using System.Collections.Generic;
using System.Linq;
using Game.Inventory.Match;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace Game.Inventory.Editor
{
    /// <summary>The "Add..." list of a loot table, with a search field: items by kind, and other tables.</summary>
    public sealed class LootItemDropdown : AdvancedDropdown
    {
        private sealed class Choice : AdvancedDropdownItem
        {
            public readonly string Id;

            public Choice(string id, string name) : base(name) => Id = id;
        }

        private static readonly (ItemCategory Category, string Name)[] Kinds =
        {
            (ItemCategory.Weapon, "Weapons"), (ItemCategory.Ammo, "Ammo"), (ItemCategory.Armor, "Armor"), (ItemCategory.Helmet, "Helmets"),
            (ItemCategory.Backpack, "Backpacks"), (ItemCategory.Medical, "Medical"), (ItemCategory.Food, "Food"),
            (ItemCategory.Drink, "Drinks"), (ItemCategory.Attachment, "Parts for weapons"), (ItemCategory.Misc, "Other things"),
        };

        private readonly IReadOnlyList<ItemDefinition> _items;
        private readonly IReadOnlyList<LootTableDefinition> _tables;
        private readonly Action<string> _add;

        /// <param name="items">Items that can be added.</param>
        /// <param name="tables">Tables that can be linked.</param>
        /// <param name="add">Gets the id of what was chosen.</param>
        public LootItemDropdown(IReadOnlyList<ItemDefinition> items, IReadOnlyList<LootTableDefinition> tables, Action<string> add)
            : base(new AdvancedDropdownState())
        {
            _items = items;
            _tables = tables;
            _add = add;
            minimumSize = new Vector2(260f, 320f);
        }

        protected override AdvancedDropdownItem BuildRoot()
        {
            var root = new AdvancedDropdownItem("Add to this list");
            foreach (var (category, name) in Kinds)
            {
                AddGroup(root, name, _items.Where(i => i.Category == category).Select(i => new Choice(i.Id, LootWords.Item(i))));
            }

            AddGroup(root, "Something from another list", _tables.Select(t => new Choice(t.Id, LootWords.Table(t.Id))));
            return root;
        }

        private static void AddGroup(AdvancedDropdownItem root, string name, IEnumerable<Choice> choices)
        {
            var group = new AdvancedDropdownItem(name);
            foreach (var choice in choices.OrderBy(c => c.name, StringComparer.OrdinalIgnoreCase))
            {
                group.AddChild(choice);
            }

            if (group.children.Any())
            {
                root.AddChild(group);
            }
        }

        protected override void ItemSelected(AdvancedDropdownItem item)
        {
            if (item is Choice choice)
            {
                _add(choice.Id);
            }
        }
    }
}
