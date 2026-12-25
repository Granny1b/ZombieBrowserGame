using System;
using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace Game.Zombies.Editor
{
    /// <summary>
    /// The Zombie Spawn Editor (ADR 032): paint where zombies live on the open map, say how many, which kinds and how fast they
    /// come back, and see it as a heat map. Every change is saved at once in the map's <see cref="ZombieZoneLayout"/>; Ctrl+Z
    /// takes it back.
    /// </summary>
    public sealed class ZombieSpawnEditorWindow : EditorWindow
    {
        private const int MostProblems = 12;

        [SerializeField] private int _selected = -1;
        [SerializeField] private float _brushM = 16f;
        [SerializeField] private bool _painting;
        [SerializeField] private bool _rubbingOut;
        [SerializeField] private ZombieZoneOverlay.Picture _picture = ZombieZoneOverlay.Picture.Zones;
        [SerializeField] private bool _showPlaces;
        [SerializeField] private int _total = ZombieZoneEdits.UsualTotal;

        /// <summary>Scene views whose fog this window took away: from above the island's own would hide it.</summary>
        private readonly HashSet<SceneView> _clear = new HashSet<SceneView>();
        private readonly HashSet<int> _changed = new HashSet<int>();
        private ZombieZoneMap _map;
        private ZombieZoneLayout _layout;
        private ZombieZoneOverlay _overlay;
        private VisualElement _status, _tools, _body, _list, _fields, _problems;
        private Label _legend, _sum;
        private float[] _heat = Array.Empty<float>();
        private float _hottest;

        [MenuItem("Tools/Zombie Spawn Editor", priority = 1)]
        public static void Open() => GetWindow<ZombieSpawnEditorWindow>("Zombie Spawn Editor");

        private void OnEnable()
        {
            minSize = new Vector2(860f, 560f);
            _overlay = new ZombieZoneOverlay { Stroke = OnStroke, StrokeEnded = OnStrokeEnded, Stop = () => SetBrush(false, false) };
            SceneView.duringSceneGui += OnSceneGui;
            Undo.undoRedoPerformed += OnUndo;
            EditorApplication.playModeStateChanged += OnPlayMode;
            EditorSceneManager.activeSceneChangedInEditMode += OnSceneChanged;
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= OnSceneGui;
            Undo.undoRedoPerformed -= OnUndo;
            EditorApplication.playModeStateChanged -= OnPlayMode;
            EditorSceneManager.activeSceneChangedInEditMode -= OnSceneChanged;
            OnStrokeEnded();
            _overlay.Dispose();
            foreach (var view in _clear.Where(v => v != null)) view.sceneViewState.showFog = true;
            _clear.Clear();
            SceneView.RepaintAll();
        }

        /// <summary>Looks at the open scene anew.</summary>
        private void OpenMap()
        {
            _overlay.Forget();
            // While the game runs the paths are the server's.
            _map = EditorApplication.isPlayingOrWillChangePlaymode ? null : ZombieZoneMap.Open(SceneManager.GetActiveScene());
            _layout = _map != null ? ZombieZoneEdits.Load(_map.Info.MapId) : null;
            if (_layout == null || _selected >= _layout.Zones.Length) _selected = -1;
        }

        private void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingLeft = root.style.paddingRight = root.style.paddingTop = 8;
            _status = new VisualElement();
            _tools = new VisualElement();
            _body = new VisualElement();
            _body.style.flexDirection = FlexDirection.Row;
            _body.style.flexGrow = 1;
            _body.style.minHeight = 0;
            var left = new ScrollView { style = { width = 400, flexShrink = 0, marginRight = 8 } };
            var right = new ScrollView { style = { flexGrow = 1, flexBasis = 0 } };
            left.Add(_list = new VisualElement());
            right.Add(_fields = new VisualElement());
            right.Add(_problems = new VisualElement());
            _body.Add(left);
            _body.Add(right);
            foreach (var part in new[] { _status, _tools }) part.style.flexShrink = 0;
            root.Add(_status);
            root.Add(_tools);
            root.Add(_body);
            var footer = ToolUi.Note("Every change is saved at once; Ctrl+Z takes it back. Players get it with the next server build.");
            footer.style.flexShrink = 0;
            footer.style.marginTop = 6;
            root.Add(footer);
            OpenMap();
            Refresh();
        }

        // ------------------------------------------------------------------ what the window shows

        private void Refresh()
        {
            if (_body == null)
            {
                return;
            }

            var ready = _map != null && _layout != null && _layout.Zones.Length > 0;
            _tools.style.display = _body.style.display = ready ? DisplayStyle.Flex : DisplayStyle.None;
            ShowStatus(ready);
            if (ready)
            {
                ShowTools();
                ShowList();
                ShowFields();
                ShowProblems();
            }

            Redraw();
        }

        private void ShowStatus(bool ready)
        {
            _status.Clear();
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                _status.Add(ToolUi.Section("The game is running", "Stop it to change where zombies live."));
                return;
            }

            if (_map == null)
            {
                var box = ToolUi.Section("No map is open", "Open the scene of a map. The island is made with Tools > Setup > Create Alder Vale Map.");
                var path = LocalMapGenerator.ScenePath(LocalMapGenerator.AlderVale);
                if (System.IO.File.Exists(path))
                {
                    box.Add(ToolUi.Row(ToolUi.Button("Open the island", () =>
                    {
                        if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) EditorSceneManager.OpenScene(path);
                    }, primary: true)));
                }

                _status.Add(box);
                return;
            }

            if (ready)
            {
                return;
            }

            var start = ToolUi.Section($"The map \"{_map.Info.MapId}\" has no painted zones yet",
                "Zombies appear at the map's own places now. Starting takes about a minute and changes nothing for players before the next server build.");
            var own = _map.Info.Zones.Any(z => !z.IsSafe && z.PointCount > 0);
            var buttons = ToolUi.Row(ToolUi.Button("Start from today's zones", StartFromMap, "The map's own zones, with today's number of zombies", own));
            buttons[0].SetEnabled(own && _map.HasPaths);
            var empty = ToolUi.Button("Start with one empty zone", StartEmpty);
            empty.SetEnabled(_map.HasPaths);
            buttons.Add(empty);
            start.Add(buttons);
            if (!_map.HasPaths) start.Add(ToolUi.Note("Nothing says where zombies can walk on this map. Make the map again."));
            _status.Add(start);
        }

        private void ShowTools()
        {
            _tools.Clear();
            var box = ToolUi.Section("In the Scene view");
            var paint = Toggle("Paint", _painting && !_rubbingOut, () => SetBrush(!_painting || _rubbingOut, false), "Drag over the ground. Ctrl rubs out, Esc stops.");
            paint.SetEnabled(_selected >= 0);
            var rub = Toggle("Rub out", _painting && _rubbingOut, () => SetBrush(!_painting || !_rubbingOut, true));
            var size = new Slider(4f, 80f) { value = _brushM, showInputField = true, style = { width = 230 } };
            size.RegisterValueChangedCallback(c =>
            {
                _brushM = c.newValue;
                SetBrushOnOverlay();
            });
            var sizeName = new Label("Brush, metres") { style = { marginLeft = 12, marginRight = 4 } };
            var row = ToolUi.Row(paint, rub, sizeName, size);
            row.Add(new Label("Show") { style = { marginLeft = 16, marginRight = 4 } });
            foreach (var (picture, name) in new[]
                     {
                         (ZombieZoneOverlay.Picture.Zones, "Zones"), (ZombieZoneOverlay.Picture.Heat, "Heat map"),
                         (ZombieZoneOverlay.Picture.Nothing, "Nothing"),
                     })
            {
                row.Add(Toggle(name, _picture == picture, () =>
                {
                    _picture = picture;
                    Refresh();
                }));
            }

            var places = new UnityEngine.UIElements.Toggle("Places") { value = _showPlaces, tooltip = "Where one can appear", style = { marginLeft = 12 } };
            places.labelElement.style.minWidth = 0;
            places.RegisterValueChangedCallback(c =>
            {
                _overlay.ShowPlaces = _showPlaces = c.newValue;
                SceneView.RepaintAll();
            });
            row.Add(places);
            row.style.flexWrap = Wrap.Wrap;
            box.Add(row);
            box.Add(_legend = ToolUi.Note(string.Empty));
            _tools.Add(box);
        }

        private void ShowList()
        {
            _list.Clear();
            var expected = ZombieZoneEdits.Expected(_layout, _total);
            var cells = ZombieZoneEdits.CellsPerZone(_layout);
            var box = ToolUi.Section("Zones");
            var total = new IntegerField { value = _total, isDelayed = true };
            total.RegisterValueChangedCallback(c =>
            {
                _total = Mathf.Clamp(c.newValue, 1, ZombieZoneLayout.MaxAlive);
                Refresh();
            });
            box.Add(ToolUi.Field("Zombies on the server", total, "only for looking", "GAMESERVER_ZOMBIES decides on the real server. The zones share that number " +
                                                                                    "as they share the sum of their own.", 70f));
            box.Add(_sum = ToolUi.Note($"The zones add up to {_layout.Zones.Sum(z => z.Alive)}."));
            for (var i = 0; i < _layout.Zones.Length; i++)
            {
                var index = i;
                var zone = _layout.Zones[i];
                var patch = new VisualElement { style = { width = 14, height = 14, marginRight = 6, backgroundColor = (Color)zone.Colour, flexShrink = 0 } };
                ToolUi.Round(patch, 3);
                var name = new Label(zone.Name) { style = { flexGrow = 1, flexBasis = 0, overflow = Overflow.Hidden } };
                var hectares = cells[i] * _layout.CellM * _layout.CellM / 10000f;
                var numbers = new Label($"{expected[i]} on {hectares:0.0} ha") { tooltip = "Zombies on a server with the number above, and the painted area" };
                numbers.style.color = ToolUi.Muted;
                var row = ToolUi.Row(patch, name, numbers);
                row.style.paddingTop = row.style.paddingBottom = 3;
                row.style.paddingLeft = row.style.paddingRight = 4;
                if (i == _selected)
                {
                    row.style.backgroundColor = ToolUi.Line;
                    name.style.unityFontStyleAndWeight = FontStyle.Bold;
                }

                row.RegisterCallback<ClickEvent>(c =>
                {
                    _selected = index;
                    if (c.clickCount == 2) LookAt(index);
                    SetBrushOnOverlay();
                    Refresh();
                });
                box.Add(row);
            }

            var buttons = ToolUi.Row(ToolUi.Button("New zone", () => Change("New zombie zone", () =>
            {
                ZombieZoneEdits.AddZone(_layout, $"Zone {_layout.Zones.Length + 1}");
                _selected = _layout.Zones.Length - 1;
            })), ToolUi.Button("Look from above", () => LookAt(-1)));
            buttons.style.marginTop = 6;
            buttons[0].SetEnabled(_layout.Zones.Length < ZombieZoneLayout.MaxZones);
            box.Add(buttons);
            _list.Add(box);
        }

        private void ShowFields()
        {
            _fields.Clear();
            if (_selected < 0 || _selected >= _layout.Zones.Length)
            {
                _fields.Add(ToolUi.Section("No zone is chosen", "Click one in the list. A double click shows it in the Scene view."));
                return;
            }

            var index = _selected;
            var zone = _layout.Zones[index];
            var box = ToolUi.Section(zone.Name);
            var name = new TextField { value = zone.Name, isDelayed = true };
            name.RegisterValueChangedCallback(c => Change("Rename zombie zone", () => zone.Name = c.newValue.Trim()));
            box.Add(ToolUi.Field("Name", name));
            var id = new TextField { value = zone.Id, isDelayed = true };
            id.RegisterValueChangedCallback(c => Change("Zombie zone id", () => zone.Id = c.newValue.Trim()));
            box.Add(ToolUi.Field("Id", id, "for the statistics", "Small letters, digits, dots and dashes"));
            var colour = new ColorField { value = zone.Colour, showAlpha = false };
            colour.RegisterValueChangedCallback(c => Change("Zombie zone colour", () => zone.Colour = c.newValue, false));
            box.Add(ToolUi.Field("Colour", colour, "only for the picture"));

            var alive = new IntegerField { value = zone.Alive, isDelayed = true };
            alive.RegisterValueChangedCallback(c => Change("Zombies alive", () =>
            {
                var minutes = zone.RefillPerMinute > 0f && zone.Alive > 0 ? zone.Alive / zone.RefillPerMinute : 0f;
                zone.Alive = Mathf.Clamp(c.newValue, 0, ZombieZoneLayout.MaxAlive);
                if (minutes > 0f) zone.RefillPerMinute = ZombieZoneEdits.RefillFor(zone.Alive, minutes); // the time stays
            }));
            box.Add(ToolUi.Field("Zombies alive", alive, $"{ZombieZoneEdits.Expected(_layout, _total)[index]} on a server with {_total}"));
            var refill = new FloatField { value = zone.RefillPerMinute, isDelayed = true };
            refill.RegisterValueChangedCallback(c => Change("Zombies per minute", () =>
                zone.RefillPerMinute = Mathf.Clamp(c.newValue, 0f, ZombieZoneLayout.MaxRefillPerMinute)));
            box.Add(ToolUi.Field("Come back per minute", refill, zone.RefillPerMinute <= 0f ? "never"
                : zone.Alive > 0 ? $"a cleared zone is full after {zone.Alive / zone.RefillPerMinute:0.#} min" : null,
                "Never within 45 m of a player or where one could see it. A server with more zombies has more of them come back, so the time stays."));
            var apart = new FloatField { value = zone.ApartM, isDelayed = true };
            apart.RegisterValueChangedCallback(c => Change("Distance between zombies", () => zone.ApartM = Mathf.Clamp(c.newValue, 0f, ZombieZoneLayout.MaxApartM)));
            box.Add(ToolUi.Field("Keep apart", apart, zone.ApartM > 0f ? "metres: lone zombies" : "0 = they may stand together",
                "A new one appears at least this far from every other zombie. Check the places afterwards: lone zombies need fewer."));
            var lurks = new UnityEngine.UIElements.Toggle { value = zone.Lurks };
            lurks.RegisterValueChangedCallback(c => Change("Lurking zombies", () => zone.Lurks = c.newValue));
            box.Add(ToolUi.Field("Stand still", lurks, "until they notice somebody", "New places of such a zone are right beside a tree where there is one."));
            box.Add(ShowKinds(zone));

            var remove = ToolUi.Button("Delete this zone", () =>
            {
                if (!EditorUtility.DisplayDialog("Delete the zone?", $"\"{zone.Name}\" and what is painted with it go away. Ctrl+Z brings them back.", "Delete", "Keep")) return;
                Change("Delete zombie zone", () =>
                {
                    ZombieZoneEdits.RemoveZone(_layout, index);
                    _selected = -1;
                    SetBrushOnOverlay();
                });
            });
            var buttons = ToolUi.Row(ToolUi.Button("Show it", () => LookAt(index)), remove);
            buttons.style.marginTop = 8;
            box.Add(buttons);
            _fields.Add(box);
        }

        private VisualElement ShowKinds(ZombieZoneLayout.Zone zone)
        {
            var box = new VisualElement { style = { marginTop = 8 } };
            box.Add(new Label("Kinds") { style = { unityFontStyleAndWeight = FontStyle.Bold } });
            var known = ZombieZoneEdits.Kinds();
            var sum = zone.Kinds.Sum(k => Mathf.Max(0, k.Weight));
            if (zone.Kinds.Length == 0) box.Add(ToolUi.Note("None chosen: the kinds that fit how dangerous the map is there."));
            for (var i = 0; i < zone.Kinds.Length; i++)
            {
                var index = i;
                var kind = zone.Kinds[i];
                var definition = known.FirstOrDefault(k => k.Id == kind.ZombieId);
                var weight = new IntegerField { value = kind.Weight, isDelayed = true };
                weight.RegisterValueChangedCallback(c => Change("Zombie kind weight", () => zone.Kinds[index].Weight = Mathf.Clamp(c.newValue, 0, 10000)));
                var row = ToolUi.Field(definition != null ? definition.DisplayName : kind.ZombieId, weight,
                    sum > 0 ? $"{100f * Mathf.Max(0, kind.Weight) / sum:0} of 100" : null, kind.ZombieId, 80f);
                row.Add(ToolUi.Button("Take out", () => Change("Take out zombie kind", () => zone.Kinds = zone.Kinds.Where((_, k) => k != index).ToArray())));
                box.Add(row);
            }

            var others = known.Where(k => zone.Kinds.All(z => z.ZombieId != k.Id)).ToList();
            if (others.Count > 0)
            {
                box.Add(ToolUi.Button("Add a kind…", () =>
                {
                    var menu = new GenericMenu();
                    foreach (var other in others)
                    {
                        menu.AddItem(new GUIContent(other.DisplayName), false, () => Change("Add zombie kind", () =>
                            zone.Kinds = zone.Kinds.Append(new ZombieZoneLayout.Kind { ZombieId = other.Id, Weight = Mathf.Max(1, other.SpawnWeight) }).ToArray()));
                    }

                    menu.ShowAsContext();
                }));
            }

            return box;
        }

        private void ShowProblems()
        {
            _problems.Clear();
            var broken = ToolUi.Section("Problems");
            var list = new VisualElement();
            var problems = ZombieZoneEdits.Problems(_layout);
            if (_layout.MapId != _map.Info.MapId) problems.Insert(0, $"These zones are for the map \"{_layout.MapId}\".");
            var more = problems.Count - MostProblems;
            if (more > 0) problems = problems.Take(MostProblems).Append($"… and {more} more.").ToList();
            ToolUi.ShowProblems(list, problems, "Nothing is wrong. A server can be built with these zones.");
            broken.Add(list);
            if (_layout.MapFingerprint != _map.Fingerprint())
            {
                var changed = ToolUi.Note("The map has changed since the places were checked. A server leaves out the ones that are blocked now. Check them again.");
                changed.style.color = ToolUi.Accent;
                broken.Add(changed);
            }

            foreach (var hint in Hints()) broken.Add(ToolUi.Note(hint));
            var row = ToolUi.Row(ToolUi.Button("Check the places", CheckPlaces, "Tries every place again: ground, room, and a way to the players"),
                ToolUi.Button("Spread by danger", () =>
                {
                    if (EditorUtility.DisplayDialog("Spread by danger?", "Every zone gets new numbers from how dangerous the map is there, and all country between the " +
                            "places is painted anew with lone zombies, but not near the player starts. What you painted in \"The woods\" and \"Open country\" " +
                            "is lost. This takes about a minute; Ctrl+Z brings everything back.",
                            "Spread", "Keep")) SpreadByDanger();
                }, "Many where it is dangerous, few where it is quiet, a lone one now and then in the woods"),
                ToolUi.Button("Start again from the map's zones", () =>
                {
                    if (EditorUtility.DisplayDialog("Start again?", "Everything painted and every number here is replaced by the map's own zones. Ctrl+Z brings it back.",
                            "Start again", "Keep")) StartFromMap();
                }));
            row.style.marginTop = 6;
            broken.Add(row);
            _problems.Add(broken);
        }

        /// <summary>What is only worth knowing.</summary>
        private IEnumerable<string> Hints()
        {
            var places = ZombieZoneEdits.PlacesPerZone(_layout);
            var cells = ZombieZoneEdits.CellsPerZone(_layout);
            var expected = ZombieZoneEdits.Expected(_layout, _total);
            // Zones of lone zombies have few places on purpose.
            var dense = _layout.Zones.Select(z => z.ApartM <= 0f).ToArray();
            var painted = cells.Where((_, i) => dense[i]).Sum();
            var without = painted - _layout.Places.Where(p => _layout.ZoneAt(p) is var z && z >= 0 && dense[z]).Select(p => _layout.CellAt(p.x, p.z)).Distinct().Count();
            if (without > 0)
            {
                yield return $"{without} of {painted} painted squares have no place for a zombie: water, walls, a safe zone or less than " +
                             $"{ZombieZoneMap.FromPlayerStarts:0} m from a player start.";
            }

            for (var i = 0; i < places.Length; i++)
            {
                if (places[i] > 0 && expected[i] > places[i])
                {
                    yield return $"\"{_layout.Zones[i].Name}\": {expected[i]} zombies share {places[i]} places, so some appear at the same one. Paint it larger.";
                }
                else if (cells[i] > 0 && _layout.Zones[i].Alive == 0)
                {
                    yield return $"\"{_layout.Zones[i].Name}\" is painted and has no zombies.";
                }
            }
        }

        private static Button Toggle(string text, bool on, Action click, string tooltip = null)
        {
            var button = ToolUi.Button(text, click, tooltip, on);
            return button;
        }

        // ------------------------------------------------------------------ changes

        private void Change(string what, Action change, bool refresh = true)
        {
            Undo.RegisterCompleteObjectUndo(_layout, what);
            change();
            Save();
            if (refresh) rootVisualElement.schedule.Execute(Refresh); // not while the field that changed is still at work
            else Redraw();
        }

        private void Save()
        {
            EditorUtility.SetDirty(_layout);
            AssetDatabase.SaveAssetIfDirty(_layout);
        }

        private void StartFromMap()
        {
            _layout = ZombieZoneEdits.LoadOrCreate(_map.Info.MapId);
            Undo.RegisterCompleteObjectUndo(_layout, "Start from the map's zones");
            try
            {
                ZombieZoneEdits.StartFromMap(_layout, _map, ZombieZoneEdits.UsualTotal,
                    p => EditorUtility.DisplayProgressBar("Zombie Spawn Editor", "Looking for places where zombies can stand", p));
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            _selected = -1;
            Save();
            Refresh();
        }

        private void SpreadByDanger()
        {
            Undo.RegisterCompleteObjectUndo(_layout, "Spread zombies by danger");
            EditorUtility.DisplayProgressBar("Zombie Spawn Editor", "Looking for places in the country", 0.5f);
            try
            {
                ZombieZoneDanger.Spread(_layout, _map, ZombieZoneEdits.UsualTotal);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            Save();
            Refresh();
        }

        private void StartEmpty()
        {
            _layout = ZombieZoneEdits.LoadOrCreate(_map.Info.MapId);
            Undo.RegisterCompleteObjectUndo(_layout, "Start with an empty zone");
            ZombieZoneEdits.FitGrid(_layout, _map.Walkable);
            _layout.Zones = Array.Empty<ZombieZoneLayout.Zone>();
            _layout.MapFingerprint = _map.Fingerprint();
            ZombieZoneEdits.AddZone(_layout, "Zone 1");
            _selected = 0;
            Save();
            SetBrush(true, false);
        }

        private void CheckPlaces()
        {
            // As the map is now, not as it was when the window opened.
            var chosen = _selected;
            OpenMap();
            _selected = chosen;
            Undo.RegisterCompleteObjectUndo(_layout, "Check the zombie places");
            EditorUtility.DisplayProgressBar("Zombie Spawn Editor", "Trying every place", 0.5f);
            Dictionary<string, int> bad;
            try
            {
                bad = ZombieZoneEdits.CheckPlaces(_layout, _map);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            Save();
            Refresh();
            ShowNotification(new GUIContent(bad.Count == 0
                ? $"All {_layout.Places.Length} places are good."
                : $"Replaced or taken out: {string.Join(", ", bad.Select(b => $"{b.Value} {b.Key}"))}."), 5d);
        }

        // ------------------------------------------------------------------ the brush

        private void SetBrush(bool on, bool rubOut)
        {
            (_painting, _rubbingOut) = (on && (rubOut || _selected >= 0), rubOut);
            if (_painting && _picture == ZombieZoneOverlay.Picture.Nothing) _picture = ZombieZoneOverlay.Picture.Zones;
            SetBrushOnOverlay();
            Refresh();
        }

        private void SetBrushOnOverlay()
        {
            var known = _layout != null && _selected >= 0 && _selected < _layout.Zones.Length;
            if (_painting && !_rubbingOut && !known) _painting = false;
            _overlay.BrushM = _painting ? _brushM : 0f;
            _overlay.BrushColour = _rubbingOut || !known ? ToolUi.Bad : (Color)_layout.Zones[_selected].Colour;
            _overlay.ShowPlaces = _showPlaces;
            _overlay.Selected = known ? _selected : -1;
            SceneView.RepaintAll();
        }

        private void OnStroke(Vector3 at, bool first, bool rubOut)
        {
            if (first)
            {
                Undo.RegisterCompleteObjectUndo(_layout, rubOut || _rubbingOut ? "Rub out zombie zone" : "Paint zombie zone");
                _changed.Clear();
            }

            ZombieZoneEdits.Paint(_layout, ZombieZoneEdits.CellsWithin(_layout, at, _brushM), rubOut || _rubbingOut ? -1 : _selected, _changed);
            // The heat map follows at the end of the stroke, when the places are known.
            _overlay.Rebuild(_layout, _map, _picture, _selected, _heat, _hottest);
        }

        private void OnStrokeEnded()
        {
            if (_changed.Count == 0 || _layout == null || _map == null)
            {
                return;
            }

            ZombieZoneEdits.FindPlaces(_layout, _map, _changed);
            _changed.Clear();
            Save();
            Refresh();
        }

        // ------------------------------------------------------------------ the picture

        private void Redraw()
        {
            var isHeat = _picture == ZombieZoneOverlay.Picture.Heat && _layout != null;
            _heat = isHeat ? ZombieZoneEdits.Heat(_layout, _total) : Array.Empty<float>();
            _hottest = _heat.Length > 0 ? _heat.Max() : 0f;
            _overlay.Rebuild(_layout, _map, _picture, _selected, _heat, _hottest);
            if (_legend != null)
            {
                _legend.text = _painting ? "Drag over the ground to paint. Hold Ctrl to rub out, press Esc to stop."
                    : isHeat ? $"Zombies within {ZombieZoneEdits.HeatRadiusM:0} m of a place, on a server with {_total}: yellow = few, dark red = {_hottest:0.#}."
                    : "Choose a zone in the list, then paint. The chosen zone is stronger than the others.";
            }

            SetBrushOnOverlay();
        }

        private void LookAt(int zone)
        {
            var view = SceneView.lastActiveSceneView;
            if (view == null)
            {
                return;
            }

            var bounds = new Bounds();
            var any = false;
            foreach (var place in _layout.Places)
            {
                if (zone >= 0 && _layout.ZoneAt(place) != zone) continue;
                if (any) bounds.Encapsulate(place);
                else bounds = new Bounds(place, Vector3.zero);
                any = true;
            }

            if (any) view.LookAt(bounds.center, Quaternion.Euler(75f, 0f, 0f), Mathf.Max(30f, bounds.extents.magnitude), false);
        }

        // ------------------------------------------------------------------ something changed

        private void OnUndo()
        {
            if (_layout == null)
            {
                return;
            }

            Save(); // a change is saved at once, so taking it back is too
            if (_selected >= _layout.Zones.Length) _selected = -1;
            Refresh();
        }

        private void OnPlayMode(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingEditMode)
            {
                _painting = false;
                OnStrokeEnded();
                _map = null;
            }
            else if (change == PlayModeStateChange.EnteredEditMode)
            {
                OpenMap();
            }

            Refresh();
        }

        private void OnSceneChanged(Scene before, Scene after)
        {
            _painting = false;
            rootVisualElement.schedule.Execute(() => // when the new scene is complete
            {
                OpenMap();
                Refresh();
            });
        }

        private void OnSceneGui(SceneView view)
        {
            if (_map == null)
            {
                return;
            }

            if (view.sceneViewState.showFog && _clear.Add(view)) view.sceneViewState.showFog = false; // once: it can be switched on again
            _overlay.OnSceneGui(view, _layout);
        }
    }
}
