using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.DevTools.AnimationReview;
using Game.DevTools.Editor;
using Game.DevTools.ModelManager;
using Game.Inventory.Editor;
using Game.Net.Combat;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>
    /// The Weapon Creator (ADR 012): all weapons on the left, everything about one of them on the right. The window holds the
    /// chosen weapon, the summary and the problems; the pages are <see cref="WeaponTab"/>s and the rules are in
    /// <see cref="WeaponCreation"/>, <see cref="WeaponEdits"/> and <see cref="WeaponNumbers"/>.
    /// </summary>
    public sealed class WeaponCreatorWindow : EditorWindow
    {
        public enum Tab
        {
            Basics,
            DamageAndFire,
            Handling,
            Model,
            Attachments,
            Sounds,
            WhereToFindIt,
            Compare,
            AllValues,
        }

        private const string Title = "Weapon Creator";
        private const string NoComparison = "-";

        /// <summary>Checking everything takes a moment, so it waits until a slider stands still.</summary>
        private const long CheckDelayMs = 250;

        private static readonly string[] TabNames =
        {
            "Basics", "Damage and fire", "Handling", "Model", "Attachments", "Sounds", "Where to find it", "Compare", "All values",
        };

        [SerializeField] private string _weaponId = string.Empty;
        [SerializeField] private string _compareId = string.Empty;
        [SerializeField] private Tab _tab;
        [SerializeField] private bool _isNew;
        [SerializeField] private string _newName = string.Empty;
        [SerializeField] private string _sourceId = string.Empty;
        [SerializeField] private string _secondId = string.Empty;
        [SerializeField] private WeaponClass _newType = WeaponClass.AssaultRifle;
        [SerializeField] private string _startName = string.Empty;
        [SerializeField] private GameObject _newModel;
        [SerializeField] private bool _fitHands = true;
        [SerializeField] private string _search = string.Empty;
        [SerializeField] private WeaponList.Order _order;

        private WeaponTab[] _tabs = Array.Empty<WeaponTab>();
        private List<WeaponCreation.Problem> _problems = new List<WeaponCreation.Problem>();
        private IVisualElementScheduledItem _check;

        private List<WeaponChecklist.Step> _steps = new List<WeaponChecklist.Step>();
        private ModelPictures _pictures;
        private VisualElement _stepHost;
        private VisualElement _body, _list, _otherProblems, _right, _summary, _problemHost;
        private VisualElement _playing;
        private Label _kind, _id;
        private TextField _name;
        private Image _icon;
        private Button _save;

        /// <summary>The weapon that is open, null when there is none.</summary>
        public WeaponDefinition Weapon { get; private set; }

        internal WeaponCatalog Catalog { get; private set; }

        /// <summary>What the summary and the charts compare with, or null.</summary>
        internal WeaponDefinition Comparison { get; private set; }

        /// <summary>One more to compare with, on the page Compare only.</summary>
        internal WeaponDefinition Second { get; private set; }

        /// <summary>Every weapon, sorted by type and then as in the catalog.</summary>
        internal List<WeaponDefinition> Weapons { get; private set; } = new List<WeaponDefinition>();

        [MenuItem("Tools/Weapon Creator", priority = 1)]
        private static void OpenFromMenu() => Open();

        /// <summary>The Model Manager's button "Hands and parts..." leads here; it does not know this window.</summary>
        [InitializeOnLoadMethod]
        private static void JoinModelManager() => ModelManagerWindow.OpenWeapon = id =>
        {
            var window = Open(id);
            window.Focus();
            window.ShowTab(Tab.Model);
        };

        /// <summary>Another tool or Undo changed the weapons or the ammo.</summary>
        internal static void ReloadAll()
        {
            foreach (var window in Resources.FindObjectsOfTypeAll<WeaponCreatorWindow>())
            {
                window.Reload();
            }
        }

        /// <summary>Opens the window, on a weapon when one is named.</summary>
        public static WeaponCreatorWindow Open(string weaponId = null)
        {
            var window = GetWindow<WeaponCreatorWindow>(Title);
            if (weaponId != null)
            {
                window.Select(weaponId);
            }

            return window;
        }

        public void Select(string weaponId)
        {
            _weaponId = weaponId;
            _compareId = string.Empty;
            _isNew = false;
            Reload();
        }

        public void ShowTab(Tab tab)
        {
            _tab = tab;
            _isNew = false;
            Reload();
        }

        /// <summary>Opens the form for a new weapon.</summary>
        public void OpenNewForm()
        {
            _isNew = true;
            _newName = _startName = _sourceId = string.Empty;
            _newModel = null;
            _newType = Weapon != null ? Weapon.Class : WeaponClass.AssaultRifle;
            Reload();
        }

        private void OnEnable()
        {
            minSize = new Vector2(1000f, 650f);
            Undo.undoRedoPerformed += OnUndo;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndo;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            foreach (var tab in _tabs)
            {
                tab.Leave();
            }

            _pictures?.Dispose();
            _pictures = null;
        }

        private void OnDestroy()
        {
            if (!EditorApplication.isPlayingOrWillChangePlaymode)
            {
                AssetDatabase.SaveAssets();
            }
        }

        private void OnUndo()
        {
            // A change of the loot is saved at once, so taking it back is too.
            foreach (var table in ItemContentGenerator.FindTables())
            {
                AssetDatabase.SaveAssetIfDirty(table);
            }

            // The copy of a model is a file, which Undo does not know.
            if (!EditorApplication.isPlayingOrWillChangePlaymode)
            {
                foreach (var weapon in Weapons.Where(w => w != null && LocalWeaponSetup.IsOld(w.ModelId)))
                {
                    LocalWeaponSetup.Refresh(weapon.ModelId);
                }
            }

            Reload();
        }

        private void OnPlayModeChanged(PlayModeStateChange change) => Reload();

        /// <summary>Another tool may have changed something.</summary>
        private void OnFocus()
        {
            if (Weapon == null)
            {
                Reload(); // there may be weapons now
            }
            else if (!_isNew)
            {
                Refresh();
            }
        }

        // ------------------------------------------------------------------ building

        private void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingLeft = root.style.paddingRight = root.style.paddingTop = 8;

            var running = new Label("The game is running. Stop it to change weapons.");
            running.style.color = ToolUi.Bad;
            running.style.marginRight = 8;
            _playing = ToolUi.Row(running, ToolUi.Button("Stop the game", EditorApplication.ExitPlaymode));
            _playing.style.marginBottom = 8;
            root.Add(_playing);

            _list = new VisualElement();
            _otherProblems = new VisualElement();
            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.style.flexGrow = 1;
            scroll.Add(_list);
            scroll.Add(_otherProblems);
            var left = new VisualElement();
            left.style.width = 250;
            left.style.flexShrink = 0;
            left.style.marginRight = 8;
            var add = ToolUi.Button("New weapon...", OpenNewForm, "Makes a weapon from a copy of another one.", primary: true);
            add.style.marginBottom = 8;
            left.Add(add);
            var search = new TextField { value = _search, tooltip = "Parts of the name, the type or the ammo." };
            search.style.flexGrow = 1;
            search.RegisterValueChangedCallback(e =>
            {
                _search = e.newValue;
                BuildList();
            });
            left.Add(ToolUi.Row(new Label("Search"), search));
            var order = WeaponTab.Dropdown(WeaponList.Orders, WeaponList.Say, o =>
            {
                _order = o;
                BuildList();
            });
            order.SetValueWithoutNotify(WeaponList.Say(_order));
            order.style.flexGrow = 1;
            var sorting = ToolUi.Row(new Label("Sorted"), order);
            sorting.style.marginBottom = 6;
            left.Add(sorting);
            left.Add(scroll);

            _right = Filling();
            _body = Filling();
            _body.style.flexDirection = FlexDirection.Row;
            _body.Add(left);
            _body.Add(_right);
            root.Add(_body);

            var note = ToolUi.Note("Players get numbers when you publish them. New weapons, models and sounds need a new build of the server and the game.");
            note.style.flexGrow = 1;
            note.style.marginBottom = 0;
            _save = ToolUi.Button("Save", Save);
            var publish = ToolUi.Button("Publish...", () => PublishWindow.Open(), "Sends the numbers of all weapons to the game, or gets older ones back.");
            var footer = ToolUi.Row(note, publish, _save);
            footer.style.flexShrink = 0;
            footer.style.marginTop = footer.style.marginBottom = 6;
            root.Add(footer);

            _tabs = new WeaponTab[]
            {
                new BasicsTab(this), new DamageTab(this), new HandlingTab(this), new ModelTab(this), new AttachmentsTab(this), new SoundsTab(this), new LootTab(this),
                new CompareTab(this), new AllValuesTab(this),
            };
            _check = root.schedule.Execute(Check);
            Reload();
        }

        private static VisualElement Filling()
        {
            var element = new VisualElement();
            element.style.flexGrow = 1;
            element.style.flexShrink = 1;
            element.style.minWidth = element.style.minHeight = 0;
            return element;
        }

        /// <summary>Reads everything again and builds the right side new.</summary>
        internal void Reload()
        {
            if (_body == null)
            {
                return; // the window is not built yet, and will read the fields then
            }

            foreach (var tab in _tabs)
            {
                tab.Leave();
            }

            var playing = EditorApplication.isPlayingOrWillChangePlaymode;
            _playing.style.display = playing ? DisplayStyle.Flex : DisplayStyle.None;
            _body.SetEnabled(!playing);
            _right.Clear();
            _problemHost = _stepHost = null;
            Catalog = ItemContentGenerator.LoadItems().Weapons;
            Weapons = Catalog == null
                ? new List<WeaponDefinition>()
                : Catalog.Weapons.Where(w => w != null).OrderBy(w => Array.IndexOf(WeaponWords.Types, w.Class)).ToList();
            Weapon = Weapons.Find(w => w.Id == _weaponId) ?? Weapons.FirstOrDefault();
            if (Weapon == null)
            {
                _list.Clear();
                _right.Add(ToolUi.Note("There are no weapons yet. Use the menu Tools > Setup > Create Item Content."));
                RefreshSave();
                return;
            }

            _weaponId = Weapon.Id;
            FindComparison();
            if (_isNew)
            {
                BuildNewForm();
            }
            else if (!playing)
            {
                BuildDetail();
            }

            BuildList();
            Refresh();
        }

        private void BuildDetail()
        {
            _icon = new Image { scaleMode = ScaleMode.ScaleToFit };
            _icon.style.width = 96;
            _icon.style.height = 48;
            _icon.style.marginRight = 10;
            _name = new TextField { isDelayed = true, tooltip = "The name players see." };
            _name.style.width = 260;
            _name.style.fontSize = 15;
            _name.RegisterValueChangedCallback(e => Rename(e.newValue));
            _kind = new Label();
            _kind.style.marginLeft = 8;
            _id = new Label { tooltip = "The game and saved characters know the weapon by this. It can never change." };
            _id.style.color = ToolUi.Muted;
            _id.style.fontSize = 10;
            _id.style.marginLeft = 4;
            var names = new VisualElement();
            names.style.flexGrow = 1;
            names.Add(ToolUi.Row(_name, _kind));
            names.Add(_id);
            var header = ToolUi.Row(_icon, names,
                ToolUi.Button("Try it", () => TryIt(false), "Starts the game on the test map with this weapon in your hands.", primary: true),
                ToolUi.Button("Firing range", () => TryIt(true),
                    "Starts the game in front of targets at 5 to 150 metres, and shows how many shots and how long this weapon needs."),
                ToolUi.Button("Delete...", AskDelete));
            header.style.flexShrink = 0;
            header.style.marginBottom = 4;
            _right.Add(header);

            _problemHost = new VisualElement();
            _problemHost.style.flexShrink = 0;
            _problemHost.style.marginBottom = 6;
            _right.Add(_problemHost);
            ShowProblems();

            _stepHost = new VisualElement();
            _stepHost.style.flexShrink = 0;
            _right.Add(_stepHost);
            ShowSteps();

            _summary = new VisualElement();
            _summary.style.flexShrink = 0;
            _right.Add(_summary);

            var tabs = ToolUi.Row();
            tabs.style.flexShrink = 0;
            tabs.style.marginBottom = 8;
            for (var i = 0; i < TabNames.Length; i++)
            {
                var tab = (Tab)i;
                var button = ToolUi.Button(TabNames[i], () => ShowTab(tab));
                MarkChosen(button, tab == _tab);
                tabs.Add(button);
            }

            _right.Add(tabs);
            var open = _tabs[(int)_tab];
            open.Rebuild();
            _right.Add(open.Root);
        }

        /// <summary>One of some buttons beside each other is the one that is on.</summary>
        internal static void MarkChosen(Button button, bool isChosen)
        {
            button.style.unityFontStyleAndWeight = isChosen ? FontStyle.Bold : FontStyle.Normal;
            button.style.color = isChosen ? ToolUi.Accent : ToolUi.Muted;
            button.style.borderBottomWidth = isChosen ? 2 : 0;
            button.style.borderBottomColor = ToolUi.Accent;
        }

        private void BuildList()
        {
            _list.Clear();
            if (Catalog == null)
            {
                return;
            }

            var shown = WeaponList.Show(Catalog, _search, _order);
            if (shown.Count == 0)
            {
                _list.Add(ToolUi.Note("No weapon has this name."));
            }

            foreach (var weapon in shown)
            {
                var icon = new Image { sprite = Icon(weapon.IconId), scaleMode = ScaleMode.ScaleToFit };
                icon.style.width = 72;
                icon.style.height = 40;
                icon.style.marginRight = 6;
                var name = new Label(WeaponWords.Name(weapon));
                var type = new Label(WeaponWords.Type(weapon.Class));
                type.style.color = ToolUi.Muted;
                type.style.fontSize = 10;
                var names = new VisualElement();
                names.style.flexGrow = 1;
                names.style.flexShrink = 1;
                name.style.whiteSpace = WhiteSpace.Normal;
                names.Add(name);
                names.Add(type);
                var row = ToolUi.Row(icon, names);
                if (_problems.Any(p => p.Weapon == weapon))
                {
                    var mark = new Label("!") { tooltip = "Something is wrong with this weapon. Click to see it." };
                    mark.style.color = ToolUi.Bad;
                    mark.style.unityFontStyleAndWeight = FontStyle.Bold;
                    row.Add(mark);
                }

                var open = weapon == Weapon && !_isNew;
                name.style.unityFontStyleAndWeight = open ? FontStyle.Bold : FontStyle.Normal;
                row.style.minHeight = 46;
                row.style.paddingLeft = row.style.paddingRight = 6;
                ToolUi.Round(row, 3);
                ToolUi.Border(row, open ? ToolUi.Accent : Color.clear);
                row.RegisterCallback<ClickEvent>(_ => Select(weapon.Id));
                _list.Add(row);
            }
        }

        // ------------------------------------------------------------------ a new weapon

        private void BuildNewForm()
        {
            var page = new ScrollView(ScrollViewMode.Vertical);
            page.style.flexGrow = 1;
            _right.Add(page);
            var items = ItemContentGenerator.LoadItems().Items;
            var taken = items != null ? WeaponCreation.TakenIds(Catalog, items) : new HashSet<string>();

            var kinds = ToolUi.Section("1. What kind of weapon?", "A gun can become another kind of gun later. A melee weapon stays one.");
            var kindRow = ToolUi.Row();
            kindRow.style.flexWrap = Wrap.Wrap;
            foreach (var type in WeaponWords.Types)
            {
                var example = WeaponStarts.For(type).Select(s => WeaponStarts.Source(Catalog, s)).FirstOrDefault(w => w != null) ?? Weapons.Find(w => w.Class == type);
                if (example != null)
                {
                    kindRow.Add(Card(130f, Icon(example.IconId), WeaponWords.Type(type), null, type == _newType, () =>
                    {
                        (_newType, _startName, _sourceId, _newModel) = (type, string.Empty, string.Empty, null);
                        Reload();
                    }));
                }
            }

            kinds.Add(kindRow);
            page.Add(kinds);

            var starts = WeaponStarts.For(_newType).Where(s => WeaponStarts.Source(Catalog, s) != null).ToList();
            var same = Weapons.Where(w => w.Class == _newType).ToList();
            var start = starts.Find(s => s.Name == _startName);
            var copied = start == null ? same.Find(w => w.Id == _sourceId) : null;
            if (start == null && copied == null)
            {
                start = starts.FirstOrDefault();
                copied = start == null ? same.FirstOrDefault() : null;
            }

            (_startName, _sourceId) = (start?.Name ?? string.Empty, (start != null ? WeaponStarts.Source(Catalog, start) : copied)?.Id ?? string.Empty);
            var numbers = ToolUi.Section("2. Which numbers to begin with?", "You can change every number later.");
            var startRow = ToolUi.Row();
            startRow.style.flexWrap = Wrap.Wrap;
            startRow.style.alignItems = Align.Stretch;
            foreach (var option in starts)
            {
                startRow.Add(Card(230f, null, option.Name, option.Help + "\n" + WeaponStarts.Summary(Catalog, option), option == start, () =>
                {
                    _startName = option.Name;
                    Reload();
                }));
            }

            numbers.Add(startRow);
            var choices = new List<WeaponDefinition> { null };
            choices.AddRange(same);
            var from = WeaponTab.Dropdown(choices, w => w == null ? "-" : WeaponWords.Name(w), w =>
            {
                (_startName, _sourceId) = (string.Empty, w != null ? w.Id : string.Empty);
                Reload();
            });
            from.SetValueWithoutNotify(from.choices[Mathf.Max(0, choices.IndexOf(copied))]);
            numbers.Add(ToolUi.Field("Or a copy of", from, copied != null ? WeaponStarts.Summary(Catalog, copied) : "One of your weapons, as it is now."));
            page.Add(numbers);

            var source = Weapons.Find(w => w.Id == _sourceId);
            page.Add(NewModel(source));

            var end = ToolUi.Section("4. What is it called?");
            var problem = new Label();
            problem.style.color = ToolUi.Bad;
            problem.style.whiteSpace = WhiteSpace.Normal;
            var create = ToolUi.Button("Make the weapon", Create, primary: true);
            var name = new TextField { value = _newName };
            name.RegisterValueChangedCallback(e =>
            {
                _newName = e.newValue;
                CheckName();
            });
            end.Add(ToolUi.Field("Name", name, "What players read. You can change it later."));
            end.Add(problem);
            var buttons = ToolUi.Row(create, ToolUi.Button("Cancel", () => Select(_weaponId)));
            buttons.style.marginTop = 6;
            end.Add(buttons);
            end.Add(ToolUi.Note("Then a list shows what it still needs. Ctrl+Z takes the weapon back until it was in a build or in git."));
            page.Add(end);
            CheckName();

            void CheckName()
            {
                var why = WeaponCreation.NameProblem(_newName, taken);
                problem.text = _newName.Trim().Length == 0 ? "Type a name to go on." : why;
                problem.style.color = _newName.Trim().Length == 0 ? ToolUi.Muted : ToolUi.Bad;
                create.SetEnabled(why == null && source != null);
            }
        }

        private VisualElement NewModel(WeaponDefinition source)
        {
            var box = ToolUi.Section("3. What does it look like?");
            if (source == null)
            {
                return box;
            }

            var picture = new Image { scaleMode = ScaleMode.ScaleToFit };
            picture.style.width = 150;
            picture.style.height = 90;
            picture.style.marginRight = 10;
            var column = new VisualElement();
            column.style.flexShrink = 1;
            var choose = ToolUi.Button(_newModel == null ? "Choose a model..." : "Choose another one...", () =>
                ModelPickerWindow.Open("Choose a model for the new weapon", ModelNeed.Weapon, ModelSearch.CategoryOf(ModelTab.KindOf(_newType)), model =>
                {
                    _newModel = model;
                    Reload();
                }), "Shows the weapons of your packs.");
            var row = ToolUi.Row(choose);
            if (_newModel == null)
            {
                picture.sprite = Icon(source.IconId);
                column.Add(new Label($"It looks like {WeaponWords.Name(source)} until you choose a model. You can also do that later."));
            }
            else
            {
                _pictures ??= new ModelPictures();
                picture.image = _pictures.TryGet(_newModel, ModelNeed.Weapon);
                if (picture.image == null)
                {
                    picture.schedule.Execute(() => picture.image = _pictures?.Take(_newModel, ModelNeed.Weapon));
                }

                column.Add(new Label(ModelSearch.Nice(_newModel.name)));
                row.Add(ToolUi.Button("Decide later", () =>
                {
                    _newModel = null;
                    Reload();
                }));
                var fit = new Toggle { text = "Put the hands on it right away (takes a while, you see how far it is)", value = _fitHands };
                fit.RegisterValueChangedCallback(e => _fitHands = e.newValue);
                column.Add(fit);
            }

            row.style.marginTop = 6;
            column.Add(row);
            box.Add(ToolUi.Row(picture, column));
            return box;
        }

        /// <summary>One of some things to choose from.</summary>
        private static VisualElement Card(float width, Sprite picture, string name, string text, bool isChosen, Action click)
        {
            var card = new VisualElement();
            card.style.width = width;
            card.style.marginRight = card.style.marginBottom = 6;
            card.style.paddingLeft = card.style.paddingRight = 8;
            card.style.paddingTop = card.style.paddingBottom = 6;
            ToolUi.Round(card, 4);
            ToolUi.Border(card, isChosen ? ToolUi.Accent : ToolUi.Line, 2);
            if (picture != null)
            {
                var image = new Image { sprite = picture, scaleMode = ScaleMode.ScaleToFit };
                image.style.height = 50;
                card.Add(image);
            }

            var title = new Label(name);
            title.style.unityFontStyleAndWeight = isChosen ? FontStyle.Bold : FontStyle.Normal;
            title.style.unityTextAlign = text == null ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft;
            card.Add(title);
            if (text != null)
            {
                card.Add(ToolUi.Note(text));
            }

            card.RegisterCallback<ClickEvent>(_ => click());
            return card;
        }

        private void Create()
        {
            var source = Weapons.Find(w => w.Id == _sourceId);
            var start = WeaponStarts.For(_newType).FirstOrDefault(s => s.Name == _startName);
            var problems = new List<string>();
            Try(() =>
            {
                var weapon = MakeNew(_newName, source, start, _newModel, _fitHands, problems);
                (_tab, _newModel) = (Tab.Basics, null);
                Select(weapon.Id);
            });
            if (problems.Count > 0)
            {
                EditorUtility.DisplayDialog(Title, "The weapon is there, but not everything worked:\n\n" + string.Join("\n", problems), "OK");
            }
        }

        /// <summary>The weapon, its model and its hands as one step of Undo.</summary>
        internal static WeaponDefinition MakeNew(string name, WeaponDefinition source, WeaponStart start, GameObject model, bool fitHands, List<string> problems)
        {
            var weapon = WeaponCreation.Create(name, source, start);
            Undo.IncrementCurrentGroup();
            var group = Undo.GetCurrentGroup();
            MadeWeapons.instance.Add(weapon.Id, weapon.DisplayName, source.Id, start?.Name);
            if (model != null)
            {
                WeaponModelSetup.Result result = null;
                Busy("The model and its picture are being made ready...", () => result = WeaponModelSetup.Choose(weapon, source, model));
                problems.AddRange(result?.Problems ?? new List<string>());
                if (fitHands && result != null && result.Done && WeaponModelSetup.TryFindOwn(weapon, out var entry))
                {
                    var why = HandFitter.FitAndStore(WeaponVisualsGenerator.Ensure(), weapon.ModelId, entry.PrefabName);
                    if (why != null)
                    {
                        problems.Add(why);
                    }
                }

                WeaponItemSync.Sync(weapon);
                AssetDatabase.SaveAssets();
            }

            Undo.SetCurrentGroupName("Make " + weapon.DisplayName);
            Undo.CollapseUndoOperations(group);
            Undo.IncrementCurrentGroup();
            return weapon;
        }

        // ------------------------------------------------------------------ changing

        /// <summary>Every change of the weapon goes through here: Undo, its item, and everything on the screen that shows it.</summary>
        internal void Change(string what, Action edit)
        {
            Undo.RecordObject(Weapon, what);
            edit();
            EditorUtility.SetDirty(Weapon);
            WeaponItemSync.Sync(Weapon);
            Refresh();
        }

        private void Rename(string name)
        {
            if (name.Trim().Length > 0)
            {
                Change("Rename Weapon", () => Weapon.DisplayName = name.Trim());
            }
            else
            {
                Refresh();
            }
        }

        /// <summary>Shows the values as they are now, without building anything new.</summary>
        internal void Refresh()
        {
            if (_body == null || Weapon == null)
            {
                return;
            }

            RefreshSave();
            _check.ExecuteLater(CheckDelayMs);
            if (_isNew || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return;
            }

            _icon.sprite = Icon(Weapon.IconId);
            _name.SetValueWithoutNotify(Weapon.DisplayName);
            _kind.text = WeaponWords.Type(Weapon.Class);
            _id.text = Weapon.Id;
            BuildSummary();
            _tabs[(int)_tab].Show();
        }

        private void Check()
        {
            if (Weapon == null)
            {
                return;
            }

            _problems = WeaponCreation.AllProblems();
            _steps = WeaponChecklist.Steps(WeaponChecklist.Look(Catalog, Weapon, _problems.Count(p => p.Weapon == Weapon)));
            BuildList();
            ShowProblems();
            ShowSteps();
            _otherProblems.Clear();
            var others = _problems.Where(p => p.Weapon == null).Select(p => p.Text).ToList();
            if (others.Count > 0)
            {
                var heading = new Label("Other things to repair");
                heading.style.marginTop = 10;
                heading.style.unityFontStyleAndWeight = FontStyle.Bold;
                var lines = new VisualElement();
                ToolUi.ShowProblems(lines, others, string.Empty);
                _otherProblems.Add(heading);
                _otherProblems.Add(lines);
            }
        }

        private void ShowProblems()
        {
            if (_problemHost != null)
            {
                ToolUi.ShowProblems(_problemHost, _problems.Where(p => p.Weapon == Weapon).Select(p => p.Text).ToList(), "This weapon works.");
            }
        }

        /// <summary>What the weapon still needs: one line on every page, the whole list on the first page.</summary>
        private void ShowSteps()
        {
            if (_stepHost == null)
            {
                return;
            }

            _stepHost.Clear();
            var missing = _steps.Where(s => s.State == WeaponChecklist.State.Missing).ToList();
            if (_steps.Count == 0 || WeaponVisualsGenerator.IsStarter(Weapon.Id) && missing.All(s => s.Page == null))
            {
                return; // the game's own weapons were finished long ago
            }

            if (_tab != Tab.Basics)
            {
                if (missing.Count > 0)
                {
                    var next = missing[0];
                    var line = ToolUi.Row(new Label($"Still missing: {string.Join(", ", missing.Select(s => s.Name.ToLowerInvariant()))}.  "), StepButton(next, "Next: " + next.Name.ToLowerInvariant()));
                    line.style.marginBottom = 6;
                    _stepHost.Add(line);
                }

                return;
            }

            var box = ToolUi.Section(missing.Count == 0 ? "Ready. Players get it with the next build." : "What is still missing");
            foreach (var step in _steps)
            {
                var mark = new Label(step.State switch
                {
                    WeaponChecklist.State.Done => "✓",
                    WeaponChecklist.State.Missing => "✗",
                    _ => "○",
                });
                mark.style.width = 18;
                mark.style.color = step.State switch
                {
                    WeaponChecklist.State.Done => ToolUi.Good,
                    WeaponChecklist.State.Missing => ToolUi.Bad,
                    _ => ToolUi.Muted,
                };
                var name = new Label(step.Name);
                name.style.width = 100;
                var text = ToolUi.Note(step.Text);
                text.style.flexGrow = 1;
                text.style.flexShrink = 1;
                text.style.marginBottom = 0;
                var row = ToolUi.Row(mark, name, text);
                if (step.State != WeaponChecklist.State.Done)
                {
                    row.Add(StepButton(step, step.Page == null ? "Try it" : "Go there"));
                }

                row.style.minHeight = 24;
                box.Add(row);
            }

            _stepHost.Add(box);
        }

        private Button StepButton(WeaponChecklist.Step step, string text) => ToolUi.Button(text, () =>
        {
            if (step.Page == null)
            {
                TryIt(false);
            }
            else
            {
                ShowTab(step.Page.Value);
            }
        });

        private void Save()
        {
            AssetDatabase.SaveAssets();
            RefreshSave();
        }

        private void RefreshSave()
        {
            if (Weapon == null)
            {
                _save.SetEnabled(false);
                return;
            }

            var (items, weapons) = ItemContentGenerator.LoadItems();
            var item = items != null ? WeaponItemSync.Find(items, Weapon.Id) : null;
            var kit = weapons != null ? weapons.StarterKit : null; // follows a change of ammo
            var parts = AttachmentCatalog.Load();
            var all = new UnityEngine.Object[] { Weapon, item, items, weapons, kit, WeaponVisualsGenerator.Ensure(), parts != null ? parts.Visuals : null };
            var unsaved = WeaponSounds.IsUnsaved || all.Any(o => o != null && EditorUtility.IsDirty(o));
            _save.text = unsaved ? "Save" : "Saved";
            _save.SetEnabled(unsaved);
        }

        // ------------------------------------------------------------------ the summary

        private void FindComparison()
        {
            var starter = Weapon.Class switch
            {
                WeaponClass.Pistol => "weapon.pistol_light",
                WeaponClass.Shotgun => "weapon.shotgun_pump",
                WeaponClass.AssaultRifle => "weapon.ar_carbine",
                WeaponClass.Sniper => "weapon.sniper_bolt",
                _ => "weapon.melee_fireaxe",
            };
            var id = _compareId.Length > 0 ? _compareId : starter;
            Comparison = Weapons.Find(w => w.Id == id && w != Weapon && w.IsMelee == Weapon.IsMelee);
            Second = Weapons.Find(w => w.Id == _secondId && w != Weapon && w != Comparison && w.IsMelee == Weapon.IsMelee);
        }

        internal void CompareWith(WeaponDefinition weapon)
        {
            _compareId = weapon == null ? NoComparison : weapon.Id;
            FindComparison();
            Refresh();
        }

        internal void CompareAlso(WeaponDefinition weapon)
        {
            _secondId = weapon == null ? string.Empty : weapon.Id;
            FindComparison();
            Refresh();
        }

        private void BuildSummary()
        {
            _summary.Clear();
            var mine = new WeaponNumbers(Catalog, Weapon);
            var other = Comparison != null ? new WeaponNumbers(Catalog, Comparison) : null;
            var distance = mine.TypicalDistanceCm;
            var where = WeaponWords.Metres(distance);
            var strip = ToolUi.Row();
            strip.style.alignItems = Align.FlexStart;
            Tile(Weapon.IsMelee ? "Swings to kill" : "Shots to kill", n => Count(n.ShotsToKill(distance)),
                $"Hits on the body of a healthy player without armor, at {where}.");
            Tile("Time to kill", n => Time(n.TimeToKillMs(distance)),
                $"From the first hit to the last one when every shot hits the body, at {where}. Without reloading.");
            Tile(Weapon.IsMelee ? "Swings per second" : "Shots per second", n => n.ShotsPerSecond.ToString("0.#"),
                "While the mouse button is held, or clicked as fast as it goes.");
            if (!Weapon.IsMelee)
            {
                Tile("Magazine", n => n.MagazineSize.ToString(), "Rounds in a full magazine.");
                Tile("Reload", n => Time(n.ReloadMs), "From an empty magazine to a full one.");
            }

            var options = new List<WeaponDefinition> { null };
            options.AddRange(Weapons.Where(w => w != Weapon && w.IsMelee == Weapon.IsMelee));
            var compare = WeaponTab.Dropdown(options, w => w == null ? "nothing" : WeaponWords.Name(w), CompareWith);
            compare.SetValueWithoutNotify(compare.choices[Mathf.Max(0, options.IndexOf(Comparison))]);
            compare.style.width = 150;
            var chooser = new VisualElement();
            chooser.Add(Small("Compare with"));
            chooser.Add(compare);
            strip.Add(chooser);

            var box = new VisualElement();
            box.style.backgroundColor = ToolUi.Panel;
            box.style.paddingLeft = box.style.paddingRight = 10;
            box.style.paddingTop = box.style.paddingBottom = 6;
            box.style.marginBottom = 8;
            ToolUi.Round(box, 4);
            box.Add(strip);
            _summary.Add(box);

            static string Count(int shots) => shots == WeaponNumbers.Never ? "never" : shots.ToString();

            static string Time(int ms) => ms == WeaponNumbers.Never ? "never" : WeaponWords.Seconds(ms);

            void Tile(string name, Func<WeaponNumbers, string> say, string tooltip)
            {
                var tile = new VisualElement { tooltip = tooltip };
                tile.style.flexGrow = 1;
                tile.style.flexBasis = 0;
                var value = new Label(say(mine));
                value.style.fontSize = 18;
                value.style.unityFontStyleAndWeight = FontStyle.Bold;
                tile.Add(Small(name));
                tile.Add(value);
                tile.Add(Small(other != null ? $"{WeaponWords.Name(Comparison)}: {say(other)}" : " "));
                strip.Add(tile);
            }
        }

        private static Label Small(string text)
        {
            var label = new Label(text);
            label.style.color = ToolUi.Muted;
            label.style.fontSize = 11;
            return label;
        }

        // ------------------------------------------------------------------ the buttons at the top

        private void TryIt(bool firingRange)
        {
            var why = TryWeapon.Start(Weapon, firingRange);
            if (why != null)
            {
                EditorUtility.DisplayDialog(Title, why, "OK");
            }
            else
            {
                ShowNotification(new GUIContent("The game is starting. This can take a minute."), 60);
            }
        }

        private void AskDelete()
        {
            var name = WeaponWords.Name(Weapon);
            var why = WeaponCreation.WhyNotDelete(Weapon);
            if (why == null)
            {
                var what = string.Join("\n", WeaponCreation.WhatGoes(Weapon).Select(p => "- " + p));
                if (EditorUtility.DisplayDialog($"Delete {name}?", $"This goes away:\n{what}\n\n" +
                        "Only delete it if it was never in a build that players used. You cannot undo this.", "Delete", "Cancel") &&
                    Try(() => WeaponCreation.Delete(Weapon)))
                {
                    Select(string.Empty);
                }

                return;
            }

            if (WeaponCreation.TablesWith(Weapon.Id).Count == 0)
            {
                EditorUtility.DisplayDialog($"{name} cannot be deleted", why + "\n\nIt is in no loot list, so nobody can find one.", "OK");
                return;
            }

            if (EditorUtility.DisplayDialog($"{name} cannot be deleted",
                    why + "\n\nYou can take it out of all loot instead: then nobody finds a new one. Players who have one keep it.",
                    "Take it out of all loot", "Cancel"))
            {
                Try(() => WeaponCreation.TakeOutOfLoot(Weapon.Id));
                Reload();
            }
        }

        // ------------------------------------------------------------------ for the pages

        /// <summary>Does something that can fail and tells the owner when it does.</summary>
        internal static bool Try(Action task)
        {
            try
            {
                task();
                return true;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                EditorUtility.DisplayDialog(Title, e.Message, "OK");
                return false;
            }
        }

        /// <summary>The same for something slow, with a line that says what Unity is doing.</summary>
        internal static bool Busy(string what, Action task)
        {
            EditorUtility.DisplayProgressBar(Title, what, 0.5f);
            try
            {
                return Try(task);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        /// <summary>The icon on this PC, null without the local art.</summary>
        internal static Sprite Icon(string iconId)
        {
            var entry = AssetRegistry.Resolve(iconId, null);
            return entry != null && entry.Prefab != null && entry.Prefab.TryGetComponent<UnityEngine.UI.Image>(out var image) ? image.sprite : null;
        }
    }
}
