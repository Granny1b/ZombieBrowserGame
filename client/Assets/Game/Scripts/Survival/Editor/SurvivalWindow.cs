using System;
using System.Collections.Generic;
using Game.DevTools.Editor;
using Game.Inventory;
using Game.Inventory.Editor;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Game.Survival.Editor
{
    /// <summary>
    /// Tools > Survival (ADR 023 S9): the rules of hunger, thirst, health coming back and bleeding, and what using each item
    /// does. Plain words, minutes, seconds, HP and percent (ADR 012); the rules are in <see cref="SurvivalEdits"/>. Every
    /// change has Undo and is saved at once.
    /// </summary>
    public sealed class SurvivalWindow : EditorWindow
    {
        private const string RulesTab = "Rules";
        private const string ConsumablesTab = "Things to use";

        [SerializeField] private string _tab = RulesTab;

        private VisualElement _tabs;
        private ScrollView _page;
        private Label _playing;
        private string _shown;

        [MenuItem("Tools/Survival", priority = 3)]
        public static void Open() => GetWindow<SurvivalWindow>("Survival");

        private void OnEnable()
        {
            minSize = new Vector2(620f, 480f);
            Undo.undoRedoPerformed += OnUndo;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndo;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
        }

        private void OnPlayModeChanged(PlayModeStateChange change) => Refresh();

        private void OnFocus()
        {
            // The Inspector or git may have changed something. Only then, or a click would lose what it points at.
            if (_page != null && SurvivalEdits.Signature() != _shown)
            {
                Refresh();
            }
        }

        private void OnUndo()
        {
            // A change is saved at once, so taking it back is too.
            var rules = SurvivalEdits.LoadRules();
            if (rules != null)
            {
                AssetDatabase.SaveAssetIfDirty(rules);
            }

            foreach (var item in SurvivalEdits.Consumables(ItemContentGenerator.LoadItems().Items))
            {
                AssetDatabase.SaveAssetIfDirty(item);
            }

            Refresh();
        }

        private void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingLeft = root.style.paddingRight = root.style.paddingTop = 8;
            _playing = new Label("The game is running. Stop it to change the survival rules.");
            _playing.style.color = ToolUi.Bad;
            root.Add(_playing);
            _tabs = new VisualElement();
            _tabs.style.flexDirection = FlexDirection.Row;
            _tabs.style.marginBottom = 6;
            root.Add(_tabs);
            _page = new ScrollView();
            _page.style.flexGrow = 1;
            root.Add(_page);
            var footer = ToolUi.Note("Players get changes after a new server build and a new web build, put online together.");
            footer.style.flexShrink = 0;
            footer.style.marginTop = 6;
            root.Add(footer);
            Refresh();
        }

        private void Refresh()
        {
            if (_page == null)
            {
                return;
            }

            var playing = EditorApplication.isPlayingOrWillChangePlaymode;
            _playing.style.display = playing ? DisplayStyle.Flex : DisplayStyle.None;
            _page.SetEnabled(!playing);
            var at = _page.scrollOffset;
            _shown = SurvivalEdits.Signature();
            _tabs.Clear();
            foreach (var tab in new[] { RulesTab, ConsumablesTab })
            {
                var button = ToolUi.Button(tab, () =>
                {
                    _tab = tab;
                    Refresh();
                }, primary: tab == _tab);
                _tabs.Add(button);
            }

            _page.Clear();
            if (_tab == ConsumablesTab)
            {
                ShowConsumables();
            }
            else
            {
                ShowRules();
            }

            _page.schedule.Execute(() => _page.scrollOffset = at);
        }

        // ------------------------------------------------------------------ rules

        private void ShowRules()
        {
            var rules = SurvivalEdits.LoadRules();
            if (rules == null)
            {
                _page.Add(ToolUi.Note("There are no survival rules yet."));
                _page.Add(ToolUi.Button("Make them with the starting values", () =>
                {
                    if (SurvivalEdits.EnsureRules() == null)
                    {
                        Debug.LogWarning("[Survival] the rules could not be made: see the warning above.");
                    }

                    Refresh();
                }, primary: true));
                return;
            }

            var numbers = SurvivalEdits.Read(rules);
            var section = ToolUi.Section("Hunger, thirst, health and bleeding",
                "How fast food and water run out, what being empty costs, when health comes back, and bleeding.");
            foreach (var row in SurvivalEdits.Rules)
            {
                section.Add(RuleField(rules, row, row.Get(numbers)));
            }

            _page.Add(section);
            var meaning = ToolUi.Note(SurvivalEdits.Explain(numbers));
            meaning.style.marginTop = 6;
            _page.Add(meaning);
            var problems = new VisualElement();
            ToolUi.ShowProblems(problems, numbers.Validate(), "The rules are fine.");
            _page.Add(problems);
            _page.Add(ToolUi.Button("Back to the starting values", () =>
            {
                if (EditorUtility.DisplayDialog("Survival", "Put every rule back to its starting value?", "Yes", "No"))
                {
                    Change(rules, "Survival rules: starting values", () => SurvivalEdits.Write(SurvivalNumbers.Default, rules));
                }
            }));
        }

        private VisualElement RuleField(Object rules, RuleRow row, float value)
        {
            VisualElement control;
            if (row.Whole)
            {
                var field = new IntegerField { value = (int)value, isDelayed = true };
                field.RegisterValueChangedCallback(e => SetRule(rules, row, e.newValue));
                control = field;
            }
            else
            {
                var field = new FloatField { value = value, isDelayed = true };
                field.RegisterValueChangedCallback(e => SetRule(rules, row, e.newValue));
                control = field;
            }

            control.style.width = 90;
            return ToolUi.Field(row.Name, control, row.Unit, row.Tooltip);
        }

        private void SetRule(Object rules, RuleRow row, float value) =>
            Change(rules, "Survival rule: " + row.Name, () =>
            {
                var numbers = SurvivalEdits.Read(rules);
                row.Set(numbers, value);
                SurvivalEdits.Write(numbers, rules);
            });

        // ------------------------------------------------------------------ consumables

        private void ShowConsumables()
        {
            var items = SurvivalEdits.Consumables(ItemContentGenerator.LoadItems().Items);
            if (items.Count == 0)
            {
                _page.Add(ToolUi.Note("No item can be used yet. Run Tools > Setup > Create Item Content."));
                return;
            }

            var problems = new List<string>();
            foreach (var item in items)
            {
                problems.AddRange(SurvivalEdits.Problems(item));
                var name = string.IsNullOrEmpty(item.DisplayName) ? item.Id : item.DisplayName;
                var section = ToolUi.Section(name, SurvivalEdits.Describe(item));

                var usable = new Toggle { value = item.Usable };
                usable.RegisterValueChangedCallback(e => Change(item, name + ": can be used", () => item.Usable = e.newValue));
                section.Add(ToolUi.Field("Can be used", usable, null, "Right-click in the inventory or a quick key uses it."));

                var seconds = new FloatField { value = item.UseSeconds, isDelayed = true };
                seconds.style.width = 90;
                seconds.RegisterValueChangedCallback(e =>
                    Change(item, name + ": use time", () => SurvivalEdits.SetUseSeconds(item, e.newValue)));
                section.Add(ToolUi.Field("Takes", seconds, "seconds (at least 0.1 when it does something)",
                    "Walking is fine; shooting, reloading or switching weapons stops it."));

                var heal = new IntegerField { value = item.HealHp, isDelayed = true };
                heal.style.width = 90;
                heal.RegisterValueChangedCallback(e => Change(item, name + ": heal", () => SurvivalEdits.SetHealHp(item, e.newValue)));
                section.Add(ToolUi.Field("Gives back", heal, "HP"));

                var bleeding = new Toggle { value = item.StopsBleeding };
                bleeding.RegisterValueChangedCallback(e =>
                    Change(item, name + ": stops bleeding", () => SurvivalEdits.SetStopsBleeding(item, e.newValue)));
                section.Add(ToolUi.Field("Stops bleeding", bleeding));

                var food = new IntegerField { value = item.FoodPercent, isDelayed = true };
                food.style.width = 90;
                food.RegisterValueChangedCallback(e => Change(item, name + ": food", () => SurvivalEdits.SetFoodPercent(item, e.newValue)));
                section.Add(ToolUi.Field("Food", food, "% of a full bar"));

                var water = new IntegerField { value = item.WaterPercent, isDelayed = true };
                water.style.width = 90;
                water.RegisterValueChangedCallback(e =>
                    Change(item, name + ": water", () => SurvivalEdits.SetWaterPercent(item, e.newValue)));
                section.Add(ToolUi.Field("Water", water, "% of a full bar"));
                _page.Add(section);
            }

            var host = new VisualElement();
            ToolUi.ShowProblems(host, problems, "Every item is fine.");
            _page.Insert(0, host);
            _page.Add(ToolUi.Note("New items are made in Tools > Setup > Create Item Content; loot lists are in the Loot Editor."));
        }

        // ------------------------------------------------------------------ changes

        private void Change(Object target, string what, Action action)
        {
            if (target == null || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return;
            }

            Undo.RecordObject(target, what);
            action();
            EditorUtility.SetDirty(target);
            AssetDatabase.SaveAssetIfDirty(target);
            Refresh();
        }
    }
}
