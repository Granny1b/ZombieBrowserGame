using System;
using System.Linq;
using Game.DevTools.Editor;
using Game.Inventory.Editor;
using Game.Inventory.Match;
using UnityEngine.UIElements;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>In which loot lists the weapon is. The shares themselves are changed in the Loot Editor.</summary>
    internal sealed class LootTab : WeaponTab
    {
        private int _level = LootWords.Levels.Length;

        public LootTab(WeaponCreatorWindow window)
            : base(window)
        {
        }

        protected override void Build()
        {
            var page = Scroll();
            var tables = ItemContentGenerator.FindTables();
            var listed = tables.Where(t => t.Rows.Any(r => r.Id == Weapon.Id)).ToList();
            var found = ToolUi.Section("Where players find it", "How often one look in such a place gives this weapon.");
            if (listed.Count == 0)
            {
                var nowhere = new Label("It is in no loot list, so nobody can find it yet.");
                nowhere.style.color = ToolUi.Bad;
                found.Add(nowhere);
            }
            else
            {
                found.Add(Line("Loot list", LootWords.Level, null));
                foreach (var table in listed)
                {
                    found.Add(Line(LootWords.Table(table.Id), level => $"{Share(table, level):0.##} %",
                        ToolUi.Button("Open in the Loot Editor", () => LootEditorWindow.Open(table.Id))));
                }
            }

            page.Add(found);

            var others = tables.Except(listed).ToList();
            if (others.Count == 0)
            {
                return;
            }

            var add = ToolUi.Section("Add it to a loot list", "It starts with 5 % in one kind of area. Change that in the Loot Editor.");
            var levels = Enumerable.Range(1, LootWords.Levels.Length).ToArray();
            var where = Dropdown(levels, LootWords.Level, level => _level = level);
            where.SetValueWithoutNotify(where.choices[_level - 1]);
            add.Add(ToolUi.Field("Kind of area", where));
            foreach (var table in others)
            {
                var button = ToolUi.Button("Add to " + LootWords.Table(table.Id), () =>
                {
                    WeaponCreatorWindow.Try(() => WeaponCreation.AddToLoot(table, Weapon, _level));
                    Window.Reload();
                });
                button.style.width = 260;
                button.style.marginTop = 2;
                add.Add(button);
            }

            page.Add(add);
        }

        /// <summary>Percent for one level (1 to 4); a list can name the weapon more than once.</summary>
        private float Share(LootTableDefinition table, int level) =>
            Enumerable.Range(0, table.Rows.Length).Where(row => table.Rows[row].Id == Weapon.Id).Sum(row => LootTableEdits.Percent(table, level, row + 1));

        private static VisualElement Line(string name, Func<int, string> cell, VisualElement end)
        {
            var first = new Label(name);
            first.style.width = 170;
            var row = ToolUi.Row(first);
            row.style.marginBottom = 2;
            for (var level = 1; level <= LootWords.Levels.Length; level++)
            {
                var label = new Label(cell(level));
                label.style.width = 100;
                row.Add(label);
            }

            if (end != null)
            {
                row.Add(end);
            }

            return row;
        }
    }
}
