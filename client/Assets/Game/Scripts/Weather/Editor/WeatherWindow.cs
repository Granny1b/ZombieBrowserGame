using System;
using System.Globalization;
using Game.DevTools.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace Game.Weather.Editor
{
    /// <summary>
    /// Tools &gt; Weather (ADR 044 W9): how each kind looks, with a slider that shows it in the Scene view, and which weather a
    /// map has how often, and how the map looks through a day (ADR 048). What it works out is in <see cref="WeatherEdits"/>.
    /// </summary>
    public sealed class WeatherWindow : EditorWindow
    {
        private const string KindsTab = "Kinds", PlanTab = "When", DayTab = "Day and night";

        /// <summary>The field, its name for a person, and a word about it.</summary>
        private static readonly (string Field, string Name)[] Fields =
        {
            (nameof(WeatherDefinition.DisplayName), "Name"),
            (nameof(WeatherDefinition.SunScale), "Sun, strength"), (nameof(WeatherDefinition.ShadowScale), "Shadows, how dark"),
            (nameof(WeatherDefinition.SunColour), "Sun, colour"), (nameof(WeatherDefinition.SunColourShare), "How much of that colour"),
            (nameof(WeatherDefinition.AmbientScale), "Light from everywhere"), (nameof(WeatherDefinition.AmbientColour), "Its hue"),
            (nameof(WeatherDefinition.AmbientColourShare), "How much of that hue"),
            (nameof(WeatherDefinition.OwnFog), "Its own fog"), (nameof(WeatherDefinition.FogStart), "Fog starts at (m)"), (nameof(WeatherDefinition.FogEnd), "Only fog from (m)"),
            (nameof(WeatherDefinition.FogColour), "Fog, colour"), (nameof(WeatherDefinition.FogColourShare), "How much of that colour"),
            (nameof(WeatherDefinition.SkyCover), "Sky behind clouds"), (nameof(WeatherDefinition.SkyColour), "Clouds, colour"),
            (nameof(WeatherDefinition.Rain), "Rain"), (nameof(WeatherDefinition.Snow), "Snow"), (nameof(WeatherDefinition.Wind), "Wind (m/s)"),
            (nameof(WeatherDefinition.Flashes), "Lightning (flashes a minute)"),
        };

        [SerializeField] private string _tab = KindsTab;
        [SerializeField] private int _kind;
        [SerializeField] private float _strength;
        [SerializeField] private float _hour = 12f;
        [SerializeField] private bool _showsDay;

        private VisualElement _tabs, _problems;
        private ScrollView _page;
        private WeatherPreview _preview;
        private int _seed = 1;

        [MenuItem("Tools/Weather", priority = 3)]
        public static void Open() => GetWindow<WeatherWindow>("Weather");

        private void OnEnable()
        {
            minSize = new Vector2(560f, 520f);
            Undo.undoRedoPerformed += Refresh;
            EditorSceneManager.activeSceneChangedInEditMode += OnScene;
        }

        private void OnDisable()
        {
            // Also before scripts are loaded again and when Unity closes.
            Undo.undoRedoPerformed -= Refresh;
            EditorSceneManager.activeSceneChangedInEditMode -= OnScene;
            StopPreview();
        }

        private void OnScene(Scene before, Scene now)
        {
            _strength = 0f;
            _showsDay = false;
            StopPreview(); // what it knows belongs to the other scene
            Refresh();
        }

        private void StopPreview()
        {
            var preview = _preview;
            _preview = null; // first: putting back can change the active scene for a moment, which comes here again
            preview?.Dispose();
        }

        private void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingLeft = root.style.paddingRight = root.style.paddingTop = 8;
            _tabs = new VisualElement();
            _tabs.style.flexDirection = FlexDirection.Row;
            _tabs.style.marginBottom = 6;
            root.Add(_tabs);
            _page = new ScrollView();
            _page.style.flexGrow = 1;
            root.Add(_page);
            _problems = new VisualElement();
            _problems.style.flexShrink = 0;
            root.Add(_problems);
            var footer = ToolUi.Note("Players see changes after a new web build. A new kind, or another order, also needs a new server, put online together with it.");
            footer.style.flexShrink = 0;
            root.Add(footer);
            Refresh();
        }

        private void Refresh()
        {
            if (_page == null)
            {
                return;
            }

            var at = _page.scrollOffset;
            _tabs.Clear();
            foreach (var tab in new[] { KindsTab, PlanTab, DayTab })
            {
                _tabs.Add(ToolUi.Button(tab, () => { _tab = tab; Refresh(); }, primary: tab == _tab));
            }

            _page.Clear();
            var catalog = WeatherEdits.Load();
            if (catalog == null || catalog.Kinds.Count == 0)
            {
                _page.Add(ToolUi.Note("There is no weather yet."));
                _page.Add(ToolUi.Button("Make the first kinds", () => { WeatherContentGenerator.Create(); Refresh(); }, primary: true));
                return;
            }

            if (_tab == DayTab)
            {
                foreach (var day in catalog.Days)
                {
                    ShowDay(catalog, day);
                }
            }
            else if (_tab == PlanTab)
            {
                foreach (var plan in catalog.Plans)
                {
                    ShowPlan(catalog, plan);
                }
            }
            else
            {
                ShowKind(catalog);
            }

            ShowProblems(catalog);
            _page.schedule.Execute(() => _page.scrollOffset = at);
        }

        private void ShowProblems(WeatherCatalog catalog)
        {
            _problems.Clear();
            ToolUi.ShowProblems(_problems, catalog.Validate(), "Everything is in order.");
        }

        // ------------------------------------------------------------------ kinds

        private void ShowKind(WeatherCatalog catalog)
        {
            _kind = Mathf.Clamp(_kind, 0, catalog.Kinds.Count - 1);
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            for (var i = 0; i < catalog.Kinds.Count; i++)
            {
                var kind = i;
                row.Add(ToolUi.Button(catalog.Kinds[i].DisplayName, () => { _kind = kind; Refresh(); }, primary: i == _kind));
            }

            _page.Add(row);
            var weather = catalog.Kinds[_kind];
            if (_kind == WeatherState.Clear)
            {
                _page.Add(ToolUi.Note("Clear is the map as it was made. There is nothing to set: change the map's own light instead."));
                PreviewNow(catalog);
                return;
            }

            var show = ToolUi.Section("Look at it", "In the Scene view, with the map open. Everything goes back when this window closes. " +
                                                    "The leaves and the sea change only in the game, and nothing falls here.");
            var slider = new Slider(0f, 100f) { value = _strength, showInputField = true };
            slider.RegisterValueChangedCallback(change => { _strength = change.newValue; PreviewNow(catalog); });
            slider.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
            show.Add(ToolUi.Field("How much of it (%)", slider));
            _page.Add(show);

            var section = ToolUi.Section("How it looks", "Against the map's own evening: 1 is as the map has it.");
            var data = new SerializedObject(weather);
            var fog = ToolUi.Note(WeatherEdits.FogWords(weather));
            foreach (var (field, name) in Fields)
            {
                section.Add(new PropertyField(data.FindProperty(field), name));
            }

            section.Bind(data);
            section.TrackSerializedObjectValue(data, _ =>
            {
                fog.text = WeatherEdits.FogWords(weather);
                ShowProblems(catalog);
                PreviewNow(catalog);
            });
            section.Add(fog);
            _page.Add(section);
            _page.Add(ToolUi.Button("Save", AssetDatabase.SaveAssets));
            PreviewNow(catalog);
        }

        private void PreviewNow(WeatherCatalog catalog)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || _strength <= 0f || _kind == WeatherState.Clear)
            {
                _preview?.PutBack();
                return;
            }

            _preview ??= new WeatherPreview();
            var shares = new float[catalog.Kinds.Count];
            shares[_kind] = _strength / 100f;
            shares[WeatherState.Clear] += 1f - _strength / 100f;
            _preview.Show(catalog, shares);
        }

        // ------------------------------------------------------------------ day and night

        private void ShowDay(WeatherCatalog catalog, DayProfile day)
        {
            if (day == null || day.Moments.Count < 2)
            {
                return;
            }

            var show = ToolUi.Section("Look at it", "In the Scene view, with the map open and clear weather. Everything goes back when this window closes.");
            var time = ToolUi.Note(string.Empty);
            var slider = new Slider(0f, 23.99f) { value = _hour, showInputField = true };

            void Look()
            {
                time.text = _showsDay ? $"{DayState.Words(_hour * 60d)}, between {day.Around(_hour).From.Name} and {day.Around(_hour).To.Name}." : "Move the slider to see a time of day.";
                if (!_showsDay || EditorApplication.isPlayingOrWillChangePlaymode || day.Validate().Count > 0)
                {
                    _preview?.PutBack();
                    return;
                }

                _preview ??= new WeatherPreview();
                var shares = new float[catalog.Kinds.Count];
                shares[WeatherState.Clear] = 1f;
                _preview.Show(catalog, shares, day, _hour * 60d);
            }

            slider.RegisterValueChangedCallback(change => { (_hour, _showsDay) = (change.newValue, true); Look(); });
            slider.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
            show.Add(ToolUi.Field("Hour", slider));
            show.Add(time);
            show.Add(ToolUi.Button("The map's own evening again", () => { _showsDay = false; Look(); }));
            _page.Add(show);

            var section = ToolUi.Section($"{day.MapId}: the moments of a day", "Between two of them everything is mixed. One of them is the map's own picture.");
            var data = new SerializedObject(day);
            foreach (var field in new[] { nameof(DayProfile.Moments), nameof(DayProfile.SunDegreesPerHour), nameof(DayProfile.MoonHeight) })
            {
                section.Add(new PropertyField(data.FindProperty(field)));
            }

            section.Bind(data);
            section.TrackSerializedObjectValue(data, _ =>
            {
                ShowProblems(catalog);
                Look();
            });
            section.Add(ToolUi.Button("Save", AssetDatabase.SaveAssets));
            _page.Add(section);
            Look();
        }

        // ------------------------------------------------------------------ when

        private void ShowPlan(WeatherCatalog catalog, WeatherPlan plan)
        {
            if (plan == null)
            {
                return;
            }

            var section = ToolUi.Section($"{plan.MapId}: {plan.DisplayName}", "A server starts with the first line. An admin can choose each of them at any time.");
            var data = new SerializedObject(plan);
            section.Add(new PropertyField(data.FindProperty(nameof(WeatherPlan.DisplayName)), "Name"));
            section.Add(new PropertyField(data.FindProperty(nameof(WeatherPlan.Turns)), "Weather"));
            section.Add(new PropertyField(data.FindProperty(nameof(WeatherPlan.ChangeSeconds)), "A change takes (s)"));
            section.Bind(data);
            var words = ToolUi.Note(string.Empty);
            section.Add(words);

            void Say()
            {
                ShowProblems(catalog);
                if (plan.Validate(catalog).Count > 0)
                {
                    words.text = "No example while something is wrong.";
                    return;
                }

                var shares = WeatherEdits.Shares(plan);
                var parts = new string[shares.Length];
                for (var i = 0; i < parts.Length; i++)
                {
                    parts[i] = string.Format(CultureInfo.InvariantCulture, "{0} {1:0} %", plan.Turns[i].Weather.DisplayName, shares[i]);
                }

                words.text = $"Of the time: {string.Join(", ", parts)}\n\nAn example of three hours:\n{string.Join("\n", WeatherEdits.Sample(catalog, plan, (ulong)_seed))}";
            }

            section.TrackSerializedObjectValue(data, _ => Say());
            section.Add(ToolUi.Button("Another example", () => { _seed++; Say(); }));
            section.Add(ToolUi.Button("Save", AssetDatabase.SaveAssets));
            _page.Add(section);
            Say();
        }
    }
}
