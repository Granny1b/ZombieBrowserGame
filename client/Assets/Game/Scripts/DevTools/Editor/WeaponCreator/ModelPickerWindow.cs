using System;
using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>The weapons of the owner's packs as pictures to choose from.</summary>
    internal sealed class ModelPickerWindow : EditorWindow
    {
        /// <summary>A picture needs its model loaded, so only so many are shown until the owner asks for more.</summary>
        private const int PageSize = 60;

        private const string AllPacks = "All packs";

        private static readonly (string Name, WeaponModelSetup.Kind? Kind)[] Kinds =
        {
            ("All types", null), ("Pistols", WeaponModelSetup.Kind.Pistol), ("Submachine guns", WeaponModelSetup.Kind.Smg),
            ("Rifles", WeaponModelSetup.Kind.Rifle), ("Shotguns", WeaponModelSetup.Kind.Shotgun), ("Sniper rifles", WeaponModelSetup.Kind.Sniper),
            ("Melee weapons", WeaponModelSetup.Kind.Melee), ("Other", WeaponModelSetup.Kind.Other),
        };

        private const int PicturePixels = 240;

        /// <summary>The pictures made so far, by model; null where none could be made.</summary>
        private readonly Dictionary<GameObject, Texture2D> _pictures = new Dictionary<GameObject, Texture2D>();

        /// <summary>The tiles that have no picture yet.</summary>
        private readonly Queue<(Image Image, GameObject Model)> _waiting = new Queue<(Image Image, GameObject Model)>();

        private List<WeaponModelSetup.Candidate> _all = new List<WeaponModelSetup.Candidate>();
        private Action<GameObject> _chosen;
        private WeaponModelSetup.Kind? _kind;
        private string _pack = AllPacks;
        private string _text = string.Empty;
        private int _shown = PageSize;
        private VisualElement _grid;
        private Label _count;

        /// <param name="kind">The type to show first, null = all.</param>
        public static void Open(string weaponName, WeaponModelSetup.Kind? kind, Action<GameObject> chosen)
        {
            var window = CreateInstance<ModelPickerWindow>();
            window.titleContent = new GUIContent("Choose a model for " + weaponName);
            window.minSize = new Vector2(720f, 520f);
            window._kind = kind;
            window._chosen = chosen;
            window._all = WeaponModelSetup.Candidates();
            window.ShowUtility();
        }

        private void OnDisable()
        {
            foreach (var picture in _pictures.Values.Where(p => p != null))
            {
                DestroyImmediate(picture);
            }

            _pictures.Clear();
        }

        private void CreateGUI()
        {
            var root = rootVisualElement;
            root.style.paddingLeft = root.style.paddingRight = root.style.paddingTop = 8;
            if (_chosen == null)
            {
                root.schedule.Execute(Close); // after scripts were compiled nobody waits for the answer any more
                return;
            }

            if (_all.Count == 0)
            {
                root.Add(ToolUi.Note("There are no weapon packs on this computer (Assets/Synty)."));
                return;
            }

            var kinds = WeaponTab.Dropdown(Kinds, k => k.Name, k => Filter(() => _kind = k.Kind));
            kinds.SetValueWithoutNotify(Kinds.First(k => k.Kind == _kind).Name);
            var packs = new List<string> { AllPacks };
            packs.AddRange(_all.Select(c => c.Pack).Distinct().OrderBy(p => p, StringComparer.Ordinal));
            var pack = WeaponTab.Dropdown(packs, p => p, p => Filter(() => _pack = p));
            pack.SetValueWithoutNotify(_pack);
            var search = new TextField { tooltip = "A part of the name" };
            search.style.width = 160;
            search.RegisterValueChangedCallback(e => Filter(() => _text = e.newValue.Trim()));
            _count = new Label();
            _count.style.color = ToolUi.Muted;
            _count.style.marginLeft = 10;
            var filters = ToolUi.Row(kinds, pack, new Label("  Name:"), search, _count);
            filters.style.flexShrink = 0;
            filters.style.marginBottom = 8;
            root.Add(filters);

            _grid = new VisualElement();
            _grid.style.flexDirection = FlexDirection.Row;
            _grid.style.flexWrap = Wrap.Wrap;
            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.style.flexGrow = 1;
            scroll.Add(_grid);
            root.Add(scroll);
            root.schedule.Execute(LoadPictures).Every(10);
            BuildGrid();
        }

        private void Filter(Action change)
        {
            change();
            _shown = PageSize;
            BuildGrid();
        }

        private void BuildGrid()
        {
            _grid.Clear();
            _waiting.Clear();
            var found = _all.Where(c => (_kind == null || c.Kind == _kind) && (_pack == AllPacks || c.Pack == _pack) &&
                                        Nice(c.Name).IndexOf(_text, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            _count.text = found.Count == 1 ? "1 model" : $"{found.Count} models";
            foreach (var candidate in found.Take(_shown))
            {
                _grid.Add(Tile(candidate));
            }

            if (found.Count > _shown)
            {
                _grid.Add(ToolUi.Button("Show more", () =>
                {
                    _shown += PageSize;
                    BuildGrid();
                }));
            }
        }

        private VisualElement Tile(WeaponModelSetup.Candidate candidate)
        {
            var model = candidate.Load();
            var picture = new Image { scaleMode = ScaleMode.ScaleToFit, image = AssetPreview.GetMiniThumbnail(model) };
            _waiting.Enqueue((picture, model));
            picture.style.width = 120;
            picture.style.height = 90;
            var name = new Label(Nice(candidate.Name));
            name.style.whiteSpace = WhiteSpace.Normal;
            name.style.unityTextAlign = TextAnchor.MiddleCenter;
            name.style.fontSize = 11;
            var tile = new VisualElement { tooltip = $"{candidate.Name}\n{candidate.Pack}" };
            tile.style.width = 130;
            tile.style.marginRight = tile.style.marginBottom = 6;
            tile.style.paddingTop = tile.style.paddingBottom = 5;
            tile.style.alignItems = Align.Center;
            tile.style.backgroundColor = ToolUi.Panel;
            ToolUi.Round(tile, 4);
            ToolUi.Border(tile, Color.clear);
            tile.RegisterCallback<PointerEnterEvent>(_ => ToolUi.Border(tile, ToolUi.Accent));
            tile.RegisterCallback<PointerLeaveEvent>(_ => ToolUi.Border(tile, Color.clear));
            tile.RegisterCallback<ClickEvent>(_ =>
            {
                var chosen = _chosen;
                Close();
                chosen(model);
            });
            tile.Add(picture);
            tile.Add(name);
            return tile;
        }

        /// <summary>One new picture at a time, so the window stays usable.</summary>
        private void LoadPictures()
        {
            var isMade = false;
            while (_waiting.Count > 0 && !isMade)
            {
                var (image, model) = _waiting.Dequeue();
                if (!_pictures.TryGetValue(model, out var picture))
                {
                    isMade = true;
                    try
                    {
                        picture = LocalHudSetup.Photograph(model, PicturePixels);
                    }
                    catch (InvalidOperationException)
                    {
                        // Nothing to see on it: the tile keeps Unity's sign for a model.
                    }

                    _pictures[model] = picture;
                }

                if (picture != null)
                {
                    image.image = picture;
                }
            }
        }

        /// <summary>"SM_Wep_Rifle_01" is "Rifle 01" for the owner.</summary>
        private static string Nice(string name)
        {
            foreach (var start in new[] { "SM_Wep_", "SM_" })
            {
                if (name.StartsWith(start, StringComparison.Ordinal))
                {
                    name = name.Substring(start.Length);
                }
            }

            return name.Replace('_', ' ');
        }
    }
}
