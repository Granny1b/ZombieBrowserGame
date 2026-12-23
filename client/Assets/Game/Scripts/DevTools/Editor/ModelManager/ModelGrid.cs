using System;
using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Game.DevTools.ModelManager
{
    /// <summary>
    /// The models of the packs as pictures, with search: in the Model Manager and wherever else a model is chosen. One that does
    /// not fit is grey and says why.
    /// </summary>
    public sealed class ModelGrid : VisualElement
    {
        private const int PageSize = 48;
        private const string AllPacks = "All packs", AllCategories = "Everything";

        private readonly Queue<(ModelCandidate Candidate, VisualElement Tile, Image Picture)> _waiting =
            new Queue<(ModelCandidate, VisualElement, Image)>();

        private readonly Dictionary<string, VisualElement> _tiles = new Dictionary<string, VisualElement>();
        private readonly ModelPictures _pictures;
        private readonly Action<ModelCandidate, Object> _picked;
        private readonly VisualElement _filters = ToolUi.Row(), _grid = new VisualElement();
        private readonly Label _count = new Label();

        private List<ModelCandidate> _all = new List<ModelCandidate>();
        private ModelNeed _need;
        private string _pack = AllPacks, _category = AllCategories, _search = string.Empty, _marked;
        private int _shown = PageSize;

        /// <param name="picked">Gets a model that fits, loaded.</param>
        public ModelGrid(ModelPictures pictures, Action<ModelCandidate, Object> picked)
        {
            (_pictures, _picked) = (pictures, picked);
            style.flexGrow = 1;
            style.flexShrink = 1;
            style.minHeight = 0;
            _filters.style.flexShrink = 0;
            _filters.style.marginBottom = 6;
            Add(_filters);
            _grid.style.flexDirection = FlexDirection.Row;
            _grid.style.flexWrap = Wrap.Wrap;
            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.style.flexGrow = 1;
            scroll.Add(_grid);
            Add(scroll);
            schedule.Execute(Next).Every(10);
        }

        /// <summary>True while tiles still wait for their picture.</summary>
        public bool IsBusy => _waiting.Count > 0;

        public int Count { get; private set; }

        /// <summary>Shows what the packs have for a place. The filters start anew.</summary>
        public void Fill(ModelNeed need, string category = null)
        {
            _need = need;
            _all = ModelSearch.For(need);
            _pack = AllPacks;
            _category = category != null && _all.Any(c => c.Category == category) ? category : AllCategories;
            _search = string.Empty;
            _marked = null;
            BuildFilters();
            Filter(null);
        }

        public void Search(string text) => Filter(() => _search = text);

        /// <summary>Puts a frame around one model.</summary>
        public void Mark(string path)
        {
            if (_marked != null && _tiles.TryGetValue(_marked, out var old))
            {
                ToolUi.Border(old, Color.clear, 2);
            }

            _marked = path;
            if (path != null && _tiles.TryGetValue(path, out var tile))
            {
                ToolUi.Border(tile, ToolUi.Accent, 2);
            }
        }

        private void BuildFilters()
        {
            _filters.Clear();
            if (_all.Count == 0)
            {
                return;
            }

            var search = new TextField { value = _search, tooltip = "Parts of the name, for example: rifle 02" };
            search.style.width = 170;
            search.RegisterValueChangedCallback(e => Filter(() => _search = e.newValue));
            _filters.Add(new Label("Search "));
            _filters.Add(search);
            Choice(AllCategories, _all.Select(c => c.Category), _category, v => _category = v, v => v);
            Choice(AllPacks, _all.Select(c => c.Pack), _pack, v => _pack = v, ModelSearch.NicePack);
            _count.style.color = ToolUi.Muted;
            _count.style.marginLeft = 8;
            _filters.Add(_count);
        }

        private void Choice(string all, IEnumerable<string> values, string now, Action<string> set, Func<string, string> say)
        {
            var options = values.Distinct().OrderBy(v => v, StringComparer.OrdinalIgnoreCase).ToList();
            if (options.Count < 2)
            {
                return;
            }

            options.Insert(0, all);
            var names = options.Select(o => o == all ? all : say(o)).ToList();
            var field = new DropdownField { choices = names };
            field.SetValueWithoutNotify(names[Mathf.Max(0, options.IndexOf(now))]);
            field.style.minWidth = 130;
            field.RegisterValueChangedCallback(e => Filter(() => set(options[Mathf.Max(0, names.IndexOf(e.newValue))])));
            _filters.Add(field);
        }

        private void Filter(Action change)
        {
            change?.Invoke();
            _shown = PageSize;
            Build();
        }

        private void Build()
        {
            _grid.Clear();
            _waiting.Clear();
            _tiles.Clear();
            var found = _all.Where(c => (_category == AllCategories || c.Category == _category) && (_pack == AllPacks || c.Pack == _pack) &&
                                        ModelSearch.Matches(c.Name, _search)).ToList();
            Count = found.Count;
            _count.text = found.Count == 1 ? "1 found" : $"{found.Count} found";
            if (found.Count == 0)
            {
                _grid.Add(ToolUi.Note(_all.Count == 0
                    ? "Your packs on this computer have nothing for this place."
                    : "Nothing has this name. Try fewer letters, or choose \"All packs\" and \"Everything\"."));
            }

            foreach (var candidate in found.Take(_shown))
            {
                _grid.Add(Tile(candidate));
            }

            if (found.Count > _shown)
            {
                _grid.Add(ToolUi.Button($"Show more ({found.Count - _shown} left)", () =>
                {
                    _shown += PageSize;
                    Build();
                }));
            }

            Mark(_marked);
        }

        private VisualElement Tile(ModelCandidate candidate)
        {
            var picture = new Image { scaleMode = ScaleMode.ScaleToFit };
            picture.style.width = 112;
            picture.style.height = 84;
            var name = new Label(ModelSearch.Nice(candidate.Name));
            name.style.whiteSpace = WhiteSpace.Normal;
            name.style.unityTextAlign = TextAnchor.MiddleCenter;
            name.style.fontSize = 11;
            var tile = new VisualElement { tooltip = $"{candidate.Name}\n{ModelSearch.NicePack(candidate.Pack)}" };
            tile.style.width = 124;
            tile.style.marginRight = tile.style.marginBottom = 5;
            tile.style.paddingTop = tile.style.paddingBottom = 4;
            tile.style.alignItems = Align.Center;
            tile.style.backgroundColor = ToolUi.Panel;
            ToolUi.Round(tile, 4);
            ToolUi.Border(tile, Color.clear, 2);
            tile.RegisterCallback<ClickEvent>(_ => Pick(candidate, tile));
            tile.Add(picture);
            tile.Add(name);
            _tiles[candidate.Path] = tile;
            _waiting.Enqueue((candidate, tile, picture));
            return tile;
        }

        private void Pick(ModelCandidate candidate, VisualElement tile)
        {
            var model = candidate.Load();
            var why = WhyNot(model);
            if (why != null)
            {
                Refuse(tile, why);
                EditorUtility.DisplayDialog("This one does not fit", why, "OK");
                return;
            }

            _picked(candidate, model);
        }

        private string WhyNot(Object model) => _need == ModelNeed.Icon
            ? model is Sprite ? null : "Unity does not use this file as a picture for the screen."
            : ModelRules.WhyNot(_need, model as GameObject);

        private static void Refuse(VisualElement tile, string why)
        {
            if (tile.userData != null)
            {
                return;
            }

            tile.userData = why;
            tile.style.opacity = 0.4f;
            tile.tooltip += "\nDoes not fit: " + why;
        }

        /// <summary>A few tiles at a time, at most one new picture, so the window stays usable.</summary>
        private void Next()
        {
            var end = EditorApplication.timeSinceStartup + 0.02;
            while (_waiting.Count > 0 && EditorApplication.timeSinceStartup < end)
            {
                var (candidate, tile, image) = _waiting.Dequeue();
                var model = candidate.Load();
                if (model == null)
                {
                    Refuse(tile, "It cannot be opened.");
                    continue;
                }

                var why = WhyNot(model);
                if (why != null)
                {
                    Refuse(tile, why);
                }

                var picture = _pictures.TryGet(model, _need);
                var isNew = picture == null && model is GameObject;
                image.image = isNew ? _pictures.Take((GameObject)model, _need) : picture;
                if (isNew)
                {
                    return;
                }
            }
        }
    }

    /// <summary>The grid in a window of its own, for a tool that only needs a model chosen.</summary>
    public sealed class ModelPickerWindow : EditorWindow
    {
        private ModelNeed _need;
        private string _category;
        private Action<Object> _chosen;
        private ModelPictures _pictures;

        /// <param name="category">What the list is narrowed to at first (<see cref="ModelSearch.CategoryOf"/>), null = everything.</param>
        public static ModelPickerWindow Open(string title, ModelNeed need, string category, Action<GameObject> chosen) =>
            OpenAny(title, need, category, model => chosen((GameObject)model));

        /// <summary>The same for the pictures of the packs.</summary>
        public static ModelPickerWindow OpenPictures(string title, Action<Sprite> chosen) => OpenAny(title, ModelNeed.Icon, null, picture => chosen((Sprite)picture));

        private static ModelPickerWindow OpenAny(string title, ModelNeed need, string category, Action<Object> chosen)
        {
            var window = CreateInstance<ModelPickerWindow>();
            window.titleContent = new GUIContent(title);
            window.minSize = new Vector2(720f, 520f);
            (window._need, window._category, window._chosen) = (need, category, chosen);
            window.ShowUtility();
            return window;
        }

        private void OnDisable() => _pictures?.Dispose();

        private void CreateGUI()
        {
            var root = rootVisualElement;
            root.style.paddingLeft = root.style.paddingRight = root.style.paddingTop = 8;
            if (_chosen == null)
            {
                root.schedule.Execute(Close); // after scripts were compiled nobody waits for the answer any more
                return;
            }

            _pictures = new ModelPictures();
            var grid = new ModelGrid(_pictures, (_, model) =>
            {
                var chosen = _chosen;
                Close();
                chosen(model);
            });
            root.Add(grid);
            grid.Fill(_need, _category);
        }
    }
}
