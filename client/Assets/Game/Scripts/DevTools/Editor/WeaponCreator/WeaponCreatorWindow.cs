using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.DevTools.Editor;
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
            Sounds,
            WhereToFindIt,
            AllValues,
        }

        private const string Title = "Weapon Creator";
        private const string NoComparison = "-";

        /// <summary>Checking everything takes a moment, so it waits until a slider stands still.</summary>
        private const long CheckDelayMs = 250;

        private static readonly string[] TabNames =
        {
            "Basics", "Damage and fire", "Handling", "Model", "Sounds", "Where to find it", "All values",
        };

        [SerializeField] private string _weaponId = string.Empty;
        [SerializeField] private string _compareId = string.Empty;
        [SerializeField] private Tab _tab;
        [SerializeField] private bool _isNew;
        [SerializeField] private string _newName = string.Empty;
        [SerializeField] private string _sourceId = string.Empty;

        private WeaponTab[] _tabs = Array.Empty<WeaponTab>();
        private List<WeaponCreation.Problem> _problems = new List<WeaponCreation.Problem>();
        private IVisualElementScheduledItem _check;

        private VisualElement _body, _list, _otherProblems, _right, _summary, _problemHost;
        private Label _playing, _kind, _id;
        private TextField _name;
        private Image _icon;
        private Button _save;

        /// <summary>The weapon that is open, null when there is none.</summary>
        public WeaponDefinition Weapon { get; private set; }

        internal WeaponCatalog Catalog { get; private set; }

        /// <summary>What the summary and the charts compare with, or null.</summary>
        internal WeaponDefinition Comparison { get; private set; }

        /// <summary>Every weapon, sorted by type and then as in the catalog.</summary>
        internal List<WeaponDefinition> Weapons { get; private set; } = new List<WeaponDefinition>();

        [MenuItem("Tools/Weapon Creator", priority = 1)]
        private static void OpenFromMenu() => Open();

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
            _newName = string.Empty;
            _sourceId = _weaponId;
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

            _playing = new Label("The game is running. Stop it to change weapons.");
            _playing.style.color = ToolUi.Bad;
            _playing.style.marginBottom = 8;
            root.Add(_playing);

            _list = new VisualElement();
            _otherProblems = new VisualElement();
            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.style.flexGrow = 1;
            scroll.Add(_list);
            scroll.Add(_otherProblems);
            var left = new VisualElement();
            left.style.width = 230;
            left.style.flexShrink = 0;
            left.style.marginRight = 8;
            var add = ToolUi.Button("New weapon...", OpenNewForm, "Makes a weapon from a copy of another one.", primary: true);
            add.style.marginBottom = 8;
            left.Add(add);
            left.Add(scroll);

            _right = Filling();
            _body = Filling();
            _body.style.flexDirection = FlexDirection.Row;
            _body.Add(left);
            _body.Add(_right);
            root.Add(_body);

            var note = ToolUi.Note("Players get changes after a new build of the server and the game.");
            note.style.flexGrow = 1;
            note.style.marginBottom = 0;
            _save = ToolUi.Button("Save", Save);
            var footer = ToolUi.Row(note, _save);
            footer.style.flexShrink = 0;
            footer.style.marginTop = footer.style.marginBottom = 6;
            root.Add(footer);

            _tabs = new WeaponTab[]
            {
                new BasicsTab(this), new DamageTab(this), new HandlingTab(this), new ModelTab(this), new SoundsTab(this), new LootTab(this),
                new AllValuesTab(this),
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
            _problemHost = null;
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
                ToolUi.Button("Try it", TryIt, "Starts the game on the test map with this weapon in your hands.", primary: true),
                ToolUi.Button("Delete...", AskDelete));
            header.style.flexShrink = 0;
            header.style.marginBottom = 4;
            _right.Add(header);

            _problemHost = new VisualElement();
            _problemHost.style.flexShrink = 0;
            _problemHost.style.marginBottom = 6;
            _right.Add(_problemHost);
            ShowProblems();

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
            foreach (var weapon in Weapons)
            {
                var icon = new Image { sprite = Icon(weapon.IconId), scaleMode = ScaleMode.ScaleToFit };
                icon.style.width = 48;
                icon.style.height = 26;
                icon.style.marginRight = 6;
                var name = new Label(WeaponWords.Name(weapon));
                var type = new Label(WeaponWords.Type(weapon.Class));
                type.style.color = ToolUi.Muted;
                type.style.fontSize = 10;
                var names = new VisualElement();
                names.style.flexGrow = 1;
                names.style.flexShrink = 1;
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
                row.style.height = 36;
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
            var source = Weapons.Find(w => w.Id == _sourceId) ?? Weapon;
            _sourceId = source.Id;
            var box = ToolUi.Section("New weapon", "A new weapon starts as a copy of one that works. Then change what you like.");
            var copied = ToolUi.Note(string.Empty);
            var problem = new Label();
            problem.style.color = ToolUi.Bad;
            problem.style.whiteSpace = WhiteSpace.Normal;
            var create = ToolUi.Button("Create", Create, primary: true);
            var items = ItemContentGenerator.LoadItems().Items;
            var taken = items != null ? WeaponCreation.TakenIds(Catalog, items) : new HashSet<string>();
            var name = new TextField { value = _newName };
            name.RegisterValueChangedCallback(e =>
            {
                _newName = e.newValue;
                UpdateForm();
            });
            var from = WeaponTab.Dropdown(Weapons, w => $"{WeaponWords.Type(w.Class)}: {WeaponWords.Name(w)}", w =>
            {
                _sourceId = w.Id;
                UpdateForm();
            });
            from.SetValueWithoutNotify(from.choices[Weapons.IndexOf(source)]);

            box.Add(ToolUi.Field("Name", name, "You can change the name later."));
            box.Add(ToolUi.Field("Start from", from));
            box.Add(copied);
            box.Add(problem);
            var buttons = ToolUi.Row(create, ToolUi.Button("Cancel", () => Select(_weaponId)));
            buttons.style.marginTop = 6;
            box.Add(buttons);
            _right.Add(box);
            UpdateForm();
            name.schedule.Execute(() => name.Focus());

            void UpdateForm()
            {
                var chosen = Weapons.Find(w => w.Id == _sourceId);
                copied.text = $"Copies from {WeaponWords.Name(chosen)}: damage, speed, {(chosen.IsMelee ? "reach" : "magazine, recoil, ammo")}, " +
                              "the look and the sounds. It is in no loot list yet. " +
                              (chosen.IsMelee ? "A melee weapon cannot become a gun later." : "A gun cannot become a melee weapon later.");
                var why = WeaponCreation.NameProblem(_newName, taken);
                problem.text = _newName.Trim().Length == 0 ? string.Empty : why;
                create.SetEnabled(why == null);
            }
        }

        private void Create()
        {
            var source = Weapons.Find(w => w.Id == _sourceId);
            Try(() =>
            {
                var weapon = WeaponCreation.Create(_newName, source);
                _tab = Tab.Basics;
                Select(weapon.Id);
            });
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
            BuildList();
            ShowProblems();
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
            var all = new UnityEngine.Object[] { Weapon, item, items, weapons, kit, WeaponVisualsGenerator.Ensure() };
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
            var compare = WeaponTab.Dropdown(options, w => w == null ? "nothing" : WeaponWords.Name(w), w =>
            {
                _compareId = w == null ? NoComparison : w.Id;
                FindComparison();
                Refresh();
            });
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

        private void TryIt()
        {
            var why = TryWeapon.Start(Weapon);
            if (why != null)
            {
                EditorUtility.DisplayDialog(Title, why, "OK");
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

        /// <summary>The icon on this PC, null without the local art.</summary>
        internal static Sprite Icon(string iconId)
        {
            var entry = AssetRegistry.Resolve(iconId, null);
            return entry != null && entry.Prefab != null && entry.Prefab.TryGetComponent<UnityEngine.UI.Image>(out var image) ? image.sprite : null;
        }
    }
}
