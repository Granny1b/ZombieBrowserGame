using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.DevTools.AnimationReview;
using Game.DevTools.Editor;
using Game.DevTools.ModelManager;
using Game.Inventory.Editor;
using Game.Net.Combat;
using Game.Weapons;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Entry = Game.Weapons.WeaponVisualDefinition.Entry;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>
    /// What the weapon looks like and how it is held, with a live picture. Only a weapon with a model of its own has numbers
    /// to change here: one that looks like another weapon shares that weapon's.
    /// </summary>
    internal sealed class ModelTab : WeaponTab
    {
        private const float PreviewWidth = 400f;
        private const string NoPart = "none";

        private delegate void EntryEdit(ref Entry entry);

        private static readonly WeaponHold[] GunHolds = { WeaponHold.Rifle, WeaponHold.Stockless, WeaponHold.Pistol };

        private WeaponHoldPreview _preview;
        private Image _picture;
        private Label _message;
        private bool _isDrawingAsked;
        private float _yaw = 60f, _pitch = 10f, _zoom = 1f;
        private WeaponHoldPreview.Pose _pose = WeaponHoldPreview.Pose.Ready;
        private bool _showMarks = true;

        /// <summary>The weapon whose hands a new model starts with.</summary>
        private string _exampleId;

        private string _weaponId;

        /// <summary>What was unsure about the last model that was chosen.</summary>
        private List<string> _notes = new List<string>();

        public ModelTab(WeaponCreatorWindow window)
            : base(window)
        {
        }

        private bool IsStarter => WeaponVisualsGenerator.IsStarter(Weapon.Id);

        /// <summary>It has a model that the owner chose for it.</summary>
        private bool HasOwnModel => WeaponModelSetup.HasOwnModel(Weapon);

        public override void Leave()
        {
            _preview?.Dispose();
            _preview = null;
        }

        protected override void Build()
        {
            if (_weaponId != Weapon.Id)
            {
                _weaponId = Weapon.Id;
                _exampleId = null;
                _notes.Clear();
            }

            var problem = HasOwnModel && LocalWeaponSetup.IsOld(Weapon.ModelId) ? LocalWeaponSetup.Refresh(Weapon.ModelId) : null;
            Root.style.flexDirection = FlexDirection.Row;
            var page = Scroll();
            page.style.flexBasis = 0;
            if (problem != null)
            {
                var line = ToolUi.Note("The model could not be made ready for the game. " + problem);
                line.style.color = ToolUi.Bad;
                page.Add(line);
            }

            page.Add(Look());
            if (HasOwnModel && TryFindEntry(out _))
            {
                page.Add(Held());
                page.Add(Fit());
                if (!Weapon.IsMelee)
                {
                    page.Add(Parts());
                }
            }

            page.Add(IconSection());
            Root.Add(Preview());
        }

        // ------------------------------------------------------------------ what it looks like

        private VisualElement Look()
        {
            var box = ToolUi.Section("What it looks like");
            var others = Window.Weapons.Where(w => w != Weapon && w.IsMelee == Weapon.IsMelee).ToList();
            if (IsStarter)
            {
                box.Add(ToolUi.Note(HasOwnModel ? "You chose another model for this weapon." : "This is the model it came with."));
                if (HasOwnModel)
                {
                    box.Add(ToolUi.Row(ToolUi.Button("Back to the game's own", UseFirstLook, "The model it came with. How yours was held is remembered.")));
                }
            }
            else
            {
                var looks = new List<WeaponDefinition>(others);
                if (HasOwnModel)
                {
                    looks.Insert(0, null);
                }

                var like = ChoiceField(looks, w => w == null ? "its own model" : WeaponWords.Name(w),
                    () => HasOwnModel ? null : Window.Weapons.Find(w => w != Weapon && w.ModelId == Weapon.ModelId), UseLookOf);
                box.Add(ToolUi.Field("Looks like", like));
            }

            var example = Window.Weapons.Find(w => w.Id == _exampleId) ??
                          others.Find(w => w.ModelId == Weapon.ModelId) ?? others.Find(w => w.Class == Weapon.Class) ?? others.FirstOrDefault();
            if (example == null)
            {
                return box;
            }

            _exampleId = example.Id;
            var examples = WeaponTab.Dropdown(others, WeaponWords.Name, w => _exampleId = w.Id);
            examples.SetValueWithoutNotify(examples.choices[others.IndexOf(example)]);
            box.Add(Explained("Hold a new model like", examples, "The hands start as on this weapon."));
            var choose = ToolUi.Button("Choose a model...", PickModel, "Shows the weapons of your packs.", primary: true);
            var other = new ObjectField { objectType = typeof(GameObject), allowSceneObjects = false };
            other.RegisterValueChangedCallback(e =>
            {
                if (e.newValue is GameObject prefab)
                {
                    ChooseModel(prefab);
                }
            });
            box.Add(ToolUi.Row(choose, ToolUi.Button("Compare and favourites...", () => ModelManagerWindow.Open(Weapon.Id),
                "Opens the Model Manager: old and new side by side.")));
            box.Add(Explained("Or another model", other, "Drag a prefab from the Project window here."));
            foreach (var note in _notes)
            {
                box.Add(ToolUi.Note("• " + note));
            }

            return box;
        }

        private void UseLookOf(WeaponDefinition other)
        {
            if (other == null || HasOwnModel && !EditorUtility.DisplayDialog($"Look like {WeaponWords.Name(other)}?",
                    $"{WeaponWords.Name(Weapon)} loses its own model, and how it is held.", "Change the look", "Cancel"))
            {
                Show();
                return;
            }

            var problem = WeaponModelSetup.UseLookOf(Weapon, other);
            _notes.Clear();
            Finish(problem);
        }

        private void PickModel()
        {
            var weapon = Weapon;
            ModelPickerWindow.Open("Choose a model for " + WeaponWords.Name(weapon), ModelNeed.Weapon, ModelSearch.CategoryOf(KindOf(weapon.Class)), prefab =>
            {
                if (Weapon == weapon) // else the owner went on to another weapon meanwhile
                {
                    ChooseModel(prefab);
                }
            });
        }

        internal static WeaponModelSetup.Kind KindOf(WeaponClass type) => type switch
        {
            WeaponClass.Pistol => WeaponModelSetup.Kind.Pistol,
            WeaponClass.Shotgun => WeaponModelSetup.Kind.Shotgun,
            WeaponClass.AssaultRifle => WeaponModelSetup.Kind.Rifle,
            WeaponClass.Sniper => WeaponModelSetup.Kind.Sniper,
            _ => WeaponModelSetup.Kind.Melee,
        };

        private void UseFirstLook()
        {
            _notes.Clear();
            string problem = null;
            WeaponCreatorWindow.Try(() => problem = ModelSwitch.Reset(new ModelSlot { Id = Weapon.Id, Need = ModelNeed.Weapon, Weapon = Weapon }));
            Finish(problem);
        }

        private void ChooseModel(GameObject prefab)
        {
            var example = Window.Weapons.Find(w => w.Id == _exampleId);
            WeaponModelSetup.Result result = null;
            if (!WeaponCreatorWindow.Busy("The model and its picture are being made ready...", () => result = WeaponModelSetup.Choose(Weapon, example, prefab)))
            {
                return;
            }

            _notes = result.Done ? result.Notes : new List<string>();
            if (result.Done)
            {
                _notes.Add("Next: \"Fit the hands\" below. They are still where the other weapon has them.");
            }

            Finish(result.Done ? null : string.Join("\n", result.Problems));
        }

        /// <summary>The weapon has another look: its item follows, and the page is built new.</summary>
        private void Finish(string problem)
        {
            WeaponItemSync.Sync(Weapon);
            if (problem != null)
            {
                EditorUtility.DisplayDialog("This does not work", problem, "OK");
            }

            Window.Reload();
        }

        // ------------------------------------------------------------------ how it is held

        private VisualElement Held()
        {
            var box = ToolUi.Section("How it is held", "Let the tool put the hands on the weapon first, then correct what is not right.");
            box.Add(ToolUi.Row(ToolUi.Button("Fit the hands (takes a while)", FitHands, "Puts the palms and every finger on the weapon.")));
            if (!Weapon.IsMelee)
            {
                box.Add(ToolUi.Field("Kind of hold", ChoiceField(GunHolds, Hold, () => Mine().Hold, v => Edit("Change Hold", (ref Entry e) => e.Hold = v))));
            }

            box.Add(Place("Right hand", () => Mine().GripPosition, v => Edit("Move Right Hand", (ref Entry e) => e.GripPosition = v), 60f));
            var both = new Toggle();
            both.RegisterValueChangedCallback(e => Edit("Change Left Hand", (ref Entry entry) => entry.HasSupportHand = e.newValue));
            OnShow(() => both.SetValueWithoutNotify(Mine().HasSupportHand));
            box.Add(ToolUi.Field("Left hand holds it too", both));
            var left = Place("Left hand", () => Mine().SupportHandPosition, v => Edit("Move Left Hand", (ref Entry e) => e.SupportHandPosition = v), 100f);
            ShowIf(left, () => Mine().HasSupportHand);
            box.Add(left);
            box.Add(Place("Place in front of the body", () => Mine().HoldOffset, v => Edit("Move Weapon", (ref Entry e) => e.HoldOffset = v), 40f));
            if (!Weapon.IsMelee)
            {
                box.Add(Place("Place while aiming", () => Mine().AdsOffset, v => Edit("Move Weapon While Aiming", (ref Entry e) => e.AdsOffset = v), 40f));
                box.Add(Place("End of the barrel", () => Mine().MuzzlePosition, v => Edit("Move Muzzle", (ref Entry e) => e.MuzzlePosition = v), 150f));
                box.Add(Explained("Jumps back", ToolUi.Row(SlideField(0f, 30f, () => Mine().KickBack * 100f,
                    v => Edit("Change Kick", (ref Entry e) => e.KickBack = Mathf.Min(0.3f, v / 100f))), Unit("cm")), "With every shot. Only a picture."));
                box.Add(Explained("Jumps up", ToolUi.Row(SlideField(0f, 45f, () => Mine().KickPitch,
                    v => Edit("Change Kick", (ref Entry e) => e.KickPitch = v)), Unit("degrees")), "The recoil of the aim is under Handling."));
            }

            return box;
        }

        private static string Hold(WeaponHold hold) => hold switch
        {
            WeaponHold.Rifle => "Long gun, against the shoulder",
            WeaponHold.Stockless => "Long gun without a stock",
            WeaponHold.Pistol => "Pistol, arms forward",
            _ => "Two hands on a handle",
        };

        private void FitHands()
        {
            string problem = null;
            if (WeaponCreatorWindow.Try(() => problem = HandFitter.FitAndStore(WeaponVisualsGenerator.Ensure(), Weapon.ModelId, Mine().PrefabName)))
            {
                if (problem == null)
                {
                    _notes.Clear();
                }

                Finish(problem);
            }
        }

        private VisualElement Fit()
        {
            var box = ToolUi.Section("The model itself", "The barrel must point forward and the handle must lie where the hand is. Changes here take a moment.");
            box.Add(Three("Move it", "cm", -100f, 100f, () => Mine().ModelOffset * 100f, v => Edit("Move Model", (ref Entry e) => e.ModelOffset = v / 100f, true)));
            box.Add(Three("Turn it", "degrees", -180f, 180f, () => Mine().ModelEuler, v => Edit("Turn Model", (ref Entry e) => e.ModelEuler = v, true)));
            return box;
        }

        private VisualElement Parts()
        {
            var box = ToolUi.Section("Moving parts", "Which parts of the model move when it shoots and reloads.");
            var names = new List<string> { string.Empty };
            names.AddRange(PartNames(Mine()));
            box.Add(Part("Slide", "Jumps back with every shot, unless there is a bolt or lever.", () => Mine().SlideChild, (ref WeaponModelSetup.Parts p, string v) => p.Slide = v));
            box.Add(Part("Bolt or lever", "The right hand works it between two shots.", () => Mine().BoltChild,
                (ref WeaponModelSetup.Parts p, string v) => p.Bolt = v));
            box.Add(Part("Magazine", "Comes out when reloading.", () => Mine().MagazineChild, (ref WeaponModelSetup.Parts p, string v) => p.Magazine = v));
            return box;

            VisualElement Part(string name, string hint, Func<string> get, PartEdit set) => Explained(name, ChoiceField(names,
                n => n.Length == 0 ? NoPart : n, () => get() ?? string.Empty, v => ChangePart(set, v)), hint);
        }

        private delegate void PartEdit(ref WeaponModelSetup.Parts parts, string part);

        /// <summary>The part also gets what it needs to move; one that cannot be used changes nothing.</summary>
        private void ChangePart(PartEdit set, string part)
        {
            var entry = Mine();
            var parts = new WeaponModelSetup.Parts { Slide = entry.SlideChild, Bolt = entry.BoltChild, Magazine = entry.MagazineChild };
            set(ref parts, part);
            string problem = null;
            if (!WeaponCreatorWindow.Try(() => problem = WeaponModelSetup.SetParts(ref entry, LocalWeaponSetup.FindSource(entry), parts)))
            {
                Show();
                return;
            }

            if (problem != null)
            {
                EditorUtility.DisplayDialog("This does not work", problem, "OK");
                Show();
                return;
            }

            Edit("Change Moving Part", (ref Entry e) => e = entry, true);
        }

        /// <summary>The children of the model in the pack: the copy the game uses has the others joined together.</summary>
        private static IEnumerable<string> PartNames(Entry entry)
        {
            var paths = AssetDatabase.FindAssets(entry.PrefabName + " t:Prefab").Select(guid => AssetDatabase.GUIDToAssetPath(guid))
                .Where(p => Path.GetFileNameWithoutExtension(p) == entry.PrefabName).ToList();
            var path = paths.Find(p => LocalAssetRegistrySetup.PackOf(p) == entry.PackName) ?? paths.FirstOrDefault();
            var model = path != null ? AssetDatabase.LoadAssetAtPath<GameObject>(path) : null;
            var known = new[] { entry.SlideChild, entry.BoltChild, entry.MagazineChild };
            var children = model != null ? model.transform.Cast<Transform>().Select(t => t.name) : Enumerable.Empty<string>();
            return known.Where(n => !string.IsNullOrEmpty(n)).Concat(children).Distinct().OrderBy(n => n, StringComparer.Ordinal);
        }

        // ------------------------------------------------------------------ the numbers of the model

        private int IndexOfEntry(WeaponVisualDefinition visuals) =>
            Array.FindIndex(visuals.Entries, e => e.ModelId == WeaponModelSetup.OwnModelId(Weapon) && !string.IsNullOrEmpty(e.PrefabName));

        private bool TryFindEntry(out Entry entry)
        {
            var visuals = WeaponVisualsGenerator.Ensure();
            var index = IndexOfEntry(visuals);
            entry = index >= 0 ? visuals.Entries[index] : default;
            return index >= 0;
        }

        private Entry Mine()
        {
            TryFindEntry(out var entry);
            return entry;
        }

        /// <param name="newCopy">The change is in the model's local copy, which must be made again.</param>
        private void Edit(string what, EntryEdit edit, bool newCopy = false)
        {
            var visuals = WeaponVisualsGenerator.Ensure();
            var index = IndexOfEntry(visuals);
            if (index < 0)
            {
                return;
            }

            Undo.RecordObject(visuals, what);
            edit(ref visuals.Entries[index]);
            EditorUtility.SetDirty(visuals);
            if (newCopy)
            {
                var problem = LocalWeaponSetup.Refresh(Weapon.ModelId);
                if (problem != null)
                {
                    EditorUtility.DisplayDialog("This does not work", problem, "OK");
                }
            }

            Window.Refresh();
        }

        /// <summary>Three sliders in centimetres, folded away: most weapons need only one or two of them.</summary>
        private VisualElement Place(string name, Func<Vector3> get, Action<Vector3> set, float most)
        {
            var fold = new Foldout { text = name, value = false };
            var axes = new[] { "Left / right", "Down / up", "Back / forward" };
            for (var i = 0; i < 3; i++)
            {
                var axis = i;
                fold.Add(ToolUi.Field(axes[i], ToolUi.Row(SlideField(-most, most, () => get()[axis] * 100f, v =>
                {
                    var place = get();
                    place[axis] = v / 100f;
                    set(place);
                }), Unit("cm"))));
            }

            return fold;
        }

        private VisualElement Three(string name, string unit, float min, float max, Func<Vector3> get, Action<Vector3> set)
        {
            var row = ToolUi.Row();
            for (var i = 0; i < 3; i++)
            {
                var axis = i;
                var field = NumberField(min, max, () => get()[axis], v =>
                {
                    var all = get();
                    all[axis] = v;
                    set(all);
                });
                field.style.width = 60;
                row.Add(field);
            }

            row.Add(Unit(unit));
            return Explained(name, row, unit == "cm" ? "Right, up, forward." : "Up and down, left and right, over to the side.");
        }

        /// <summary>A field with its hint on a line of its own: beside the picture there is no room for both in one row.</summary>
        private static VisualElement Explained(string name, VisualElement control, string hint)
        {
            var note = ToolUi.Note(hint);
            note.style.marginLeft = 173; // under the control
            var field = new VisualElement();
            field.Add(ToolUi.Field(name, control));
            field.Add(note);
            return field;
        }

        // ------------------------------------------------------------------ the icon

        private VisualElement IconSection()
        {
            var box = ToolUi.Section("Icon", "The picture in the inventory and on the screen.");
            var icon = new Image { scaleMode = ScaleMode.ScaleToFit };
            icon.style.width = 160;
            icon.style.height = 80;
            icon.style.marginBottom = 6;
            OnShow(() => icon.sprite = WeaponCreatorWindow.Icon(Weapon.IconId));
            box.Add(icon);
            if (IsStarter && !HasOwnModel)
            {
                box.Add(ToolUi.Note("The icon it came with. In the Model Manager, under Icons, you can choose another picture for it."));
                return box;
            }

            var id = WeaponModelSetup.OwnIconId(Weapon);
            box.Add(ToolUi.Row(
                ToolUi.Button("Make from the model", () => SetIcon(() => LocalHudSetup.MakeIcon(id, Weapon.ModelId))),
                ToolUi.Button("Choose a picture...", () =>
                {
                    var path = EditorUtility.OpenFilePanel("Choose a picture for " + WeaponWords.Name(Weapon), string.Empty, "png");
                    if (!string.IsNullOrEmpty(path))
                    {
                        SetIcon(() => LocalHudSetup.SetIcon(id, path));
                    }
                }, "A PNG file, best with a transparent background.")));
            var sprite = new ObjectField { objectType = typeof(Sprite), allowSceneObjects = false };
            sprite.RegisterValueChangedCallback(e =>
            {
                if (e.newValue is Sprite picture)
                {
                    SetIcon(() => LocalHudSetup.SetIcon(id, picture));
                }
            });
            box.Add(ToolUi.Field("Or from the project", sprite));
            return box;
        }

        /// <summary>The weapon gets an icon of its own first when it shared one.</summary>
        private void SetIcon(Func<string> make)
        {
            string problem = null;
            if (!WeaponCreatorWindow.Try(() => problem = make()))
            {
                return;
            }

            if (problem != null)
            {
                EditorUtility.DisplayDialog("This does not work", problem + "\n\nThe icon stays as it was.", "OK");
                return;
            }

            Window.Change("Change Icon", () => Weapon.IconId = WeaponModelSetup.OwnIconId(Weapon));
        }

        // ------------------------------------------------------------------ the picture

        private VisualElement Preview()
        {
            var column = new VisualElement();
            column.style.width = PreviewWidth;
            column.style.flexShrink = 0;
            column.style.marginLeft = 8;

            _isDrawingAsked = false; // what was asked of the old picture never happens
            _preview = new WeaponHoldPreview(Weapon.ModelId) { Weapon = Weapon };
            _picture = new Image { scaleMode = ScaleMode.StretchToFill };
            _picture.style.flexGrow = 1;
            _picture.style.flexBasis = 0; // the size of the drawing must not change the size of the picture
            _picture.style.minHeight = 200;
            _picture.RegisterCallback<AttachToPanelEvent>(_ =>
            {
                _isDrawingAsked = false;
                AskForDrawing();
            });
            _picture.RegisterCallback<GeometryChangedEvent>(_ => AskForDrawing());
            _picture.RegisterCallback<PointerDownEvent>(e => _picture.CapturePointer(e.pointerId));
            _picture.RegisterCallback<PointerUpEvent>(e => _picture.ReleasePointer(e.pointerId));
            _picture.RegisterCallback<PointerMoveEvent>(e =>
            {
                if (_picture.HasPointerCapture(e.pointerId))
                {
                    _yaw = Mathf.Repeat(_yaw + e.deltaPosition.x * 0.5f, 360f);
                    _pitch = Mathf.Clamp(_pitch + e.deltaPosition.y * 0.5f, -80f, 80f);
                    AskForDrawing();
                }
            });
            _picture.RegisterCallback<WheelEvent>(e =>
            {
                _zoom = Mathf.Clamp(_zoom * Mathf.Pow(1.1f, -Mathf.Sign(e.delta.y)), 0.5f, 8f);
                e.StopPropagation();
                AskForDrawing();
            });

            _message = new Label("The picture is being made...");
            _message.style.color = ToolUi.Muted;
            _message.style.whiteSpace = WhiteSpace.Normal;
            column.Add(Views());
            column.Add(_picture);
            column.Add(_message);
            column.Add(Marks());
            column.Add(ToolUi.Note("Drag to turn, use the wheel to come closer. Without the packs on this computer you see a simple stand-in."));
            OnShow(AskForDrawing);
            return column;
        }

        private VisualElement Views()
        {
            var views = new[] { (Name: "Ready", Pose: WeaponHoldPreview.Pose.Ready), (Name: "Aiming", Pose: WeaponHoldPreview.Pose.Aim),
                (Name: "Model only", Pose: WeaponHoldPreview.Pose.ModelOnly) };
            var row = ToolUi.Row();
            row.style.marginBottom = 4;
            var buttons = new List<Button>();
            foreach (var view in views)
            {
                var button = ToolUi.Button(view.Name, () =>
                {
                    _pose = view.Pose;
                    MarkPose();
                    AskForDrawing();
                });
                buttons.Add(button);
                row.Add(button);
            }

            MarkPose();

            row.Add(ToolUi.Button("Look from the left", () =>
            {
                (_yaw, _pitch, _zoom) = (90f, 5f, 1f);
                AskForDrawing();
            }));
            return row;

            void MarkPose()
            {
                for (var i = 0; i < buttons.Count; i++)
                {
                    WeaponCreatorWindow.MarkChosen(buttons[i], views[i].Pose == _pose);
                }
            }
        }

        private VisualElement Marks()
        {
            var show = new Toggle { text = "Show dots", value = _showMarks };
            show.RegisterValueChangedCallback(e =>
            {
                _showMarks = e.newValue;
                AskForDrawing();
            });
            var row = ToolUi.Row(show, Mark(WeaponHoldPreview.GripColour, "right hand"), Mark(WeaponHoldPreview.LeftHandColour, "left hand"),
                Mark(WeaponHoldPreview.MuzzleColour, "end of the barrel"));
            row.style.flexWrap = Wrap.Wrap;
            row.style.flexShrink = 0;
            return row;
        }

        private static VisualElement Mark(Color colour, string name)
        {
            var dot = new VisualElement();
            dot.style.width = dot.style.height = 10;
            dot.style.flexShrink = 0;
            dot.style.marginLeft = 8;
            dot.style.marginRight = 3;
            dot.style.backgroundColor = colour;
            ToolUi.Round(dot, 5);
            ToolUi.Border(dot, Color.white);
            var mark = ToolUi.Row(dot, new Label(name));
            mark.style.flexShrink = 0;
            return mark;
        }

        /// <summary>One picture per frame, however many values changed.</summary>
        private void AskForDrawing()
        {
            if (!_isDrawingAsked)
            {
                _isDrawingAsked = true;
                _picture.schedule.Execute(Draw);
            }
        }

        private void Draw()
        {
            _isDrawingAsked = false;
            if (_preview == null)
            {
                return; // the page is closed
            }

            _message.style.color = ToolUi.Bad;

            var size = _picture.contentRect.size;
            if (!(size.x > 1f) || !(size.y > 1f))
            {
                _message.text = "There is no room for the picture. Make the window larger."; // drawn when the size changes
                return;
            }

            try
            {
                (_preview.ModelId, _preview.Weapon) = (Weapon.ModelId, Weapon);
                _preview.ShowMarkers = _showMarks;
                var scale = EditorGUIUtility.pixelsPerPoint;
                _picture.image = _preview.Render(Mathf.RoundToInt(size.x * scale), Mathf.RoundToInt(size.y * scale), _yaw, _pitch, _zoom, _pose);
                _message.text = _picture.image == null ? "Unity has no graphics now, so there is no picture." : _preview.Message ?? string.Empty;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                _picture.image = null;
                _message.text = "The picture could not be made: " + e.Message;
            }

            _picture.MarkDirtyRepaint();
        }
    }
}
