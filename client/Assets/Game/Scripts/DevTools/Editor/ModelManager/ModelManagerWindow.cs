using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.DevTools.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Game.DevTools.ModelManager
{
    /// <summary>
    /// Tools > Model Manager (ADR 030): every model the game shows, and another one for it from the packs with one click. The
    /// window only shows; the rules are in <see cref="ModelSlots"/>, <see cref="ModelRules"/> and <see cref="ModelSwitch"/>.
    /// </summary>
    public sealed class ModelManagerWindow : EditorWindow
    {
        private const string Title = "Model Manager";
        private const float CardWidth = 300f, CardHeight = 200f;

        /// <summary>The Weapon Creator puts itself here: this assembly lies below it.</summary>
        public static Action<string> OpenWeapon;

        [SerializeField] private string _slotId = string.Empty;
        [SerializeField] private string _filter = string.Empty;
        [SerializeField] private float _yaw = -1f, _pitch, _zoom = 1f;

        private List<ModelSlot> _slots = new List<ModelSlot>();
        private List<ModelChoices.Choice> _before = new List<ModelChoices.Choice>();
        private readonly List<string> _notes = new List<string>();
        private Dictionary<string, HashSet<Texture>> _picturesOf;
        private readonly Dictionary<string, (string Key, List<string> Warnings)> _warnings = new Dictionary<string, (string, List<string>)>();
        private readonly Queue<(ModelSlot Slot, Image Picture, Label Mark)> _waiting = new Queue<(ModelSlot, Image, Label)>();

        private ModelPictures _pictures;
        private ModelStage _nowStage, _newStage;
        private VisualElement _body, _list, _top;
        private ModelGrid _grid;
        private Image _nowPicture, _newPicture;
        private Label _playing;
        private Object _new;
        private string _gridSlot;
        private ModelSwitch.Current _now;

        private ModelSlot Slot => _slots.Find(s => s.Id == _slotId);

        internal bool IsBusy => _waiting.Count > 0 || _grid != null && _grid.IsBusy;

        [MenuItem("Tools/Model Manager", priority = 1)]
        private static void OpenFromMenu() => Open();

        /// <summary>Opens the window, on one thing when an id is named.</summary>
        public static ModelManagerWindow Open(string slotId = null)
        {
            var window = GetWindow<ModelManagerWindow>(Title);
            if (slotId != null)
            {
                window.Select(slotId);
            }

            return window;
        }

        private void OnEnable()
        {
            minSize = new Vector2(1000f, 680f);
            Undo.undoRedoPerformed += OnUndo;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            AssemblyReloadEvents.beforeAssemblyReload += Release;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndo;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            AssemblyReloadEvents.beforeAssemblyReload -= Release;
            Release();
        }

        private void Release()
        {
            _pictures?.Dispose();
            _nowStage?.Dispose();
            _newStage?.Dispose();
            (_pictures, _nowStage, _newStage) = (null, null, null);
        }

        private void OnUndo()
        {
            if (_body == null || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return;
            }

            ModelSwitch.AfterUndo(_before);
            Reload();
        }

        private void OnPlayModeChanged(PlayModeStateChange change) => Reload();

        // ------------------------------------------------------------------ building

        private void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingLeft = root.style.paddingRight = root.style.paddingTop = 8;
            _pictures = new ModelPictures();
            _nowStage = new ModelStage();
            _newStage = new ModelStage();
            _playing = new Label("The game is running. Stop it to change models.");
            _playing.style.color = ToolUi.Bad;
            root.Add(_playing);

            var search = new TextField { value = _filter, tooltip = "Search in this list" };
            search.RegisterValueChangedCallback(e =>
            {
                _filter = e.newValue;
                BuildList();
            });
            _list = new VisualElement();
            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.style.flexGrow = 1;
            scroll.Add(_list);
            var left = new VisualElement();
            left.style.width = 270;
            left.style.flexShrink = 0;
            left.style.marginRight = 8;
            left.Add(search);
            left.Add(scroll);

            _top = new VisualElement();
            _top.style.flexShrink = 0;
            _grid = new ModelGrid(_pictures, (candidate, model) => ShowNew(model));
            var right = new VisualElement();
            right.style.flexGrow = 1;
            right.style.flexShrink = 1;
            right.style.minWidth = right.style.minHeight = 0;
            right.Add(_top);
            right.Add(_grid);

            _body = new VisualElement();
            _body.style.flexDirection = FlexDirection.Row;
            _body.style.flexGrow = 1;
            _body.style.minHeight = 0;
            _body.Add(left);
            _body.Add(right);
            root.Add(_body);
            var note = ToolUi.Note("You see another model in the game on this computer at once. Players get it only with a new web build.");
            note.style.marginTop = 4;
            note.style.flexShrink = 0;
            root.Add(note);
            root.schedule.Execute(NextPicture).Every(10);
            Reload();
        }

        internal void Reload()
        {
            if (_body == null)
            {
                return;
            }

            _nowStage?.Show(null); // the same model can have been made again
            _newStage?.Show(null);
            var playing = EditorApplication.isPlayingOrWillChangePlaymode;
            _playing.style.display = playing ? DisplayStyle.Flex : DisplayStyle.None;
            _body.SetEnabled(!playing);
            _slots = ModelSlots.All();
            _picturesOf = null;
            _warnings.Clear();
            _before = ModelChoices.Shared.Choices.Select(c => JsonUtility.FromJson<ModelChoices.Choice>(JsonUtility.ToJson(c))).ToList();
            if (Slot == null)
            {
                _slotId = _slots.Count > 0 ? _slots[0].Id : string.Empty;
            }

            BuildList();
            BuildTop();
        }

        public void Select(string slotId)
        {
            _slotId = slotId;
            _notes.Clear();
            _new = null;
            (_yaw, _zoom) = (-1f, 1f);
            Reload();
        }

        private void BuildList()
        {
            _list.Clear();
            _waiting.Clear();
            if (ModelSlots.Local == null)
            {
                _list.Add(ToolUi.Note("The local models are not set up on this computer. Use the menu Tools > Setup > Create Local Asset Registry first."));
            }

            foreach (var group in ModelSlots.Groups)
            {
                var members = _slots.Where(s => s.Group == group && s.Name.IndexOf(_filter.Trim(), StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                if (members.Count == 0)
                {
                    continue;
                }

                var fold = new Foldout { text = $"{group} ({members.Count})", value = SessionState.GetBool(FoldKey(group), group != ModelSlots.Icons && group != ModelSlots.Effects) || _filter.Trim().Length > 0 || members.Any(m => m.Id == _slotId) };
                fold.RegisterValueChangedCallback(e =>
                {
                    if (e.target == fold)
                    {
                        SessionState.SetBool(FoldKey(group), e.newValue);
                    }
                });
                fold.contentContainer.style.marginLeft = 2;
                foreach (var slot in members)
                {
                    fold.Add(Row(slot));
                }

                _list.Add(fold);
            }
        }

        private static string FoldKey(string group) => "ModelManager." + group;

        private VisualElement Row(ModelSlot slot)
        {
            var current = ModelSwitch.InUse(slot);
            var picture = new Image { scaleMode = ScaleMode.ScaleToFit };
            picture.style.width = 52;
            picture.style.height = 38;
            picture.style.marginRight = 6;
            var name = new Label(slot.Name);
            name.style.unityFontStyleAndWeight = slot.Id == _slotId ? FontStyle.Bold : FontStyle.Normal;
            name.style.whiteSpace = WhiteSpace.Normal;
            var from = new Label(Say(current));
            from.style.fontSize = 10;
            from.style.color = current.IsChosen ? ToolUi.Accent : ToolUi.Muted;
            from.style.whiteSpace = WhiteSpace.Normal;
            var names = new VisualElement();
            names.style.flexGrow = names.style.flexShrink = 1;
            names.Add(name);
            names.Add(from);
            var mark = new Label();
            mark.style.color = ToolUi.Bad;
            mark.style.unityFontStyleAndWeight = FontStyle.Bold;
            mark.style.marginLeft = 4;
            var row = ToolUi.Row(picture, names, mark);
            row.style.minHeight = 42;
            row.style.paddingLeft = row.style.paddingRight = 4;
            ToolUi.Round(row, 3);
            ToolUi.Border(row, slot.Id == _slotId ? ToolUi.Accent : Color.clear);
            row.RegisterCallback<ClickEvent>(_ => Select(slot.Id));
            _waiting.Enqueue((slot, picture, mark));
            return row;
        }

        private static string Say(ModelSwitch.Current current) =>
            current.Missing != null ? $"missing: {ModelSearch.Nice(current.Missing)}"
            : current.Prefab == null ? "simple shape, no model"
            : current.LooksLike != null ? "looks like " + current.LooksLike
            : string.IsNullOrEmpty(current.Source.Pack) ? "made for this game"
            : (current.IsChosen ? "your choice: " : string.Empty) + ModelSearch.Nice(current.Source.Name);

        /// <summary>The pictures of the list come one after the other, with the check of each model.</summary>
        private void NextPicture()
        {
            var end = EditorApplication.timeSinceStartup + 0.02;
            while (_waiting.Count > 0 && EditorApplication.timeSinceStartup < end && _pictures != null)
            {
                var (slot, image, mark) = _waiting.Dequeue();
                var current = ModelSwitch.InUse(slot);
                var problems = Warnings(slot, current);
                mark.text = problems.Count > 0 ? "!" : string.Empty;
                mark.tooltip = string.Join("\n", problems);
                if (current.Prefab == null)
                {
                    continue;
                }

                var sprite = SpriteOf(current.Prefab);
                if (sprite != null)
                {
                    image.image = sprite.texture;
                    continue;
                }

                if (current.Prefab.GetComponentInChildren<CanvasRenderer>(true) != null)
                {
                    image.image = AssetPreview.GetMiniThumbnail(current.Prefab); // a piece of the screen, not a model
                    continue;
                }

                var ready = _pictures.TryGet(current.Prefab, slot.Need);
                image.image = ready != null ? ready : _pictures.Take(current.Prefab, slot.Need);
            }
        }

        private static Sprite SpriteOf(GameObject prefab) =>
            prefab != null && prefab.TryGetComponent<UnityEngine.UI.Image>(out var image) ? image.sprite : null;

        private List<string> Warnings(ModelSlot slot, ModelSwitch.Current current)
        {
            var problems = new List<string>();
            if (current.Missing != null)
            {
                problems.Add($"{ModelSearch.Nice(current.Missing)} from {ModelSearch.NicePack(current.Source.Pack)} is not on this computer.");
            }

            if (current.Prefab == null)
            {
                if (ModelSlots.Local != null)
                {
                    problems.Add("There is no model for it on this computer, so the game shows a simple shape.");
                }

                return problems;
            }

            var key = $"{AssetDatabase.GetAssetPath(current.Prefab)}|{AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(current.Prefab))}|{current.Place.Scale}";
            if (!_warnings.TryGetValue(slot.Id, out var known) || known.Key != key)
            {
                known = (key, slot.Need == ModelNeed.Icon || slot.Need == ModelNeed.LookOnly
                    ? new List<string>()
                    : WarningsOfUsed(slot, current));
                _warnings[slot.Id] = known;
            }

            problems.AddRange(known.Warnings);
            return problems;
        }

        /// <summary>The large picture of the game's own model is not news and nothing to do something about; that of a choice is.</summary>
        private List<string> WarningsOfUsed(ModelSlot slot, ModelSwitch.Current current)
        {
            var facts = ModelFacts.Of(current.Prefab);
            return ModelRules.Warnings(slot.Need, facts, current.Place.Scale, current.IsChosen ? PicturesBeside(slot.Id) : facts.Pictures);
        }

        /// <summary>The pictures all other models in the game load anyway.</summary>
        private HashSet<Texture> PicturesBeside(string id)
        {
            _picturesOf ??= _slots.Where(s => s.Need != ModelNeed.Icon && s.Need != ModelNeed.LookOnly).Select(s => (s.Id, ModelSwitch.InUse(s).Prefab))
                .Where(s => s.Prefab != null).ToDictionary(s => s.Id, s => ModelFacts.Of(s.Prefab).Pictures);
            return new HashSet<Texture>(_picturesOf.Where(p => p.Key != id).SelectMany(p => p.Value));
        }

        // ------------------------------------------------------------------ one thing

        private void BuildTop()
        {
            _top.Clear();
            var slot = Slot;
            if (slot == null)
            {
                _top.Add(ToolUi.Note("There is nothing to show yet."));
                return;
            }

            _now = ModelSwitch.InUse(slot);
            if (_yaw < 0f)
            {
                (_yaw, _pitch) = (ModelPictures.YawFor(slot.Need), ModelPictures.PitchFor(slot.Need));
            }

            var name = new Label(slot.Name);
            name.style.fontSize = 16;
            name.style.unityFontStyleAndWeight = FontStyle.Bold;
            _top.Add(name);
            _top.Add(ToolUi.Note(slot.Need == ModelNeed.Weapon && slot.Help.Length == 0 ? "How it is held and which parts move is set in the Weapon Creator." : slot.Help));

            var cards = ToolUi.Row();
            cards.style.alignItems = Align.FlexStart;
            _nowPicture = Picture();
            _newPicture = Picture();
            cards.Add(Card("Now in the game", _nowPicture, NowText(slot), NowButtons(slot)));
            if (slot.Need != ModelNeed.LookOnly)
            {
                cards.Add(Card("New", _newPicture, NewText(slot), NewButtons(slot)));
                cards.Add(Side(slot));
            }

            _top.Add(cards);
            Draw();

            var canChoose = slot.Need != ModelNeed.LookOnly;
            _grid.style.display = canChoose ? DisplayStyle.Flex : DisplayStyle.None;
            if (canChoose)
            {
                var heading = new Label("Choose another one: click a picture to see it beside the one in use");
                heading.style.unityFontStyleAndWeight = FontStyle.Bold;
                heading.style.marginTop = heading.style.marginBottom = 6;
                _top.Add(heading);
                if (_gridSlot != slot.Id)
                {
                    _gridSlot = slot.Id;
                    _grid.Fill(slot.Need, slot.Need == ModelNeed.Weapon ? ModelSearch.CategoryOf(KindOf(slot)) : null);
                }
            }
        }

        private static WeaponModelSetup.Kind KindOf(ModelSlot slot) => slot.Weapon.Class switch
        {
            Game.Net.Combat.WeaponClass.Pistol => WeaponModelSetup.Kind.Pistol,
            Game.Net.Combat.WeaponClass.Shotgun => WeaponModelSetup.Kind.Shotgun,
            Game.Net.Combat.WeaponClass.AssaultRifle => WeaponModelSetup.Kind.Rifle,
            Game.Net.Combat.WeaponClass.Sniper => WeaponModelSetup.Kind.Sniper,
            _ => WeaponModelSetup.Kind.Melee,
        };

        private Image Picture()
        {
            var picture = new Image { scaleMode = ScaleMode.ScaleToFit };
            picture.style.width = CardWidth;
            picture.style.height = CardHeight;
            picture.style.backgroundColor = ModelPictures.Background;
            picture.tooltip = "Drag to turn, use the wheel to come closer.";
            picture.RegisterCallback<PointerDownEvent>(e => picture.CapturePointer(e.pointerId));
            picture.RegisterCallback<PointerUpEvent>(e => picture.ReleasePointer(e.pointerId));
            picture.RegisterCallback<PointerMoveEvent>(e =>
            {
                if (picture.HasPointerCapture(e.pointerId))
                {
                    _yaw = Mathf.Repeat(_yaw + e.deltaPosition.x * 0.5f, 360f);
                    _pitch = Mathf.Clamp(_pitch + e.deltaPosition.y * 0.5f, -80f, 85f);
                    Draw();
                }
            });
            picture.RegisterCallback<WheelEvent>(e =>
            {
                _zoom = Mathf.Clamp(_zoom * Mathf.Pow(1.1f, -Mathf.Sign(e.delta.y)), 0.5f, 8f);
                e.StopPropagation();
                Draw();
            });
            return picture;
        }

        private static VisualElement Card(string title, Image picture, VisualElement text, VisualElement buttons)
        {
            var card = ToolUi.Section(title);
            card.style.width = CardWidth + 20;
            card.style.flexShrink = 0;
            card.style.marginRight = 8;
            card.style.marginBottom = 0;
            card.Add(picture);
            card.Add(text);
            card.Add(buttons);
            return card;
        }

        /// <summary>Both turn together, so that they can be compared.</summary>
        private void Draw()
        {
            Draw(_nowStage, _nowPicture, _now?.Prefab);
            Draw(_newStage, _newPicture, _new);
        }

        private void Draw(ModelStage stage, Image picture, Object model)
        {
            if (stage == null || picture == null)
            {
                return;
            }

            var sprite = model as Sprite ?? SpriteOf(model as GameObject);
            if (sprite != null || model == null)
            {
                picture.image = sprite != null ? sprite.texture : null;
                return;
            }

            if (((GameObject)model).GetComponentInChildren<CanvasRenderer>(true) != null)
            {
                picture.image = null;
                return;
            }

            try
            {
                stage.Show((GameObject)model);
                var scale = EditorGUIUtility.pixelsPerPoint;
                var (width, height) = (Mathf.RoundToInt(CardWidth * scale), Mathf.RoundToInt(CardHeight * scale));
                stage.Render(width, height, _yaw, _pitch, _zoom, ModelPictures.Background);
                picture.image = stage.Render(width, height, _yaw, _pitch, _zoom, ModelPictures.Background);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                picture.image = null;
            }

            picture.MarkDirtyRepaint();
        }

        private VisualElement NowText(ModelSlot slot)
        {
            var text = new VisualElement();
            Line(text, Say(_now), true);
            if (!string.IsNullOrEmpty(_now.Source.Pack))
            {
                Line(text, "Pack: " + ModelSearch.NicePack(_now.Source.Pack));
            }

            if (_now.Prefab != null)
            {
                Facts(text, slot, ModelFacts.Of(_now.Prefab), _now.Place.Scale);
            }

            Problems(text, Warnings(slot, _now));
            return text;
        }

        private VisualElement NewText(ModelSlot slot)
        {
            var text = new VisualElement();
            if (_new == null)
            {
                text.Add(ToolUi.Note("Click a picture below, or one of your favourites."));
                return text;
            }

            var source = ModelSwitch.SourceOf(_new);
            Line(text, ModelSearch.Nice(source.Name), true);
            Line(text, "Pack: " + ModelSearch.NicePack(source.Pack));
            if (_new is GameObject prefab)
            {
                var facts = ModelFacts.Of(prefab);
                Facts(text, slot, facts, 1f);
                Problems(text, ModelRules.Warnings(slot.Need, facts, 1f, PicturesBeside(slot.Id)));
            }

            return text;
        }

        private static void Facts(VisualElement text, ModelSlot slot, ModelFacts facts, float scale)
        {
            if (slot.Need == ModelNeed.Icon || slot.Need == ModelNeed.LookOnly)
            {
                return;
            }

            Line(text, $"{facts.Triangles:N0} triangles, {Count(facts.Materials, "material")}, drawn in {Count(facts.Pieces, "piece")}");
            if (facts.Size != Vector3.zero)
            {
                Line(text, slot.Need == ModelNeed.Weapon
                    ? $"{facts.Size.z * scale:0.00} m long, {facts.Size.y * scale:0.00} m high"
                    : slot.Need != ModelNeed.Prop && slot.Need != ModelNeed.Glass && slot.Need != ModelNeed.Shatter && slot.Need != ModelNeed.Stain
                    ? $"{facts.Size.y * scale:0.00} m tall"
                    : $"{facts.Size.y * scale:0.00} m high, {facts.Size.x * scale:0.00} m wide, {facts.Size.z * scale:0.00} m deep");
            }
        }

        private static string Count(int n, string what) => n == 1 ? "1 " + what : $"{n} {what}s";

        private static void Line(VisualElement host, string text, bool isBold = false)
        {
            var line = new Label(text);
            line.style.whiteSpace = WhiteSpace.Normal;
            line.style.unityFontStyleAndWeight = isBold ? FontStyle.Bold : FontStyle.Normal;
            host.Add(line);
        }

        private static void Problems(VisualElement host, List<string> problems)
        {
            if (problems.Count > 0)
            {
                var lines = new VisualElement();
                ToolUi.ShowProblems(lines, problems, string.Empty);
                host.Add(lines);
            }
        }

        private VisualElement NowButtons(ModelSlot slot)
        {
            var row = ToolUi.Row();
            row.style.marginTop = 6;
            row.style.flexWrap = Wrap.Wrap;
            if (_now.IsChosen)
            {
                row.Add(ToolUi.Button("Back to the game's own", () => Do(slot, () => ModelSwitch.Reset(slot)), BackHelp(slot)));
            }

            if (slot.Need == ModelNeed.Weapon && OpenWeapon != null)
            {
                row.Add(ToolUi.Button("Hands and parts...", () => OpenWeapon(slot.Weapon.Id), "Opens the weapon in the Weapon Creator, on the page Model."));
            }

            return row;
        }

        private static string BackHelp(ModelSlot slot) => slot.Need != ModelNeed.Weapon ? "Your choice stays in the list beside this, so you can take it again."
            : WeaponVisualsGenerator.IsStarter(slot.Weapon.Id) ? "The model it came with. How yours was held is remembered."
            : "The look of the game's first weapon of this type. How yours was held is remembered.";

        private VisualElement NewButtons(ModelSlot slot)
        {
            var row = ToolUi.Row();
            row.style.marginTop = 6;
            if (_new == null)
            {
                return row;
            }

            var model = _new;
            var source = ModelSwitch.SourceOf(model);
            var isUsed = _now.Source.Equals(source) && _now.LooksLike == null;
            var use = ToolUi.Button(isUsed ? "In use" : "Use this", () => Use(slot, source, model), primary: !isUsed);
            use.SetEnabled(!isUsed);
            row.Add(use);
            if (!slot.IsOwnIcon)
            {
                row.Add(Star(slot, source));
            }

            return row;
        }

        private Button Star(ModelSlot slot, ModelChoices.Source source)
        {
            var isMarked = ModelChoices.Shared.FindFavourite(slot.Id, source)?.Marked == true;
            return ToolUi.Button(isMarked ? "Take off the list" : "Add to favourites", () =>
            {
                var choices = ModelChoices.Shared;
                Undo.RecordObject(choices, "Change Favourites");
                var favourite = choices.FindFavourite(slot.Id, source) ?? choices.Remember(slot.Id, source, ModelChoices.Placement.None, null);
                favourite.Marked = !isMarked;
                choices.Save();
                BuildTop();
            }, "Favourites are switched with one click.");
        }

        private void Use(ModelSlot slot, ModelChoices.Source source, Object model)
        {
            var known = ModelChoices.Shared.FindFavourite(slot.Id, source);
            Do(slot, () => ModelSwitch.Choose(slot, model, _notes, hold: known?.Hold));
        }

        /// <summary>Does a change, shows what came of it and says so when it did not work.</summary>
        private void Do(ModelSlot slot, Func<string> change)
        {
            _notes.Clear();
            string problem;
            try
            {
                problem = change();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                problem = e.Message;
            }

            if (problem != null)
            {
                EditorUtility.DisplayDialog("This does not work", problem, "OK");
            }

            if (_slotId == slot.Id)
            {
                Reload();
            }
        }

        // ------------------------------------------------------------------ favourites, size and place

        private VisualElement Side(ModelSlot slot)
        {
            var side = new ScrollView(ScrollViewMode.Vertical);
            side.style.flexGrow = 1;
            side.style.flexShrink = 1;
            side.style.maxHeight = 330;
            foreach (var note in _notes)
            {
                var line = ToolUi.Note("• " + note);
                line.style.color = ToolUi.Accent;
                side.Add(line);
            }

            if (!slot.IsOwnIcon)
            {
                side.Add(Favourites(slot));
            }

            if (slot.Need == ModelNeed.Player || slot.Need == ModelNeed.Zombie || slot.Need == ModelNeed.Soldier || slot.Need == ModelNeed.Person || slot.Need == ModelNeed.Prop)
            {
                side.Add(Placing(slot));
            }

            return side;
        }

        private VisualElement Favourites(ModelSlot slot)
        {
            var box = ToolUi.Section("Favourites", "One click uses it.");
            var favourites = ModelChoices.Shared.FavouritesOf(slot.Id).ToList();
            if (favourites.Count == 0)
            {
                box.Add(ToolUi.Note("None yet. Click a picture below, then \"Add to favourites\"."));
            }

            foreach (var favourite in favourites)
            {
                Object model = slot.Need == ModelNeed.Icon ? ModelSwitch.FindSprite(favourite.Model) : (Object)ModelSwitch.FindPrefab(favourite.Model);
                var isUsed = _now.Source.Equals(favourite.Model) && _now.LooksLike == null;
                var picture = new Image { scaleMode = ScaleMode.ScaleToFit };
                picture.style.width = 44;
                picture.style.height = 32;
                picture.style.marginRight = 4;
                if (model != null)
                {
                    var ready = _pictures.TryGet(model, slot.Need);
                    picture.image = ready != null || !(model is GameObject prefab) ? ready : _pictures.Take(prefab, slot.Need);
                }

                var button = ToolUi.Button((isUsed ? "✓ " : string.Empty) + ModelSearch.Nice(favourite.Model.Name), () =>
                {
                    _new = null;
                    Use(slot, favourite.Model, model);
                }, model == null ? "Its pack is not on this computer." : "Use it");
                button.SetEnabled(model != null && !isUsed);
                button.style.flexGrow = 1;
                button.style.flexShrink = 1;
                var row = ToolUi.Row(picture, button, ToolUi.Button("×", () =>
                {
                    Undo.RecordObject(ModelChoices.Shared, "Change Favourites");
                    favourite.Marked = false;
                    ModelChoices.Shared.Save();
                    BuildTop();
                }, "Take it off the list"));
                row.style.marginBottom = 2;
                box.Add(row);
            }

            return box;
        }

        private VisualElement Placing(ModelSlot slot)
        {
            var box = ToolUi.Section("Size and place", "For a model that is too large, sinks in or looks the wrong way.");
            box.SetEnabled(_now.Prefab != null);
            var place = _now.Place;
            Number("Size", "%", place.Scale * 100f, 5f, 1000f, v => place.Scale = v / 100f);
            Number("Up / down", "cm", place.Offset.y * 100f, -300f, 300f, v => place.Offset.y = v / 100f);
            Number("Right / left", "cm", place.Offset.x * 100f, -300f, 300f, v => place.Offset.x = v / 100f);
            Number("Forward / back", "cm", place.Offset.z * 100f, -300f, 300f, v => place.Offset.z = v / 100f);
            Number("Turn", "degrees", place.Rotation.y, -360f, 360f, v => place.Rotation.y = v);
            return box;

            void Number(string name, string unit, float value, float min, float max, Action<float> set)
            {
                var field = new FloatField { value = (float)Math.Round(value, 2), isDelayed = true };
                field.style.width = 70;
                field.RegisterValueChangedCallback(e =>
                {
                    if (!float.IsNaN(e.newValue))
                    {
                        set(Mathf.Clamp(e.newValue, min, max));
                        Do(slot, () => ModelSwitch.Place(slot, place));
                    }
                });
                var label = new Label(name);
                label.style.width = 100;
                box.Add(ToolUi.Row(label, field, new Label(" " + unit)));
            }
        }

        // ------------------------------------------------------------------ the new one

        internal void ShowNew(Object model)
        {
            _new = model;
            _grid.Mark(AssetDatabase.GetAssetPath(model));
            BuildTop();
        }
    }
}
