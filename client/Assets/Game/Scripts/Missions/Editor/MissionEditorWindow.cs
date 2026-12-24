using System;
using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using Game.Inventory;
using Game.Inventory.Editor;
using Game.Inventory.Match;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace Game.Missions.Editor
{
    /// <summary>
    /// The Mission Editor (ADR 013): what players read, the steps, what is in the crate and how long until it can be done
    /// again. Plain words only; the rules are in <see cref="MissionEdits"/>.
    /// </summary>
    public sealed class MissionEditorWindow : EditorWindow
    {
        private const string HoldWords = "Hold F until the bar is full", StayWords = "Stay at the place";

        [SerializeField] private string _missionId = string.Empty;

        private ScrollView _list, _page;
        private VisualElement _problems;
        private Label _playing;
        private uint _shownHash;

        [MenuItem("Tools/Mission Editor", priority = 1)]
        public static void Open() => GetWindow<MissionEditorWindow>("Mission Editor");

        private static MissionCatalog Catalog => MissionEdits.LoadCatalog();

        private MissionDefinition Mission
        {
            get
            {
                var missions = Catalog != null ? Catalog.Missions.Where(m => m != null).ToArray() : Array.Empty<MissionDefinition>();
                return missions.FirstOrDefault(m => m.Id == _missionId) ?? missions.FirstOrDefault();
            }
        }

        private void OnEnable()
        {
            minSize = new Vector2(820f, 560f);
            Undo.undoRedoPerformed += OnUndo;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            EditorSceneManager.activeSceneChangedInEditMode += OnSceneChanged;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndo;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorSceneManager.activeSceneChangedInEditMode -= OnSceneChanged;
        }

        private void OnPlayModeChanged(PlayModeStateChange change) => Refresh();

        private void OnSceneChanged(Scene before, Scene after) => Refresh();

        private void OnUndo()
        {
            if (Mission != null)
            {
                AssetDatabase.SaveAssetIfDirty(Mission); // a change is saved at once, so taking it back is too
            }

            Refresh();
        }

        private void OnFocus()
        {
            // The Inspector or git may have changed something. Only then, or a click would lose what it points at.
            if (_page != null && Catalog != null && Catalog.ComputeHash() != _shownHash)
            {
                Refresh();
            }
        }

        private void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingLeft = root.style.paddingRight = root.style.paddingTop = 8;
            _playing = new Label("The game is running. Stop it to change missions.");
            _playing.style.color = ToolUi.Bad;
            root.Add(_playing);

            var body = new VisualElement();
            body.style.flexDirection = FlexDirection.Row;
            body.style.flexGrow = 1;
            body.style.flexShrink = 1;
            body.style.minHeight = 0;
            _list = new ScrollView();
            _list.style.width = 210;
            _list.style.flexShrink = 0;
            _list.style.marginRight = 8;
            _page = new ScrollView();
            _page.style.flexGrow = 1;
            _page.style.flexShrink = 1;
            body.Add(_list);
            body.Add(_page);
            root.Add(body);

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
            _list.Clear();
            _page.Clear();
            var catalog = Catalog;
            if (catalog == null)
            {
                _page.Add(ToolUi.Button("Make the first missions", () =>
                {
                    MissionContentGenerator.Ensure();
                    Refresh();
                }, primary: true));
                return;
            }

            _shownHash = catalog.ComputeHash();
            var open = Mission;
            foreach (var mission in catalog.Missions.Where(m => m != null))
            {
                var id = mission.Id;
                var button = ToolUi.Button($"{mission.Title}\n{mission.Place}", () =>
                {
                    _missionId = id;
                    Refresh();
                });
                button.style.height = 42;
                button.style.unityTextAlign = TextAnchor.MiddleLeft;
                button.style.color = mission == open ? ToolUi.Accent : ToolUi.Muted;
                button.style.unityFontStyleAndWeight = mission == open ? FontStyle.Bold : FontStyle.Normal;
                _list.Add(button);
            }

            if (open != null)
            {
                BuildPage(open);
                _page.schedule.Execute(() => _page.scrollOffset = at);
            }
        }

        private void BuildPage(MissionDefinition mission)
        {
            var check = ToolUi.Section("Check");
            _problems = new VisualElement();
            check.Add(_problems);
            _page.Add(check);
            ShowProblems(mission);

            var texts = ToolUi.Section("What players read");
            texts.Add(Text("Name", mission.Title, "Change mission name", value => mission.Title = value));
            texts.Add(Text("Place", mission.Place, "Change place name", value => mission.Place = value));
            _page.Add(texts);

            var stations = MissionEdits.StationsIn(SceneManager.GetActiveScene());
            var steps = ToolUi.Section("Steps", stations.Count > 0
                ? "Players do them from top to bottom."
                : "Players do them from top to bottom. Open the Alder Vale map to choose other places.");
            for (var i = 0; i < mission.Steps.Length; i++)
            {
                steps.Add(StepBox(mission, i, stations));
            }

            steps.Add(ToolUi.Button("Add a step", () => Change("Add step", () => MissionEdits.AddStep(mission), true)));
            _page.Add(steps);

            var items = MissionEdits.Items();
            var crate = ToolUi.Section("In the crate", "Appears in front of the player after the last step. Everybody can open it.");
            for (var i = 0; i < mission.Rewards.Length; i++)
            {
                crate.Add(RewardRow(mission, i, items));
            }

            Button add = null;
            add = ToolUi.Button("Add a thing...", () => new LootItemDropdown(items, Array.Empty<LootTableDefinition>(),
                id => Change("Add to crate", () => MissionEdits.AddReward(mission, id), true)).Show(add.worldBound));
            add.style.alignSelf = Align.FlexStart;
            crate.Add(add);
            _page.Add(crate);

            var again = ToolUi.Section("Again");
            var minutes = new IntegerField { value = mission.RepeatMinutes, isDelayed = true };
            minutes.RegisterValueChangedCallback(e => Change("Change waiting time", () => mission.RepeatMinutes = Mathf.Max(0, e.newValue)));
            again.Add(ToolUi.Field("Waiting time (minutes)", minutes, "until the same player can do it again; 0 = at once"));
            _page.Add(again);
        }

        private VisualElement StepBox(MissionDefinition mission, int index, SortedDictionary<string, string> stations)
        {
            var step = mission.Steps[index];
            var box = new VisualElement();
            box.style.marginBottom = 8;
            box.style.paddingLeft = box.style.paddingRight = box.style.paddingTop = box.style.paddingBottom = 6;
            ToolUi.Round(box, 4);
            ToolUi.Border(box, ToolUi.Line);

            var heading = new Label($"Step {index + 1}");
            heading.style.unityFontStyleAndWeight = FontStyle.Bold;
            heading.style.flexGrow = 1;
            var up = ToolUi.Button("Earlier", () => Change("Move step", () => MissionEdits.MoveStep(mission, index, -1), true));
            var down = ToolUi.Button("Later", () => Change("Move step", () => MissionEdits.MoveStep(mission, index, 1), true));
            up.SetEnabled(index > 0);
            down.SetEnabled(index < mission.Steps.Length - 1);
            var remove = ToolUi.Button("Remove", () =>
            {
                if (EditorUtility.DisplayDialog("Remove this step?", $"\"{step.Text}\" goes away. Ctrl+Z brings it back.", "Remove", "Keep"))
                {
                    Change("Remove step", () => MissionEdits.RemoveStep(mission, index), true);
                }
            });
            box.Add(ToolUi.Row(heading, up, down, remove));

            box.Add(Text("Players read", step.Text, "Change step text", value => step.Text = value));
            var ids = stations.Keys.ToList();
            if (!ids.Contains(step.StationId))
            {
                ids.Insert(0, step.StationId);
            }

            string Name(string id) => stations.TryGetValue(id ?? string.Empty, out var name) ? name : string.IsNullOrEmpty(id) ? "(choose a place)" : id;
            var place = new PopupField<string>(ids, step.StationId, Name, Name);
            place.SetEnabled(stations.Count > 0);
            place.RegisterValueChangedCallback(e => Change("Change place", () => step.StationId = e.newValue));
            box.Add(ToolUi.Field("Place on the map", place));

            var kind = new PopupField<string>(new List<string> { HoldWords, StayWords }, step.Kind == MissionStepKind.Hold ? HoldWords : StayWords);
            kind.RegisterValueChangedCallback(e => Change("Change step", () =>
                step.Kind = e.newValue == HoldWords ? MissionStepKind.Hold : MissionStepKind.Stay));
            box.Add(ToolUi.Field("What to do", kind));
            box.Add(Number("How long (seconds)", step.Seconds, "Change time", value => step.Seconds = value, null));
            box.Add(Number("How near (metres)", step.RadiusM, "Change distance", value => step.RadiusM = value, null));
            box.Add(Number("Zombies hear it (metres)", step.NoiseM, "Change noise", value => step.NoiseM = value, "0 = silent. As far as a normal zombie really hears it: running feet about 12, a rifle shot about 45."));
            AddGuard(box, step.Guard);
            return box;
        }

        private static readonly Dictionary<MissionGuardWhen, string> WhenWords = new Dictionary<MissionGuardWhen, string>
        {
            { MissionGuardWhen.OnArrival, "A player on this step comes near" },
            { MissionGuardWhen.OnNoise, "The work is heard" },
            { MissionGuardWhen.AtLastStep, "Only the last step is left" },
        };

        /// <summary>Kind and moment are only shown when guards come at all.</summary>
        private void AddGuard(VisualElement box, MissionGuard guard)
        {
            var number = new IntegerField { value = guard.Number, isDelayed = true };
            number.RegisterValueChangedCallback(e => Change("Change guards", () =>
            {
                guard.Number = Mathf.Clamp(e.newValue, 0, MissionDefinition.MaxGuards);
                if (guard.IsSet && string.IsNullOrWhiteSpace(guard.ZombieId))
                {
                    guard.ZombieId = MissionEdits.ZombieKinds().Keys.FirstOrDefault() ?? string.Empty;
                }
            }, true));
            box.Add(ToolUi.Field("Zombies that guard it", number, $"0 = none, at most {MissionDefinition.MaxGuards}; once per run of the mission"));
            if (!guard.IsSet)
            {
                return;
            }

            var kinds = MissionEdits.ZombieKinds();
            var ids = kinds.Keys.ToList();
            if (!ids.Contains(guard.ZombieId))
            {
                ids.Insert(0, guard.ZombieId);
            }

            string Kind(string id) => kinds.TryGetValue(id, out var name) ? name : $"{id} (gone)";
            var kind = new PopupField<string>(ids, guard.ZombieId, Kind, Kind);
            kind.RegisterValueChangedCallback(e => Change("Change kind of guard", () => guard.ZombieId = e.newValue));
            box.Add(ToolUi.Field("Kind of zombie", kind));

            string When(MissionGuardWhen moment) => WhenWords[moment];
            var when = new PopupField<MissionGuardWhen>(WhenWords.Keys.ToList(), guard.When, When, When);
            when.RegisterValueChangedCallback(e => Change("Change when guards come", () => guard.When = e.newValue));
            box.Add(ToolUi.Field("They come when", when));
        }

        private VisualElement RewardRow(MissionDefinition mission, int index, ItemDefinition[] items)
        {
            var reward = mission.Rewards[index];
            var item = items.FirstOrDefault(i => i.Id == reward.ItemId);
            var amount = new IntegerField { value = reward.Amount, isDelayed = true };
            amount.RegisterValueChangedCallback(e => Change("Change amount", () => reward.Amount = Mathf.Max(1, e.newValue)));
            var row = ToolUi.Field(item != null ? LootWords.Item(item) : $"{reward.ItemId} (does not exist any more)", amount);
            amount.style.maxWidth = 80;
            row.Add(ToolUi.Button("Remove", () => Change("Remove from crate", () => MissionEdits.RemoveReward(mission, index), true)));
            return row;
        }

        private VisualElement Text(string name, string value, string what, Action<string> set)
        {
            var field = new TextField { value = value, isDelayed = true };
            field.RegisterValueChangedCallback(e => Change(what, () => set(e.newValue.Trim())));
            return ToolUi.Field(name, field);
        }

        private VisualElement Number(string name, float value, string what, Action<float> set, string hint)
        {
            var field = new FloatField { value = value, isDelayed = true };
            field.RegisterValueChangedCallback(e => Change(what, () => set(Mathf.Max(0f, e.newValue))));
            return ToolUi.Field(name, field, hint);
        }

        /// <summary>One change: it can be undone, and it is saved at once.</summary>
        /// <param name="rebuild">Rows came or went.</param>
        private void Change(string what, Action change, bool rebuild = false)
        {
            var mission = Mission;
            Undo.RecordObject(mission, what);
            change();
            EditorUtility.SetDirty(mission);
            AssetDatabase.SaveAssetIfDirty(mission);
            _shownHash = Catalog.ComputeHash();
            if (rebuild)
            {
                Refresh();
            }
            else
            {
                ShowProblems(mission);
            }
        }

        private void ShowProblems(MissionDefinition mission) =>
            ToolUi.ShowProblems(_problems, MissionEdits.Problems(mission, MissionEdits.Items())
                .Concat(MissionEdits.MapProblems(Catalog, MissionEdits.StationsIn(SceneManager.GetActiveScene()).Keys)
                    .Where(p => p.StartsWith(mission.Title + ":", StringComparison.Ordinal))).ToList(), "This mission works.");
    }
}
