using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Game.DevTools.Editor;
using Game.Inventory.Match;
using Game.Net;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Game.Inventory.Editor
{
    /// <summary>
    /// "Spots on the map": the loot spots of the open scene. What is selected here is what is selected in Unity, both ways. New
    /// spots are always their own empty object under "Loot" (ADR 012 E3).
    /// </summary>
    internal sealed class LootSpotsTab
    {
        private const string Different = "(different)";
        private const int StartCrateSlots = 8;
        private const float WidestSpread = 20f;

        private readonly LootEditorWindow _window;
        private readonly LootSceneOverlay _overlay;

        /// <summary>The settings the next new spot gets.</summary>
        private readonly LootLayout.Spot _new = new LootLayout.Spot();

        private readonly List<LootSpot> _placed = new List<LootSpot>();
        private readonly VisualElement _map = new VisualElement();
        private readonly VisualElement _noMap = new VisualElement();
        private readonly VisualElement _settings = new VisualElement();
        private readonly VisualElement _question = new VisualElement();
        private readonly VisualElement _problems = new VisualElement();
        private readonly Label _title = new Label();
        private readonly Label _saved = new Label();
        private readonly ListView _list;
        private readonly Button _place;

        private LootTableDefinition[] _tables = Array.Empty<LootTableDefinition>();
        private List<LootSpot> _shown = new List<LootSpot>();
        private string _filter = string.Empty;
        private string _seen = string.Empty;
        private string _scenePath = string.Empty;

        public LootSpotsTab(LootEditorWindow window)
        {
            _window = window;
            _overlay = new LootSceneOverlay(() => All, Pick, Place, StopPlacing);
            Root = new VisualElement();
            Root.style.flexGrow = 1;
            Root.style.minHeight = 0;
            Root.Add(_noMap);
            Root.Add(_map);
            _map.style.flexGrow = 1;
            _map.style.minHeight = 0;

            _title.style.flexGrow = 1;
            _title.style.fontSize = 13;
            _title.style.unityFontStyleAndWeight = FontStyle.Bold;
            _saved.style.marginRight = 8;
            var top = ToolUi.Row(_title, _saved, ToolUi.Button("Save the map", Save, "Saves the scene, and the spots with it.", primary: true));
            top.style.marginBottom = 8;
            top.style.flexShrink = 0;
            _map.Add(top);

            var search = new ToolbarSearchField { tooltip = "Find spots by name, by what drops or by area." };
            search.style.width = StyleKeyword.Auto;
            search.style.flexShrink = 0;
            search.style.marginBottom = 4;
            search.RegisterValueChangedCallback(e =>
            {
                _filter = e.newValue ?? string.Empty;
                ShowList();
                ShowSelection();
            });
            _list = new ListView
            {
                fixedItemHeight = 22, selectionType = SelectionType.Multiple, makeItem = MakeRow, bindItem = BindRow,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly, itemsSource = _shown,
            };
            _list.style.flexGrow = 1;
            _list.style.minHeight = 0;
            _list.selectionChanged += OnListSelection;
            _list.itemsChosen += _ => Frame();
            _place = ToolUi.Button("Place new spots", TogglePlacing, "Then click on the ground in the Scene view. Escape ends it.", primary: true);
            var buttons = ToolUi.Row(_place, ToolUi.Button("Check all spots", Check, "Looks for spots that would give nothing."));
            buttons.style.flexShrink = 0;
            buttons.style.marginTop = 6;
            var left = new VisualElement();
            left.style.width = Length.Percent(52f);
            left.style.marginRight = 8;
            left.Add(search);
            left.Add(HeadRow());
            left.Add(_list);
            left.Add(buttons);

            var right = new ScrollView(ScrollViewMode.Vertical);
            right.style.flexGrow = 1;
            right.style.flexShrink = 1;
            right.style.flexBasis = 0;
            right.Add(_settings);
            right.Add(_question);
            right.Add(_problems);

            var columns = new VisualElement();
            columns.style.flexDirection = FlexDirection.Row;
            columns.style.flexGrow = 1;
            columns.style.minHeight = 0;
            columns.Add(left);
            columns.Add(right);
            _map.Add(columns);
            Root.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode == KeyCode.Escape)
                {
                    StopPlacing();
                }
            });
            Root.schedule.Execute(ShowSaved).Every(500);
        }

        public VisualElement Root { get; }

        /// <summary>Every spot of the active scene, also those that are switched off.</summary>
        public IReadOnlyList<LootSpot> All { get; private set; } = Array.Empty<LootSpot>();

        public void OnSceneGui(SceneView view) => _overlay.OnSceneGui(view);

        // ------------------------------------------------------------------ showing

        /// <summary>Reads the scene again.</summary>
        public void Refresh()
        {
            All = FindSpots();
            _seen = Fingerprint(All);
            _tables = ItemContentGenerator.FindTables();
            var scene = SceneManager.GetActiveScene();
            if (_scenePath != scene.path)
            {
                _scenePath = scene.path;
                _problems.Clear(); // they were about the other map
            }

            var mapId = LootLayout.MapIdOf(scene.path);
            var isMap = mapId != null || All.Count > 0;
            _map.style.display = isMap ? DisplayStyle.Flex : DisplayStyle.None;
            _noMap.style.display = isMap ? DisplayStyle.None : DisplayStyle.Flex;
            if (!isMap)
            {
                StopPlacing();
                ShowNoMap();
                return;
            }

            _title.text = $"{(mapId != null ? LootWords.Map(mapId) : scene.name)}: {(All.Count == 1 ? "1 loot spot" : $"{All.Count} loot spots")}";
            ShowSaved();
            ShowList();
            ShowSelection();
        }

        /// <summary>True when spots came, went or changed since they were shown here. A moved spot does not count.</summary>
        public bool IsOutOfDate() => All.Any(s => s == null) || _seen != Fingerprint(FindSpots());

        private static LootSpot[] FindSpots()
        {
            var scene = SceneManager.GetActiveScene();
            return Object.FindObjectsByType<LootSpot>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .Where(s => s.gameObject.scene == scene)
                .OrderBy(s => s.name, Comparer<string>.Create(EditorUtility.NaturalCompare)) // 2 before 10
                .ThenBy(s => s.transform.position.x).ThenBy(s => s.transform.position.z)
                .ToArray();
        }

        private static string Fingerprint(IEnumerable<LootSpot> spots) => SceneManager.GetActiveScene().path + "\n" +
            string.Join("\n", spots.Select(s => s == null ? "gone" : $"{s.name}|{s.TableId}|{s.Tier}|{s.CrateSlots}|{s.SpreadM}"));

        private void ShowNoMap()
        {
            _noMap.Clear();
            var box = ToolUi.Section("The open scene is not a map with loot", "Open the map you want to work on:");
            var alderVale = LocalMapGenerator.ScenePath(LocalMapGenerator.AlderVale);
            if (File.Exists(alderVale))
            {
                box.Add(ToolUi.Row(ToolUi.Button("Open Alder Vale", () => OpenMap(alderVale), "The real map.", primary: true)));
            }
            else
            {
                box.Add(ToolUi.Note("Alder Vale is not on this PC. Make it with the menu Tools > Setup > Create Alder Vale Map."));
            }

            box.Add(ToolUi.Row(ToolUi.Button("Open the grey box", () => OpenMap(GreyBoxSceneGenerator.ScenePath), "The small test map.")));
            _noMap.Add(box);
        }

        private static void OpenMap(string path)
        {
            if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            }
        }

        private void ShowSaved()
        {
            var isDirty = SceneManager.GetActiveScene().isDirty;
            _saved.text = isDirty ? "Not saved yet" : "Saved";
            _saved.style.color = isDirty ? ToolUi.Bad : ToolUi.Good;
        }

        private void Save()
        {
            if (!EditorSceneManager.SaveScene(SceneManager.GetActiveScene())) // LootLayout hears this and keeps the spots
            {
                EditorUtility.DisplayDialog("The map was not saved", "Look in the Console window for the reason.", "OK");
            }

            ShowSaved();
        }

        // ------------------------------------------------------------------ the list

        private void ShowList()
        {
            _shown = All.Where(IsShown).ToList();
            _list.itemsSource = _shown;
            _list.RefreshItems();
        }

        private bool IsShown(LootSpot spot) => spot != null && new[]
        {
            spot.name, LootWords.Table(spot.TableId), LootWords.Level(spot.Tier), Where(spot),
        }.Any(text => text.IndexOf(_filter.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);

        private static string Where(LootSpot spot) => spot.CrateSlots > 0 ? "Crate" : "Ground";

        private static VisualElement HeadRow()
        {
            var row = MakeRow();
            Fill(row, "Name", "What drops", "Area", "Where");
            row.style.color = ToolUi.Muted;
            row.style.flexShrink = 0;
            row.style.height = 20;
            return row;
        }

        private static VisualElement MakeRow()
        {
            var row = ToolUi.Row(new Label(), new Label(), new Label(), new Label());
            var widths = new[] { 0f, 130f, 80f, 56f };
            for (var i = 0; i < widths.Length; i++)
            {
                var cell = row[i];
                cell.style.overflow = Overflow.Hidden;
                cell.style.paddingLeft = 4;
                cell.style.flexShrink = i == 0 ? 1 : 0;
                cell.style.flexGrow = i == 0 ? 1 : 0;
                if (i > 0)
                {
                    cell.style.width = widths[i];
                }
            }

            return row;
        }

        private static void Fill(VisualElement row, params string[] texts)
        {
            for (var i = 0; i < texts.Length; i++)
            {
                ((Label)row[i]).text = texts[i];
            }
        }

        private void BindRow(VisualElement row, int index)
        {
            var spot = index < _shown.Count ? _shown[index] : null;
            if (spot == null)
            {
                Fill(row, string.Empty, string.Empty, string.Empty, string.Empty);
                return;
            }

            Fill(row, spot.name, LootWords.Table(spot.TableId), LootWords.Level(spot.Tier), Where(spot));
            row[1].style.color = Color.Lerp(LootWords.Colour(spot.TableId), Color.black, EditorGUIUtility.isProSkin ? 0f : 0.5f);
        }

        // ------------------------------------------------------------------ selection

        private LootSpot[] Selected()
        {
            var objects = new HashSet<GameObject>(Selection.gameObjects);
            return All.Where(s => s != null && objects.Contains(s.gameObject)).ToArray();
        }

        private static void Select(IEnumerable<LootSpot> spots) =>
            Selection.objects = spots.Where(s => s != null).Select(s => (Object)s.gameObject).ToArray();

        private void OnListSelection(IEnumerable<object> chosen) => Select(chosen.OfType<LootSpot>());

        /// <summary>A click on a spot in the Scene view.</summary>
        private void Pick(LootSpot spot, bool add)
        {
            var now = Selected();
            Select(!add ? new[] { spot } : now.Contains(spot) ? now.Where(s => s != spot) : now.Append(spot));
        }

        /// <summary>Shows what is selected in Unity.</summary>
        public void ShowSelection()
        {
            var selected = Selected();
            if (selected.Length > 0)
            {
                StopPlacing(); // Unity's move arrows would be in the way
            }

            var indices = selected.Select(s => _shown.IndexOf(s)).Where(i => i >= 0).ToList();
            if (!new HashSet<int>(_list.selectedIndices).SetEquals(indices))
            {
                _list.SetSelectionWithoutNotify(indices);
                if (indices.Count > 0)
                {
                    _list.ScrollToItem(indices[0]);
                }
            }

            _question.Clear();
            BuildSettings();
            SceneView.RepaintAll();
        }

        // ------------------------------------------------------------------ settings

        private void BuildSettings()
        {
            _settings.Clear();
            var selected = Selected();
            var isNew = _overlay.Placing != null;
            if (!isNew && selected.Length == 0)
            {
                _settings.Add(ToolUi.Section("No spot is selected",
                    "Click a spot in the list or its dot in the Scene view. Hold Ctrl to select several. Or place new spots."));
                return;
            }

            // A field saves what was typed when it loses the focus, and by then another spot can be selected.
            var targets = isNew ? null : selected;
            var values = isNew ? new[] { _new } : selected.Select(LootLayout.Spot.Of).ToArray();
            var box = ToolUi.Section(
                isNew ? "New spots get these settings" : selected.Length == 1 ? "This spot" : $"{selected.Length} spots together",
                isNew ? "Click on the ground in the Scene view to place a spot. Press Escape to stop." : null);
            _settings.Add(box);
            if (!isNew && selected.Length == 1)
            {
                var name = new TextField { value = selected[0].name, isDelayed = true };
                name.RegisterValueChangedCallback(e => Rename(selected[0], e.newValue));
                box.Add(ToolUi.Field("Name", name));
            }

            AddTable(box, values, targets);
            AddChoice(box, "Kind of area", LootWords.Levels.ToList(), values.Select(v => v.Tier - 1),
                i => Apply(targets, "Change the kind of area", v => v.Tier = i + 1),
                "A military spot gives better things than one in the countryside.");
            AddChoice(box, "Where", new List<string> { "On the ground", "In a crate" }, values.Select(v => v.CrateSlots > 0 ? 1 : 0),
                i => Apply(targets, "Change where loot lies", v => v.CrateSlots = i == 0 ? 0 : v.CrateSlots > 0 ? v.CrateSlots : StartCrateSlots));
            if (values.All(v => v.CrateSlots == 0))
            {
                var spread = new FloatField { isDelayed = true, formatString = "0.##" };
                ShowNumber(spread, values.Select(v => v.SpreadM).Distinct().ToList(), typed => typed);
                spread.RegisterValueChangedCallback(e =>
                    Apply(targets, "Change how wide loot is spread", v => v.SpreadM = Mathf.Clamp(e.newValue, 0.1f, WidestSpread)));
                box.Add(ToolUi.Field("Spread over", spread, "metres from the middle"));
            }
            else if (values.All(v => v.CrateSlots > 0))
            {
                var slots = new IntegerField { isDelayed = true };
                ShowNumber(slots, values.Select(v => v.CrateSlots).Distinct().ToList(), Mathf.RoundToInt);
                slots.RegisterValueChangedCallback(e =>
                    Apply(targets, "Change the places in a crate", v => v.CrateSlots = Mathf.Clamp(e.newValue, 1, LootSpotCheck.MaxCrateSlots)));
                box.Add(ToolUi.Field("Places in the crate", slots, $"1 to {LootSpotCheck.MaxCrateSlots}"));
                box.Add(ToolUi.Note("The game turns each crate its own way. Turning the spot changes nothing."));
            }

            if (!isNew)
            {
                AddButtons(box, selected);
            }
        }

        private void AddTable(VisualElement box, IReadOnlyList<LootLayout.Spot> values, LootSpot[] targets)
        {
            AddChoice(box, "What drops", _tables.Select(t => LootWords.Table(t.Id)).ToList(),
                values.Select(v => Array.FindIndex(_tables, t => t.Id == v.TableId)),
                i => Apply(targets, "Change what drops", v => v.TableId = _tables[i].Id));
            var first = values[0];
            if (_tables.Any(t => t.Id == first.TableId) && values.All(v => v.TableId == first.TableId))
            {
                var show = ToolUi.Row(ToolUi.Button($"See what {LootWords.Table(first.TableId)} gives", () => _window.ShowTable(first.TableId, first.Tier)));
                show.style.marginLeft = 170;
                show.style.marginBottom = 4;
                box.Add(show);
            }
        }

        /// <param name="chosen">What each spot has, -1 = something that is not in the list.</param>
        private static void AddChoice(VisualElement box, string name, List<string> choices, IEnumerable<int> chosen, Action<int> set, string tooltip = null)
        {
            var all = chosen.Distinct().ToList();
            var field = new DropdownField { choices = choices };
            field.SetValueWithoutNotify(all.Count > 1 ? Different
                : all[0] >= 0 && all[0] < choices.Count ? choices[all[0]] : "(does not exist)");
            field.RegisterValueChangedCallback(e =>
            {
                var index = choices.IndexOf(e.newValue);
                if (index >= 0)
                {
                    set(index);
                }
            });
            box.Add(ToolUi.Field(name, field, tooltip: tooltip));
        }

        /// <summary>One value, or a dash for several. Underneath is then 0, which nobody can choose, so every number typed counts as a change.</summary>
        private static void ShowNumber<T>(TextValueField<T> field, IReadOnlyList<T> values, Func<float, T> convert)
        {
            field.SetValueWithoutNotify(values.Count == 1 ? values[0] : default);
            field.showMixedValue = values.Count > 1;

            // Unity puts the dash back when the focus leaves, without reading what was typed. This comes just before.
            field.RegisterCallback<FocusOutEvent>(_ =>
            {
                if (field.showMixedValue &&
                    float.TryParse(field.text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var typed))
                {
                    field.value = convert(typed);
                }
            });
        }

        /// <param name="spots">The spots the panel was made for, null = the settings of new ones.</param>
        private void Apply(LootSpot[] spots, string what, Action<LootLayout.Spot> change)
        {
            if (spots == null)
            {
                change(_new);
            }
            else
            {
                foreach (var spot in spots.Where(s => s != null))
                {
                    Undo.RecordObject(spot, what);
                    var values = LootLayout.Spot.Of(spot);
                    change(values);
                    values.CopySettingsTo(spot);
                    Changed(spot);
                }
            }

            // After the field is done with its own event: the refresh makes the fields again.
            Root.schedule.Execute(Refresh);
        }

        private static void Changed(LootSpot spot)
        {
            EditorUtility.SetDirty(spot);
            EditorSceneManager.MarkSceneDirty(spot.gameObject.scene);
        }

        private void Rename(LootSpot spot, string name)
        {
            if (spot != null && !string.IsNullOrWhiteSpace(name))
            {
                Undo.RecordObject(spot.gameObject, "Rename a loot spot");
                spot.name = name.Trim();
                Changed(spot);
            }

            Root.schedule.Execute(Refresh);
        }

        // ------------------------------------------------------------------ what can be done with spots

        private void AddButtons(VisualElement box, LootSpot[] selected)
        {
            var first = ToolUi.Row(
                ToolUi.Button("Show in scene", Frame),
                ToolUi.Button("Drop to the ground", DropToGround, "Puts the spot on the ground below it."),
                ToolUi.Button("Make a copy", Copy),
                ToolUi.Button("Delete", Delete));
            first.style.marginTop = 8;
            first.style.flexWrap = Wrap.Wrap;
            box.Add(first);
            var oneList = selected.Select(s => s.TableId).Distinct().Count() == 1 && _tables.Any(t => t.Id == selected[0].TableId);
            var own = ToolUi.Button(selected.Length == 1 ? "Give this spot its own loot" : "Give these spots their own loot", AskForOwnLoot);
            own.SetEnabled(oneList);
            var ownRow = ToolUi.Row(own);
            ownRow.style.marginTop = 4;
            box.Add(ownRow);
            box.Add(ToolUi.Note(oneList
                ? "Makes a copy of the loot list for the selected spots only. Change the copy, and all other spots stay as they are."
                : "For their own loot, select spots that have the same loot now."));
        }

        private void Frame()
        {
            var selected = Selected();
            var view = SceneView.lastActiveSceneView;
            if (selected.Length == 0 || view == null)
            {
                return;
            }

            var bounds = new Bounds(selected[0].transform.position, Vector3.one * 6f);
            foreach (var spot in selected)
            {
                bounds.Encapsulate(new Bounds(spot.transform.position, Vector3.one * 6f));
            }

            view.Frame(bounds, false);
        }

        private void DropToGround()
        {
            Physics.SyncTransforms();
            var lost = new List<string>();
            foreach (var spot in Selected())
            {
                if (LootSpotCheck.FindGround(spot.transform.position, out var ground))
                {
                    Undo.RecordObject(spot.transform, "Drop loot to the ground");
                    spot.transform.position = ground;
                    Changed(spot);
                }
                else
                {
                    lost.Add(spot.name);
                }
            }

            if (lost.Count > 0)
            {
                EditorUtility.DisplayDialog("No ground found", $"There is no ground below or above: {string.Join(", ", lost)}.", "OK");
            }
        }

        private void Copy()
        {
            var copies = new List<LootSpot>();
            foreach (var spot in Selected())
            {
                var at = spot.transform.position + Vector3.right * 1.5f;
                if (LootSpotCheck.FindGround(at, out var ground) && Mathf.Abs(ground.y - at.y) < 1f)
                {
                    at = ground;
                }

                var name = LootTableEdits.FreeName(spot.name, 2, Names().Concat(copies.Select(c => c.name)).ToList());
                copies.Add(Create(LootLayout.Spot.Of(spot), name, at, "Copy loot spots"));
            }

            Refresh();
            Select(copies);
        }

        private void Delete()
        {
            var selected = Selected();
            var what = selected.Length == 1 ? $"the spot {selected[0].name}" : $"{selected.Length} loot spots";
            if (!EditorUtility.DisplayDialog($"Delete {what}?", "Ctrl+Z brings it back.", "Delete", "Keep it"))
            {
                return;
            }

            foreach (var spot in selected)
            {
                var scene = spot.gameObject.scene;
                Undo.DestroyObjectImmediate(LootLayout.IsAlone(spot) ? (Object)spot.gameObject : spot); // never a house somebody made a spot of
                EditorSceneManager.MarkSceneDirty(scene);
            }

            Refresh();
        }

        private void AskForOwnLoot()
        {
            var selected = Selected();
            var source = _tables.First(t => t.Id == selected[0].TableId);
            var start = selected.Length == 1 ? selected[0].name : LootWords.Table(source.Id) + " 2";
            LootNameQuestion.Ask(_question, $"Own loot, starting as a copy of {LootWords.Table(source.Id)}", "Make it", start, id =>
            {
                LootTableEdits.Create(id, source);
                Apply(selected, "Give spots their own loot", v => v.TableId = id);
                _window.ShowNotification(new GUIContent($"The loot list {LootWords.Table(id)} is ready. Change it in \"What drops\"."));
            });
        }

        // ------------------------------------------------------------------ new spots

        private void TogglePlacing()
        {
            if (_overlay.Placing != null)
            {
                StopPlacing();
                return;
            }

            var selected = Selected();
            if (selected.Length > 0)
            {
                // More of the same is what one usually wants.
                var like = LootLayout.Spot.Of(selected[0]);
                (_new.TableId, _new.Tier, _new.CrateSlots, _new.SpreadM) = (like.TableId, like.Tier, like.CrateSlots, like.SpreadM);
            }

            if (_tables.Length > 0 && _tables.All(t => t.Id != _new.TableId))
            {
                _new.TableId = _tables[0].Id;
            }

            Physics.SyncTransforms();
            _placed.Clear();
            Selection.objects = Array.Empty<Object>();
            if (Tools.current == Tool.View)
            {
                Tools.current = Tool.Move; // with the hand, every click would move the view
            }

            _overlay.Placing = _new;
            _place.text = "Stop placing";
            BuildSettings();
            if (SceneView.lastActiveSceneView != null)
            {
                SceneView.lastActiveSceneView.Focus(); // so Escape works
            }
        }

        public void StopPlacing()
        {
            if (_overlay.Placing == null)
            {
                return;
            }

            _overlay.Placing = null;
            _place.text = "Place new spots";
            if (Selection.objects.Length == 0)
            {
                Select(_placed);
            }

            _placed.Clear();
            BuildSettings();
            SceneView.RepaintAll();
        }

        private void Place(Vector3 at)
        {
            _placed.Add(Create(_new, LootTableEdits.FreeName("Loot spot", 1, Names()), at, "Place a loot spot"));
            Refresh();
        }

        private ICollection<string> Names() => All.Where(s => s != null).Select(s => s.name).ToList();

        private static LootSpot Create(LootLayout.Spot settings, string name, Vector3 at, string what)
        {
            var scene = SceneManager.GetActiveScene();
            var root = scene.GetRootGameObjects().FirstOrDefault(o => o.name == LootLayout.RootName);
            if (root == null)
            {
                root = new GameObject(LootLayout.RootName);
                Undo.RegisterCreatedObjectUndo(root, what);
            }

            var spot = new GameObject(name).AddComponent<LootSpot>();
            spot.transform.SetParent(root.transform, false);
            spot.transform.position = at;
            settings.CopySettingsTo(spot);
            Undo.RegisterCreatedObjectUndo(spot.gameObject, what);
            EditorSceneManager.MarkSceneDirty(scene);
            return spot;
        }

        // ------------------------------------------------------------------ check

        private void Check()
        {
            var map = Object.FindFirstObjectByType<MapInfo>();
            var found = LootSpotCheck.Check(All.Where(s => s != null), _tables.Select(t => t.Id).ToList(),
                map != null ? map.DrownHeight : float.NegativeInfinity);
            _problems.Clear();
            var box = ToolUi.Section(found.Count == 0 ? "Check" : $"Check: {found.Count} to look at",
                found.Count == 0 ? null : "Click a line to go to the spot.");
            _problems.Add(box);
            if (found.Count == 0)
            {
                ToolUi.ShowProblems(box, Array.Empty<string>(), $"All {All.Count} spots are fine.");
                return;
            }

            foreach (var problem in found)
            {
                var line = new Label($"{problem.Spot.name}: {problem.Text}");
                line.style.whiteSpace = WhiteSpace.Normal;
                line.style.color = ToolUi.Bad;
                line.style.paddingTop = line.style.paddingBottom = 3;
                line.RegisterCallback<ClickEvent>(_ =>
                {
                    if (problem.Spot != null)
                    {
                        Select(new[] { problem.Spot });
                        Frame();
                    }
                });
                box.Add(line);
            }
        }
    }
}
