using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.DevTools.Editor;
using Game.Inventory.Match;
using Game.Inventory.Server;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.Inventory.Editor
{
    /// <summary>
    /// "What drops": the loot tables on the left, the open one on the right as percentages per area, and what a player would
    /// find. Every change is saved at once and can be undone. The arithmetic is in <see cref="LootTableEdits"/>,
    /// <see cref="LootShares"/> and <see cref="LootOdds"/>.
    /// </summary>
    internal sealed class LootTablesTab
    {
        private const float NameWidth = 210f, LevelWidth = 92f;

        private readonly LootEditorWindow _window;
        private readonly VisualElement _list = new VisualElement();
        private readonly VisualElement _question = new VisualElement();
        private readonly VisualElement _problems = new VisualElement();
        private readonly ScrollView _detail = new ScrollView(ScrollViewMode.Vertical);

        /// <summary>Puts the values of the table in the fields that are on the screen, so typing does not lose the focus.</summary>
        private readonly List<Action> _show = new List<Action>();

        private LootTableDefinition[] _tables = Array.Empty<LootTableDefinition>();
        private LootTableDefinition _table;
        private ItemCatalogDefinition _items;

        /// <summary>The rules of the items, null when the item list itself is broken.</summary>
        private ItemCatalog _rules;

        private bool _isFine;
        private string _shown = string.Empty;
        private VisualElement _odds, _visits;

        public LootTablesTab(LootEditorWindow window)
        {
            _window = window;
            var left = new VisualElement();
            left.style.width = 200;
            left.style.flexShrink = 0;
            left.style.marginRight = 8;
            var lists = ToolUi.Section("Loot lists", "A list says what a place can give. Spots on the map use one.");
            lists.Add(_list);
            left.Add(lists);
            left.Add(_question);

            var right = new VisualElement();
            right.style.flexGrow = 1;
            right.style.flexShrink = 1;
            right.style.minWidth = 0;
            _problems.style.flexShrink = 0;
            _problems.style.marginBottom = 8;
            _detail.style.flexGrow = 1;
            right.Add(_problems);
            right.Add(_detail);

            Root = new VisualElement();
            Root.style.flexDirection = FlexDirection.Row;
            Root.style.flexGrow = 1;
            Root.style.minHeight = 0;
            Root.Add(left);
            Root.Add(right);
        }

        public VisualElement Root { get; }

        /// <summary>Reads everything again.</summary>
        public void Refresh()
        {
            var before = _table;
            _tables = ItemContentGenerator.FindTables();
            if (_table == null || _table.Id != _window.TableId || !_tables.Contains(_table))
            {
                _table = _tables.FirstOrDefault(t => t.Id == _window.TableId) ?? _tables.FirstOrDefault();
            }

            if (_table != before)
            {
                _question.Clear(); // it was about the other list
            }

            BuildList();
            BuildDetail();
        }

        /// <summary>The items as they are now: the Weapon Creator adds to them while this window is open.</summary>
        private void LoadRules()
        {
            WeaponCatalog weapons;
            (_items, weapons) = ItemContentGenerator.LoadItems();
            _rules = _items != null && weapons != null && _items.Validate(weapons).Count == 0 ? new ItemCatalog(_items.Bake(weapons)) : null;
        }

        /// <summary>True when somebody else changed a table, an item or a weapon since it was shown here.</summary>
        public bool IsOutOfDate() => _shown != Fingerprint(ItemContentGenerator.FindTables());

        private static string Fingerprint(IEnumerable<LootTableDefinition> tables)
        {
            var (items, weapons) = ItemContentGenerator.LoadItems();
            return string.Join("\n", tables.Cast<ScriptableObject>()
                .Concat(items != null ? items.Items : Array.Empty<ScriptableObject>())
                .Concat(weapons != null ? weapons.Weapons : Array.Empty<ScriptableObject>())
                .Where(asset => asset != null).Select(asset => JsonUtility.ToJson(asset)));
        }

        // ------------------------------------------------------------------ the lists

        private void BuildList()
        {
            _list.Clear();
            foreach (var table in _tables)
            {
                var spots = _window.Spots.All.Count(s => s.TableId == table.Id);
                var dot = new VisualElement();
                dot.style.width = dot.style.height = 10;
                dot.style.marginRight = 6;
                dot.style.backgroundColor = LootWords.Colour(table.Id);
                ToolUi.Round(dot, 5);
                var name = new Label(LootWords.Table(table.Id) + (IsThereTwice(table) ? $" (file: {table.name})" : string.Empty));
                name.style.whiteSpace = WhiteSpace.Normal;
                name.style.flexShrink = 1;
                name.style.flexGrow = 1;
                name.style.unityFontStyleAndWeight = table == _table ? FontStyle.Bold : FontStyle.Normal;
                var count = new Label(spots == 1 ? "1 spot" : $"{spots} spots");
                count.style.color = ToolUi.Muted;
                var row = ToolUi.Row(dot, name, count);
                row.tooltip = "How many spots of the open map use this list.";
                row.style.paddingLeft = row.style.paddingRight = 6;
                row.style.minHeight = 24;
                ToolUi.Round(row, 3);
                ToolUi.Border(row, table == _table ? ToolUi.Accent : Color.clear);
                row.RegisterCallback<ClickEvent>(_ => Select(table));
                _list.Add(row);
            }

            var buttons = ToolUi.Row(ToolUi.Button("New", AskForNew), ToolUi.Button("Make a copy", AskForCopy));
            buttons.style.marginTop = 8;
            _list.Add(buttons);
            if (_table == null)
            {
                return;
            }

            // A list that is there twice (a file copied by hand) breaks all loot: one of the two must be possible to delete.
            if (ItemContentGenerator.StarterTables.Contains(_table.Id) && !IsThereTwice(_table))
            {
                _list.Add(ToolUi.Note("This list belongs to the game: you can empty it, but not delete it."));
            }
            else
            {
                _list.Add(ToolUi.Button("Delete", Delete));
            }
        }

        private bool IsThereTwice(LootTableDefinition table) => _tables.Count(t => t.Id == table.Id) > 1;

        private void Select(LootTableDefinition table)
        {
            _table = table;
            _window.TableId = table.Id;
            _question.Clear();
            Refresh();
        }

        private void AskForNew() => LootNameQuestion.Ask(_question, "A new list", "Make it", string.Empty,
            id => Select(LootTableEdits.Create(id)));

        private void AskForCopy()
        {
            var source = _table;
            if (source != null)
            {
                LootNameQuestion.Ask(_question, $"A copy of {LootWords.Table(source.Id)}", "Make it", LootWords.Table(source.Id) + " 2",
                    id => Select(LootTableEdits.Create(id, source)));
            }
        }

        private void Delete()
        {
            var name = LootWords.Table(_table.Id);
            var users = IsThereTwice(_table)
                ? new List<string>()
                : LootTableEdits.UsersOf(_table.Id, _tables, _window.Spots.All, LootLayout.All());
            if (users.Count > 0)
            {
                EditorUtility.DisplayDialog($"{name} is still used", $"You cannot delete it, because:\n\n- {string.Join("\n- ", users)}.", "OK");
                return;
            }

            if (EditorUtility.DisplayDialog($"Delete {name}?",
                    "Ctrl+Z does not bring it back. The file goes to the Recycle Bin of your PC.", "Delete", "Keep it"))
            {
                AssetDatabase.MoveAssetToTrash(AssetDatabase.GetAssetPath(_table));
                _table = null;
                Refresh();
            }
        }

        // ------------------------------------------------------------------ one list

        private void BuildDetail()
        {
            LoadRules();
            _show.Clear();
            _detail.Clear();
            _odds = _visits = null;
            if (_table != null && _rules != null)
            {
                _detail.Add(BuildFinds());
                _detail.Add(BuildRows());
                _detail.Add(BuildResult());
            }

            ShowValues();
        }

        private void ShowValues()
        {
            LoadRules();
            _shown = Fingerprint(_tables);
            var problems = ItemContentGenerator.LootProblems();
            _isFine = problems.Count == 0;
            ToolUi.ShowProblems(_problems, problems.Select(p => LootWords.Plain(p, _tables, _items)).ToList(), "All loot lists are fine.");
            if (!_isFine)
            {
                _problems.Add(ToolUi.Note("Until this is fixed, no server can be built: the whole map would be without loot."));
            }

            foreach (var show in _show)
            {
                show();
            }

            ShowOdds();
        }

        /// <param name="newRows">True when rows came or went, so the fields must be made again.</param>
        private void Change(string what, Action edit, bool newRows = false)
        {
            Undo.RecordObject(_table, what);
            edit();
            EditorUtility.SetDirty(_table);
            AssetDatabase.SaveAssetIfDirty(_table);
            if (newRows)
            {
                BuildDetail();
            }
            else
            {
                ShowValues();
            }
        }

        private VisualElement BuildFinds()
        {
            var table = _table;
            var box = ToolUi.Section(LootWords.Table(table.Id), "The game picks this many times from the list below when it fills a spot.");
            box.Add(ToolUi.Field("How many finds per visit", Range(0, LootCatalog.MaxRollsLimit, string.Empty,
                () => (table.MinRolls, table.MaxRolls), (min, max) => (table.MinRolls, table.MaxRolls) = (min, max))));
            return box;
        }

        private VisualElement BuildRows()
        {
            var box = ToolUi.Section("What one find is",
                "Percent for each of the four kinds of area. A column is always 100 % together: what you add is taken from Nothing first, " +
                "then from the others.");
            var head = ToolUi.Row(Cell(new Label("Click an area to see what it gives:"), NameWidth));
            for (var level = 1; level <= LootCatalog.TierCount; level++)
            {
                var mine = level;
                var button = ToolUi.Button(LootWords.Level(level), () => OpenLevel(mine), primary: level == _window.Level);
                button.style.width = LevelWidth - 8;
                button.style.marginLeft = button.style.marginRight = 4;
                button.style.paddingLeft = button.style.paddingRight = 2;
                head.Add(button);
            }

            head.style.marginBottom = 6;
            box.Add(head);

            box.Add(BuildRow(LootShares.Nothing, null, "Nothing", null));
            for (var i = 0; i < _table.Rows.Length; i++)
            {
                var row = _table.Rows[i];
                var item = _items.Items.FirstOrDefault(d => d != null && d.Id == row.Id);
                box.Add(BuildRow(i + 1, row, LootWords.Row(row.Id, _items), item));
            }

            Button add = null;
            add = ToolUi.Button("Add...", () => OpenAdd(add.worldBound), "Add an item, or something from another list.", primary: true);
            var copy = ToolUi.Button("Copy this area to all areas", CopyLevel, $"Gives all four areas the numbers of {LootWords.Level(_window.Level)}.");
            var buttons = ToolUi.Row(add, copy);
            buttons.style.marginTop = 8;
            box.Add(buttons);
            return box;
        }

        private VisualElement BuildRow(int entry, LootTableDefinition.Row row, string name, ItemDefinition item)
        {
            var label = new Label(name);
            label.style.whiteSpace = WhiteSpace.Normal;
            label.style.flexShrink = 1;
            label.style.unityFontStyleAndWeight = row == null ? FontStyle.Italic : FontStyle.Normal;
            var icon = new Image { sprite = IconOf(item), scaleMode = ScaleMode.ScaleToFit };
            icon.style.width = 30;
            icon.style.height = 22;
            icon.style.marginRight = 6;
            icon.style.flexShrink = 0;
            var line = ToolUi.Row(Cell(ToolUi.Row(icon, label), NameWidth));
            line.style.minHeight = 32;
            var both = new VisualElement();
            both.style.borderTopWidth = 1;
            both.style.borderTopColor = ToolUi.Line;
            both.style.paddingTop = both.style.paddingBottom = 2;
            both.Add(line);
            for (var level = 1; level <= LootCatalog.TierCount; level++)
            {
                line.Add(PercentCell(level, entry));
            }

            if (row == null)
            {
                return both;
            }

            var remove = ToolUi.Button("Remove", () => Remove(entry - 1, name), "Take this line out of the list. Its share becomes Nothing.");
            remove.style.marginLeft = 6;
            line.Add(remove);
            if (item != null)
            {
                var found = ToolUi.Row(Word("How many"));
                found.style.marginLeft = 26;
                both.Add(found);
                found.Add(Range(1, LootCatalog.MaxAmountLimit, string.Empty, () => (row.MinAmount, row.MaxAmount),
                    (min, max) => (row.MinAmount, row.MaxAmount) = (min, max)));
                var rules = _rules[_rules.IndexOf(item.Id)];
                if (rules.MagazineSize > 0 || row.MaxFillPermille > 0)
                {
                    found.Add(Word("Rounds in the magazine"));
                    found.Add(Range(0, 100, "%", () => (row.MinFillPermille / 10, row.MaxFillPermille / 10),
                        (min, max) => (row.MinFillPermille, row.MaxFillPermille) = (min * 10, max * 10)));
                }

                if (rules.MaxDurability > 0)
                {
                    found.Add(Word("Condition"));
                    found.Add(Range(0, 100, "%", () => (row.MinConditionPermille / 10, row.MaxConditionPermille / 10),
                        (min, max) => (row.MinConditionPermille, row.MaxConditionPermille) = (min * 10, max * 10)));
                }
            }

            return both;
        }

        private VisualElement PercentCell(int level, int entry)
        {
            var table = _table;
            var field = new FloatField { isDelayed = true, formatString = "0.##" };
            field.style.width = LevelWidth - 28;
            field.RegisterValueChangedCallback(e =>
                Change("Change a loot percent", () => LootTableEdits.SetPercent(table, level, entry, e.newValue)));
            var bar = Bar(entry == LootShares.Nothing ? ToolUi.Muted : ToolUi.Accent, LevelWidth - 12, 3, out var fill);
            bar.style.marginLeft = 3;
            var cell = new VisualElement();
            cell.Add(ToolUi.Row(field, new Label("%")));
            cell.Add(bar);
            _show.Add(() =>
            {
                var percent = LootTableEdits.Percent(table, level, entry);
                field.SetValueWithoutNotify(Mathf.Round(percent * 100f) / 100f);
                field.style.opacity = percent > 0f ? 1f : 0.5f;
                fill.style.width = Length.Percent(percent);
                if (entry == LootShares.Nothing)
                {
                    // Without another line there is nobody to give the rest to, so the field would jump back to 100.
                    field.SetEnabled(percent < 100f);
                    cell.tooltip = percent < 100f ? null : "Give an item a percentage first. What is left over is Nothing.";
                }
            });
            return Cell(cell, LevelWidth);
        }

        /// <summary>Two whole numbers "from - to". The other one follows when they would cross.</summary>
        private VisualElement Range(int lowest, int highest, string unit, Func<(int Min, int Max)> get, Action<int, int> set)
        {
            var from = new IntegerField { isDelayed = true };
            var to = new IntegerField { isDelayed = true };
            from.style.width = to.style.width = 44;
            from.RegisterValueChangedCallback(e => Change("Change loot numbers", () =>
            {
                var min = Mathf.Clamp(e.newValue, lowest, highest);
                set(min, Mathf.Max(min, get().Max));
            }));
            to.RegisterValueChangedCallback(e => Change("Change loot numbers", () =>
            {
                var max = Mathf.Clamp(e.newValue, lowest, highest);
                set(Mathf.Min(get().Min, max), max);
            }));
            _show.Add(() =>
            {
                var (min, max) = get();
                from.SetValueWithoutNotify(min);
                to.SetValueWithoutNotify(max);
            });
            return ToolUi.Row(from, new Label("to"), to, new Label(unit));
        }

        private void OpenLevel(int level)
        {
            _window.Level = level;
            BuildDetail();
        }

        private void CopyLevel()
        {
            var level = _window.Level;
            if (EditorUtility.DisplayDialog($"Copy {LootWords.Level(level)} to all areas?",
                    "The percentages of the other three areas are replaced. Ctrl+Z brings them back.", "Copy", "Cancel"))
            {
                Change("Copy a loot area", () => LootTableEdits.CopyLevelToAll(_table, level));
            }
        }

        private void OpenAdd(Rect button)
        {
            LoadRules();
            if (_rules == null)
            {
                Refresh();
                return;
            }

            var used = new HashSet<string>(_table.Rows.Select(r => r.Id));
            var items = _items.Items.Where(i => i != null && !used.Contains(i.Id)).ToList();
            var tables = _tables.Where(t => !used.Contains(t.Id) && LootTableEdits.CanLink(_tables, _table.Id, t.Id)).ToList();
            new LootItemDropdown(items, tables, id => Change("Add to a loot list", () =>
                    LootTableEdits.AddRow(_table, id, LootWords.IsTable(id) ? null : _rules[_rules.IndexOf(id)], _window.Level), true))
                .Show(button);
        }

        private void Remove(int row, string name)
        {
            if (EditorUtility.DisplayDialog($"Remove {name}?",
                    $"{LootWords.Table(_table.Id)} does not give it any more, in no area. Ctrl+Z brings it back.", "Remove", "Keep it"))
            {
                Change("Remove from a loot list", () => LootTableEdits.RemoveRow(_table, row), true);
            }
        }

        // ------------------------------------------------------------------ what comes out

        private VisualElement BuildResult()
        {
            var box = ToolUi.Section($"What a player finds in one visit: {LootWords.Level(_window.Level)}",
                "Calculated from the numbers above, for a spot that is full.");
            _odds = new VisualElement();
            box.Add(_odds);
            var roll = ToolUi.Button("Try 10 visits", TryVisits, "Rolls the dice ten times, as the game does.");
            roll.style.marginTop = 8;
            roll.style.alignSelf = Align.FlexStart;
            box.Add(roll);
            _visits = new VisualElement();
            _visits.style.marginTop = 4;
            box.Add(_visits);
            return box;
        }

        private void ShowOdds()
        {
            if (_odds == null)
            {
                return;
            }

            _odds.Clear();
            _visits.Clear();
            if (!_isFine)
            {
                _odds.Add(ToolUi.Note("Fix the problems above first."));
                return;
            }

            var chances = LootOdds.Of(LootTableDefinition.Bake(_tables), _table.Id, _window.Level, out var empty);
            _odds.Add(OddsRow("Nothing at all", null, empty, string.Empty, ToolUi.Muted));
            foreach (var chance in chances)
            {
                var item = _items.Items[_rules.IndexOf(chance.ItemId)];
                _odds.Add(OddsRow(LootWords.Item(item), item, chance.PerVisit, $"{chance.Average:0.##} on average", ToolUi.Accent));
            }
        }

        private static VisualElement OddsRow(string name, ItemDefinition item, double chance, string average, Color colour)
        {
            var icon = new Image { sprite = IconOf(item), scaleMode = ScaleMode.ScaleToFit };
            icon.style.width = 24;
            icon.style.height = 18;
            icon.style.marginRight = 6;
            var percent = new Label(chance > 0.0 && chance < 0.001 ? "below 0.1 %" : $"{100.0 * chance:0.#} %");
            percent.style.unityTextAlign = TextAnchor.MiddleRight;
            var bar = Bar(colour, 180, 10, out var fill);
            fill.style.width = Length.Percent((float)(100.0 * chance));
            var often = new Label(chance > 0.0 && chance < 0.5 ? $"1 of {Math.Round(1.0 / chance)} visits" : string.Empty);
            often.style.color = ToolUi.Muted;
            var amount = new Label(average);
            amount.style.color = ToolUi.Muted;
            var row = ToolUi.Row(icon, Cell(new Label(name), 170), bar, Cell(percent, 80), Cell(often, 110), amount);
            row.style.height = 21;
            return row;
        }

        private void TryVisits()
        {
            _visits.Clear();
            if (!_isFine)
            {
                return;
            }

            var loot = new LootCatalog(_rules, LootTableDefinition.Bake(_tables));
            var secret = (ulong)DateTime.Now.Ticks;
            for (var visit = 0; visit < 10; visit++)
            {
                var found = loot.Roll(_table.Id, _window.Level, LootSeed.Of(secret, 0, visit));
                var text = found.Count == 0
                    ? "nothing"
                    : string.Join(", ", found.Select(f => LootWords.Found(f, _items.Items[f.Item], _rules[f.Item])));
                var line = new Label($"Visit {visit + 1}: {text}");
                line.style.whiteSpace = WhiteSpace.Normal;
                _visits.Add(line);
            }
        }

        // ------------------------------------------------------------------ small parts

        private static VisualElement Cell(VisualElement content, float width)
        {
            var cell = new VisualElement();
            cell.style.width = width;
            cell.style.flexShrink = 0;
            cell.style.paddingRight = 6;
            cell.Add(content);
            return cell;
        }

        private static Label Word(string text)
        {
            var word = new Label(text);
            word.style.color = ToolUi.Muted;
            word.style.marginLeft = 10;
            word.style.flexShrink = 0;
            return word;
        }

        private static VisualElement Bar(Color colour, float width, float height, out VisualElement fill)
        {
            var bar = new VisualElement();
            bar.style.width = width;
            bar.style.height = height;
            bar.style.flexShrink = 0;
            bar.style.backgroundColor = ToolUi.Line;
            ToolUi.Round(bar, height / 2f);
            fill = new VisualElement();
            fill.style.height = height;
            fill.style.backgroundColor = colour;
            ToolUi.Round(fill, height / 2f);
            bar.Add(fill);
            return bar;
        }

        /// <summary>The icon of the inventory screen. Only on the owner's PC: the icons are not in git.</summary>
        private static Sprite IconOf(ItemDefinition item)
        {
            var entry = item != null ? AssetRegistry.Resolve(item.IconId, null) : null;
            return entry != null && entry.Prefab != null && entry.Prefab.TryGetComponent<UnityEngine.UI.Image>(out var image) ? image.sprite : null;
        }
    }
}
