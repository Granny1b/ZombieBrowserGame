using System;
using Game.Core;
using Game.Net.Combat;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Game.UI
{
    /// <summary>
    /// Binds the owner's "Field Kit" HUD art (asset ID <see cref="HudSkinIds.FieldKit"/>, local registry override only) to
    /// the values the game has: health, stamina, the equipped weapon (name, magazine, reserve, fire mode, reload), weapon
    /// slots 1-4, the compass heading and the injury flash. The art is a UI prefab made outside the repository, so it is
    /// bound by child names (<see cref="RequiredPaths"/>); a prefab that misses one is refused and the HUD keeps its plain
    /// elements. Everything the game has no data for yet (zone, waypoint, interact prompt, inventory, slot 5) is removed by
    /// <see cref="Strip"/>, together with the prefab's own canvas, scaler, raycaster and buttons: the kit lives on
    /// <see cref="GameHud"/>'s one canvas and takes no clicks.
    /// Hunger, thirst and bleeding (ADR 023 S7) are optional: a local copy made before them has none, and then
    /// <see cref="HasNeeds"/> is false. The survival feature finds the kit through <see cref="Active"/> and pushes them in
    /// with <see cref="SetNeeds"/>, so this assembly needs no reference to it.
    /// Netcode-free and passive: <see cref="GameHud"/> pushes values in. Every setter returns at once when its value has
    /// not changed, and a shot only swaps cached strings (<see cref="HudText.MagazineCount"/>), so it allocates nothing.
    /// </summary>
    public sealed class FieldKitView
    {
        /// <summary>Weapon slots shown (<see cref="WeaponSlot"/>), keys 1-4.</summary>
        public const int SlotCount = 4;

        private const string Bearing = "Exploration/Bearing";
        private const string Vitals = "Exploration/Vitals";
        private const string Slots = "Exploration/QuickSlots";
        private const string Equipped = "Exploration/Equipped";

        /// <summary>The kit's children that must exist for it to be used at all.</summary>
        public static readonly string[] RequiredPaths =
        {
            "Injury", Bearing, Bearing + "/Shade", Bearing + "/Needle", Bearing + "/Tick 0", Bearing + "/Tick 1",
            Bearing + "/Tick 2", Bearing + "/Tick 3", Bearing + "/Tick 4", Bearing + "/Mark 0", Bearing + "/Mark 4",
            Vitals, Vitals + "/Health/Fill", Vitals + "/Stamina/Fill", Vitals + "/HealthValue",
            Slots, Slots + "/Slot 1", Slots + "/Slot 2", Slots + "/Slot 3", Slots + "/Slot 4",
            Equipped, Equipped + "/Icon", Equipped + "/Name", Equipped + "/Amount", Equipped + "/Capacity/Fill",
            Equipped + "/Hint",
        };

        /// <summary>The only children kept on the top levels: anything else is example art without data behind it.</summary>
        private static readonly string[] KeptRoots = { "Injury", "Exploration" };

        private static readonly string[] KeptExploration = { "Bearing", "Vitals", "QuickSlots", "Equipped" };

        /// <summary>Parts of the kept elements that show something the game does not have yet.</summary>
        private static readonly string[] UnboundPaths =
        {
            Bearing + "/Flag backing", Bearing + "/Waypoint", Slots + "/Slot 5",
        };

        // Hunger, thirst and bleeding (ADR 023): bound when the art has them.
        private const string Hunger = Vitals + "/Hunger";
        private const string Thirst = Vitals + "/Thirst";
        private const string Bleeding = Vitals + "/Bleeding";
        private const string GaugeFill = "/Gauge/Fill";

        /// <summary>The words on the bleeding mark: the art's example says the same.</summary>
        public const string BleedingWord = "BLEEDING";

        private static readonly Color NeedEmpty = new Color(0.95f, 0.25f, 0.2f, 1f);

        private static FieldKitView _active;

        private readonly Func<int, string> _weaponName;
        private readonly Func<int, Sprite> _weaponIcon;

        private readonly RectTransform _root;
        private readonly GameObject _bearing;
        private readonly GameObject _vitals;
        private readonly GameObject _slotsRoot;
        private readonly GameObject _equipped;
        private Vector2 _fittedTo = new Vector2(-1f, -1f);

        // Vitals
        private readonly Image _healthFill;
        private readonly Text _healthValue;
        private readonly Image _staminaFill;
        private int _shownHealth = int.MinValue;
        private int _shownMaxHealth = int.MinValue;
        private int _shownStaminaPermille = int.MinValue;

        // Needs (null without the art for them)
        private readonly GameObject _hunger;
        private readonly GameObject _thirst;
        private readonly GameObject _bleeding;
        private readonly Image _hungerFill;
        private readonly Image _thirstFill;
        private readonly Graphic _hungerIcon;
        private readonly Graphic _thirstIcon;
        private readonly Color _hungerColour;
        private readonly Color _thirstColour;
        private bool _needsShown;
        private int _shownFood = int.MinValue;
        private int _shownWater = int.MinValue;
        private bool _shownBleeding;
        private bool _shownStarving;
        private bool _shownThirsty;

        // Equipped weapon
        private readonly Image _icon;
        private readonly Text _name;
        private readonly Text _magazine;
        private readonly Text _reserve;
        private readonly GameObject _capacity;
        private readonly Image _capacityFill;
        private readonly Text _hint;
        private readonly Color _accent;
        private readonly Color _textColour;
        private readonly Color _hintColour;
        private int _shownWeaponIndex = int.MinValue;
        private int _shownMagazine = int.MinValue;
        private int _shownCapacity = int.MinValue;
        private int _shownReserve = int.MinValue;
        private bool _shownMelee;
        private bool _modeShown;
        private FireMode _shownMode;
        private WeaponPhase _shownPhase;

        // Slots
        private readonly Slot[] _slots = new Slot[SlotCount];
        private readonly SlotStyle _normal;
        private readonly SlotStyle _selected;
        private int _shownSlot = int.MinValue;

        // Compass
        private readonly RectTransform _strip;
        private readonly Text[] _marks;
        private readonly float _tickSpacing;
        private readonly Color _markColour;
        private int _shownHeadingStep = int.MinValue;
        private float _shownStripX = float.NaN;

        // Injury
        private readonly GameObject _injury;
        private readonly CanvasGroup _injuryGroup;

        private struct SlotStyle
        {
            public Color Plate, Recess, Key;
        }

        private sealed class Slot
        {
            public Image Plate, Recess, Icon;
            public Text Key, Stack, Label;
            public GameObject Selected;
            public bool Filled;
            public int WeaponIndex = int.MinValue;
            public int Magazine = int.MinValue;
        }

        /// <summary>
        /// Instantiates the kit under <paramref name="parent"/> when <paramref name="skins"/> (the local registry override;
        /// null in clean clones and CI) maps <see cref="HudSkinIds.FieldKit"/> to a usable prefab, else returns null and
        /// the caller builds its plain elements.
        /// </summary>
        public static FieldKitView TryCreate(AssetRegistry skins, RectTransform parent, Func<int, string> weaponName,
            Func<int, Sprite> weaponIcon)
        {
            var entry = AssetRegistry.Resolve(HudSkinIds.FieldKit, null, skins);
            if (entry == null || entry.Prefab == null)
            {
                return null;
            }

            var problem = Problem(entry.Prefab.transform);
            if (problem != null)
            {
                Debug.LogWarning($"[HUD] '{HudSkinIds.FieldKit}': {problem}; the plain HUD is used.");
                return null;
            }

            var instance = Object.Instantiate(entry.Prefab, parent, false);
            instance.name = "FieldKit";
            Strip(instance);
            return new FieldKitView((RectTransform)instance.transform, weaponName, weaponIcon);
        }

        /// <summary>Why <paramref name="kit"/> cannot be used as the Field Kit, or null when it can.</summary>
        public static string Problem(Transform kit)
        {
            if (!(kit is RectTransform))
            {
                return "not a UI prefab (no RectTransform)";
            }

            foreach (var path in RequiredPaths)
            {
                if (kit.Find(path) == null)
                {
                    return $"the prefab has no '{path}'";
                }
            }

            foreach (var path in new[] { Vitals + "/Health/Fill", Vitals + "/Stamina/Fill", Equipped + "/Icon", Equipped + "/Capacity/Fill" })
            {
                if (kit.Find(path).GetComponent<Image>() == null)
                {
                    return $"'{path}' has no Image";
                }
            }

            foreach (var path in new[]
                     {
                         Vitals + "/HealthValue", Equipped + "/Name", Equipped + "/Amount", Equipped + "/Hint",
                         Bearing + "/Mark 0", Bearing + "/Mark 4",
                     })
            {
                var text = kit.Find(path).GetComponent<Text>();
                if (text == null)
                {
                    return $"'{path}' has no Text";
                }

                if (text.font == null)
                {
                    return $"'{path}' has lost its font (is the art pack it comes from installed?)"; // it would show nothing
                }
            }

            for (var i = 1; i <= SlotCount; i++)
            {
                var slot = kit.Find($"{Slots}/Slot {i}");
                if (Part<Image>(slot, "Plate") == null || Part<Image>(slot, "Recess") == null || Part<Image>(slot, "Icon") == null ||
                    Part<Text>(slot, "Key") == null || Part<Text>(slot, "Stack") == null || slot.Find("Selected") == null)
                {
                    return $"'{slot.name}' needs Plate, Recess, Icon (Image), Key, Stack (Text) and Selected";
                }
            }

            return null;
        }

        /// <summary>
        /// Removes what must never reach the game from a copy of the art: its own canvas, scaler and raycaster, the
        /// buttons, and every element without data behind it. Used on the instance at run time and by the editor's setup
        /// tool on the local prefab copy (which keeps the unused pictures out of the WebGL download). Safe to repeat.
        /// </summary>
        public static void Strip(GameObject kit)
        {
            RemoveOthers(kit.transform, KeptRoots);
            RemoveOthers(kit.transform.Find("Exploration"), KeptExploration);
            foreach (var path in UnboundPaths)
            {
                var unbound = kit.transform.Find(path);
                if (unbound != null)
                {
                    Object.DestroyImmediate(unbound.gameObject);
                }
            }

            // Components that require the canvas go first.
            RemoveAll<Selectable>(kit);
            RemoveAll<BaseRaycaster>(kit);
            RemoveAll<CanvasScaler>(kit);
            RemoveAll<Canvas>(kit);
            foreach (var graphic in kit.GetComponentsInChildren<Graphic>(true))
            {
                graphic.raycastTarget = false;
            }
        }

        private FieldKitView(RectTransform root, Func<int, string> weaponName, Func<int, Sprite> weaponIcon)
        {
            _root = root;
            _weaponName = weaponName;
            _weaponIcon = weaponIcon;
            HudText.WarmCounts();

            // A prefab that was the root of its own canvas has no useful rect (the canvas drove it).
            root.anchorMin = Vector2.zero;
            root.anchorMax = Vector2.one;
            root.pivot = new Vector2(0.5f, 0.5f);
            root.anchoredPosition3D = Vector3.zero;
            root.sizeDelta = Vector2.zero;
            root.localRotation = Quaternion.identity;
            root.localScale = Vector3.one;
            root.SetAsFirstSibling(); // behind the reticle, the hit marker, the kill feed and the death screen
            root.Find("Exploration").gameObject.SetActive(true);

            _bearing = root.Find(Bearing).gameObject;
            _vitals = root.Find(Vitals).gameObject;
            _slotsRoot = root.Find(Slots).gameObject;
            _equipped = root.Find(Equipped).gameObject;

            _healthFill = root.Find(Vitals + "/Health/Fill").GetComponent<Image>();
            _staminaFill = root.Find(Vitals + "/Stamina/Fill").GetComponent<Image>();
            _healthValue = root.Find(Vitals + "/HealthValue").GetComponent<Text>();
            _healthFill.fillAmount = 0f;
            _staminaFill.fillAmount = 0f;
            _healthValue.text = string.Empty;

            // Hunger, thirst and bleeding (ADR 023) where the art has them, hidden until the server said something. A copy made
            // before them has none: then the two bars take the room the gauges would have.
            _hungerFill = Part<Image>(root, Hunger + GaugeFill);
            _thirstFill = Part<Image>(root, Thirst + GaugeFill);
            if (HasNeeds)
            {
                _hunger = root.Find(Hunger).gameObject;
                _thirst = root.Find(Thirst).gameObject;
                _hungerIcon = Part<Graphic>(root, Hunger + "/Icon");
                _thirstIcon = Part<Graphic>(root, Thirst + "/Icon");
                _hungerColour = _hungerIcon != null ? _hungerIcon.color : Color.white;
                _thirstColour = _thirstIcon != null ? _thirstIcon.color : Color.white;
                _hungerFill.fillAmount = _thirstFill.fillAmount = 0f;
                _hunger.SetActive(false);
                _thirst.SetActive(false);
                var bleeding = root.Find(Bleeding);
                if (bleeding != null)
                {
                    _bleeding = bleeding.gameObject;
                    foreach (var word in _bleeding.GetComponentsInChildren<Text>(true))
                    {
                        word.text = BleedingWord; // the art's example says the same; this keeps it so
                    }

                    _bleeding.SetActive(false);
                }
            }
            else
            {
                _hungerFill = _thirstFill = null;
                SetY(_healthFill.rectTransform.parent, 3f);
                SetY(_staminaFill.rectTransform.parent, -26f);
            }

            // Slots: the looks of a selected and an unselected slot are read from the art's own example.
            var selected = default(SlotStyle);
            var normal = default(SlotStyle);
            bool hasSelected = false, hasNormal = false;
            var centre = 0f;
            for (var i = 0; i < SlotCount; i++)
            {
                var rect = (RectTransform)root.Find($"{Slots}/Slot {i + 1}");
                var slot = new Slot
                {
                    Plate = Part<Image>(rect, "Plate"), Recess = Part<Image>(rect, "Recess"), Icon = Part<Image>(rect, "Icon"),
                    Key = Part<Text>(rect, "Key"), Stack = Part<Text>(rect, "Stack"), Selected = rect.Find("Selected").gameObject,
                };
                var style = new SlotStyle { Plate = slot.Plate.color, Recess = slot.Recess.color, Key = slot.Key.color };
                if (slot.Selected.activeSelf && !hasSelected)
                {
                    selected = style;
                    hasSelected = true;
                }
                else if (!slot.Selected.activeSelf && !hasNormal)
                {
                    normal = style;
                    hasNormal = true;
                }

                slot.Label = Copy(slot.Key, "Label", rect); // what is in the slot when its weapon has no icon mapped
                slot.Label.rectTransform.anchoredPosition = Vector2.zero;
                slot.Label.alignment = TextAnchor.MiddleCenter;
                slot.Label.text = string.Empty;
                slot.Icon.enabled = false;
                slot.Icon.sprite = null;
                slot.Icon.preserveAspect = true;
                slot.Stack.text = string.Empty;
                slot.Key.text = HudText.MagazineCount(i + 1);
                _slots[i] = slot;
                centre += rect.anchoredPosition.x / SlotCount;
            }

            _normal = hasNormal ? normal : selected;
            _selected = hasSelected ? selected : normal;
            var slotsRect = (RectTransform)_slotsRoot.transform;
            slotsRect.anchoredPosition = new Vector2(slotsRect.anchoredPosition.x - centre, slotsRect.anchoredPosition.y);

            // Equipped weapon: name, a magazine bar, then fire mode (left) and magazine / reserve (right).
            _icon = root.Find(Equipped + "/Icon").GetComponent<Image>();
            _name = root.Find(Equipped + "/Name").GetComponent<Text>();
            _magazine = root.Find(Equipped + "/Amount").GetComponent<Text>();
            _capacityFill = root.Find(Equipped + "/Capacity/Fill").GetComponent<Image>();
            _capacity = _capacityFill.transform.parent.gameObject;
            _hint = root.Find(Equipped + "/Hint").GetComponent<Text>();
            _accent = _selected.Key;
            _textColour = _name.color;
            _hintColour = _hint.color;
            _icon.enabled = false;
            _icon.sprite = null;
            _icon.preserveAspect = true;
            _name.text = _magazine.text = _hint.text = string.Empty;
            _reserve = Copy(_magazine, "Reserve", (RectTransform)_equipped.transform);
            _name.rectTransform.sizeDelta = new Vector2(194f, 44f); // up to the panel's right edge; lower than a line would shrink every name
            _name.rectTransform.anchoredPosition = new Vector2(38f, 26f);
            _name.horizontalOverflow = HorizontalWrapMode.Wrap;
            _name.verticalOverflow = VerticalWrapMode.Truncate;
            _name.resizeTextForBestFit = true; // long weapon names shrink instead of leaving the panel
            _name.resizeTextMaxSize = _name.fontSize;
            _name.resizeTextMinSize = 17;
            SetY(_capacity.transform, 5f);
            SetY(_hint.rectTransform, -24f);
            _hint.fontSize = 19;
            _magazine.fontSize = 36;
            _magazine.alignment = TextAnchor.MiddleRight;
            _magazine.rectTransform.sizeDelta = new Vector2(60f, 46f);
            _magazine.rectTransform.anchoredPosition = new Vector2(58f, -22f);
            _reserve.alignment = TextAnchor.MiddleLeft;
            _reserve.color = _hintColour;
            _reserve.rectTransform.sizeDelta = new Vector2(44f, 34f);
            _reserve.rectTransform.anchoredPosition = new Vector2(116f, -25f);
            _capacityFill.color = _accent;
            var stripe = root.Find(Equipped + "/Stripe");
            if (stripe != null && stripe.TryGetComponent<Image>(out var stripeImage))
            {
                stripeImage.color = _accent; // the art's turquoise marks water (its example item)
            }

            _marks = BuildStrip((RectTransform)_bearing.transform, out _strip, out _tickSpacing, out _markColour);
            var shade = (RectTransform)root.Find(Bearing + "/Shade");
            var hangers = NewRect("Markers", _bearing.transform);
            hangers.anchorMin = hangers.anchorMax = shade.anchorMin;
            hangers.anchoredPosition = shade.anchoredPosition - new Vector2(0f, shade.sizeDelta.y * 0.5f);
            CompassStrip.Current = new CompassStrip
            {
                Area = hangers, UnitsPerDegree = _tickSpacing / CompassMath.DegreesPerTick, HalfWidth = shade.sizeDelta.x * 0.5f,
            };

            _injury = root.Find("Injury").gameObject;
            _injuryGroup = _injury.TryGetComponent<CanvasGroup>(out var group) ? group : _injury.AddComponent<CanvasGroup>();
            _injuryGroup.alpha = 0f;
            _injuryGroup.interactable = false;
            _injuryGroup.blocksRaycasts = false;
            foreach (var splash in _injury.GetComponentsInChildren<RawImage>(true))
            {
                splash.enabled = splash.texture != null; // a missing texture would draw a white square
            }

            _injury.SetActive(false);
            SetVisible(false, false, false);
            _active = this;
        }

        /// <summary>
        /// The kit on the HUD now: null without the art (the plain HUD) or once that HUD is gone. The survival feature asks it
        /// (ADR 023 S7), so the plain look does not draw food and water a second time.
        /// </summary>
        public static FieldKitView Active => _active != null && _active._root != null ? _active : null;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void ClearActive() => _active = null;

        /// <summary>The art has the hunger and thirst gauges (a local copy made before ADR 023 has not).</summary>
        public bool HasNeeds => _hungerFill != null && _thirstFill != null;

        /// <summary>Shows the vitals, the weapon (slots and equipped panel) and the compass.</summary>
        public void SetVisible(bool vitals, bool weapon, bool compass)
        {
            SetActive(_vitals, vitals);
            SetActive(_slotsRoot, weapon);
            SetActive(_equipped, weapon);
            SetActive(_bearing, compass);
        }

        /// <summary>
        /// Keeps the art's layout whole on canvases narrower than its 1920 units (the canvas is always 1080 high): the kit
        /// is scaled down to the width, as its own "Expand" scaler would.
        /// </summary>
        public void Fit(Vector2 canvasSize)
        {
            if (canvasSize == _fittedTo)
            {
                return;
            }

            _fittedTo = canvasSize;
            var scale = HudMath.FieldKitScale(canvasSize.x);
            _root.localScale = new Vector3(scale, scale, 1f);
            _root.sizeDelta = canvasSize * (1f / scale - 1f);
        }

        public void SetHealth(int healthCentiHp, int maxCentiHp)
        {
            if (healthCentiHp == _shownHealth && maxCentiHp == _shownMaxHealth)
            {
                return;
            }

            _shownHealth = healthCentiHp;
            _shownMaxHealth = maxCentiHp;
            _healthFill.fillAmount = HudMath.HealthFraction(healthCentiHp, maxCentiHp);
            _healthValue.text = HudText.MagazineCount(HudMath.DisplayHp(healthCentiHp)); // cached
        }

        public void SetStamina(int stamina, int max)
        {
            var permille = max > 0 ? Mathf.Clamp(stamina * 1000 / max, 0, 1000) : 0;
            if (permille == _shownStaminaPermille)
            {
                return;
            }

            _shownStaminaPermille = permille;
            _staminaFill.fillAmount = permille / 1000f;
        }

        /// <summary>
        /// Food and water (per mille, 0 to 1000) and the marks (ADR 023 S7). <paramref name="known"/> false hides them:
        /// nothing shows before the server said something. Does nothing without the art for them (<see cref="HasNeeds"/>).
        /// </summary>
        public void SetNeeds(bool known, int foodPermille, int waterPermille, bool bleeding, bool starving, bool thirsty)
        {
            if (!HasNeeds)
            {
                return;
            }

            if (known != _needsShown)
            {
                _needsShown = known;
                SetActive(_hunger, known);
                SetActive(_thirst, known);
            }

            bleeding &= known;
            if (bleeding != _shownBleeding)
            {
                _shownBleeding = bleeding;
                if (_bleeding != null)
                {
                    SetActive(_bleeding, bleeding);
                }
            }

            if (!known)
            {
                return;
            }

            var food = Mathf.Clamp(foodPermille, 0, 1000);
            if (food != _shownFood)
            {
                _shownFood = food;
                _hungerFill.fillAmount = food / 1000f;
            }

            var water = Mathf.Clamp(waterPermille, 0, 1000);
            if (water != _shownWater)
            {
                _shownWater = water;
                _thirstFill.fillAmount = water / 1000f;
            }

            if (starving != _shownStarving)
            {
                _shownStarving = starving;
                if (_hungerIcon != null)
                {
                    _hungerIcon.color = starving ? NeedEmpty : _hungerColour;
                }
            }

            if (thirsty != _shownThirsty)
            {
                _shownThirsty = thirsty;
                if (_thirstIcon != null)
                {
                    _thirstIcon.color = thirsty ? NeedEmpty : _thirstColour;
                }
            }
        }

        /// <summary>The equipped weapon and the four slots, from the predicted weapon state and loadout.</summary>
        public void SetWeapons(in WeaponState state, in WeaponLoadout loadout)
        {
            var active = state.Slot & 3;
            SetEquipped(state, loadout.Get(active));
            for (var i = 0; i < SlotCount; i++)
            {
                // The loadout holds the holstered magazines; the active one is in the state.
                var content = loadout.Get(i);
                SetSlot(_slots[i], content, i == active ? state.Magazine : content.Magazine);
            }

            if (active != _shownSlot)
            {
                _shownSlot = active;
                for (var i = 0; i < SlotCount; i++)
                {
                    var style = i == active ? _selected : _normal;
                    _slots[i].Plate.color = style.Plate;
                    _slots[i].Recess.color = style.Recess;
                    _slots[i].Key.color = style.Key;
                    SetActive(_slots[i].Selected, i == active);
                }
            }
        }

        private void SetEquipped(in WeaponState state, in WeaponSlotLoadout slot)
        {
            var weapon = slot.HasWeapon ? slot.WeaponIndex : -1; // -1: empty hands (ADR 007)
            var weaponChanged = weapon != _shownWeaponIndex;
            if (weaponChanged)
            {
                _shownWeaponIndex = weapon;
                _name.text = slot.HasWeapon
                    ? (_weaponName?.Invoke(slot.WeaponIndex) ?? slot.Settings.Class.ToString()).ToUpperInvariant()
                    : string.Empty;
                SetIcon(_icon, slot.HasWeapon ? _weaponIcon?.Invoke(slot.WeaponIndex) : null);
            }

            var melee = slot.Settings.IsMelee || !slot.HasWeapon;
            var capacity = slot.Settings.MagazineSize;
            if (weaponChanged || state.Magazine != _shownMagazine || slot.Reserve != _shownReserve || capacity != _shownCapacity ||
                melee != _shownMelee)
            {
                _shownMagazine = state.Magazine;
                _shownReserve = slot.Reserve;
                _shownCapacity = capacity;
                _shownMelee = melee;
                var warning = HudText.MagazineColour(state.Magazine, capacity);
                var low = warning != Color.white;
                _magazine.text = melee ? string.Empty : HudText.MagazineCount(state.Magazine);
                _magazine.color = low ? warning : _textColour;
                _reserve.text = melee ? string.Empty : HudText.ReserveCount(slot.Reserve);
                SetActive(_capacity, !melee && capacity > 0);
                _capacityFill.fillAmount = capacity > 0 ? Mathf.Clamp01(state.Magazine / (float)capacity) : 0f;
                _capacityFill.color = low ? warning : _accent;
            }

            if (!_modeShown || weaponChanged || state.Mode != _shownMode || state.Phase != _shownPhase)
            {
                _modeShown = true;
                _shownMode = state.Mode;
                _shownPhase = state.Phase;
                var phase = HudText.PhaseLabel(state.Phase);
                var busy = phase.Length > 0;
                _hint.text = busy ? phase : slot.HasWeapon ? HudText.ModeLabel(slot.Settings, state.Mode) : string.Empty;
                _hint.color = busy ? _accent : _hintColour;
            }
        }

        private void SetSlot(Slot slot, in WeaponSlotLoadout content, int magazine)
        {
            var index = content.HasWeapon ? content.WeaponIndex : -1;
            if (index != slot.WeaponIndex || content.HasWeapon != slot.Filled)
            {
                slot.WeaponIndex = index;
                slot.Filled = content.HasWeapon;
                slot.Magazine = int.MinValue;
                var icon = content.HasWeapon ? _weaponIcon?.Invoke(index) : null;
                SetIcon(slot.Icon, icon);
                slot.Label.text = content.HasWeapon && icon == null ? HudText.ClassLabel(content.Settings.Class) : string.Empty;
            }

            var shown = content.HasWeapon && !content.Settings.IsMelee ? magazine : -1;
            if (shown != slot.Magazine)
            {
                slot.Magazine = shown;
                slot.Stack.text = shown >= 0 ? HudText.MagazineCount(shown) : string.Empty;
            }
        }

        /// <summary>Turns the compass to the camera's yaw (degrees, 0 = +Z = north, clockwise from above).</summary>
        public void SetHeading(float yawDegrees)
        {
            CompassMath.Split(yawDegrees, out var step, out var offset);
            if (step != _shownHeadingStep)
            {
                _shownHeadingStep = step;
                for (var i = 0; i < _marks.Length; i++)
                {
                    var label = CompassMath.Wrap(step + i - _marks.Length / 2);
                    _marks[i].text = CompassMath.Label(label);
                    _marks[i].fontSize = CompassMath.IsCardinal(label) ? 28 : label % 3 == 0 ? 22 : 20;
                    _marks[i].color = label == 0 ? _accent : _markColour;
                }
            }

            var x = -offset / CompassMath.DegreesPerTick * _tickSpacing;
            if (!(Mathf.Abs(x - _shownStripX) < 0.05f)) // also true while nothing was shown yet (NaN)
            {
                _shownStripX = x;
                _strip.anchoredPosition = new Vector2(x, 0f);
            }
        }

        /// <summary>The injury flash, 0 = off.</summary>
        public void SetInjury(float alpha)
        {
            SetActive(_injury, alpha > 0f);
            if (alpha > 0f)
            {
                _injuryGroup.alpha = alpha;
            }
        }

        /// <summary>
        /// Puts the art's ticks and labels on a strip that scrolls behind a mask of the compass' width, with a few more on
        /// each side so the strip never runs out; the needle and the rail stay. Returns the labels, left to right.
        /// </summary>
        private static Text[] BuildStrip(RectTransform bearing, out RectTransform strip, out float spacing, out Color markColour)
        {
            var shade = (RectTransform)bearing.Find("Shade");
            var window = NewRect("Window", bearing);
            window.anchorMin = shade.anchorMin;
            window.anchorMax = shade.anchorMax;
            window.pivot = shade.pivot;
            window.sizeDelta = shade.sizeDelta;
            window.anchoredPosition = shade.anchoredPosition;
            window.SetSiblingIndex(shade.GetSiblingIndex() + 1);
            var mask = window.gameObject.AddComponent<RectMask2D>();
            mask.softness = new Vector2Int(36, 0);

            strip = NewRect("Strip", window);
            var offset = new Vector2(-shade.anchoredPosition.x, -shade.anchoredPosition.y); // bearing space -> strip space

            // Tick 1-3 are the short ticks between two labels, tick 4 the long one under a label.
            var templates = new RectTransform[CompassMath.TicksPerMark + 1];
            var tickY = new float[templates.Length];
            for (var i = 0; i < templates.Length; i++)
            {
                templates[i] = (RectTransform)bearing.Find("Tick " + i);
                tickY[i] = templates[i].anchoredPosition.y + offset.y;
            }

            spacing = templates[1].anchoredPosition.x - templates[0].anchoredPosition.x;
            var tickColour = templates[CompassMath.TicksPerMark].TryGetComponent<Graphic>(out var tickGraphic)
                ? tickGraphic.color
                : Color.white;
            var markTemplate = bearing.Find("Mark " + CompassMath.TicksPerMark).GetComponent<Text>();
            markColour = markTemplate.color;

            const int ticks = CompassMath.TicksPerSide;
            for (var i = -ticks; i <= ticks; i++)
            {
                var phase = Mathf.Abs(i) % CompassMath.TicksPerMark;
                var template = phase == 0 ? CompassMath.TicksPerMark : phase;
                var tick = (RectTransform)bearing.Find("Tick " + i);
                if (tick == null)
                {
                    tick = Object.Instantiate(templates[template], strip, false);
                    tick.name = "Tick " + i;
                }

                tick.SetParent(strip, false);
                tick.anchoredPosition = new Vector2(i * spacing, tickY[template]);
                if (tick.TryGetComponent<Graphic>(out var graphic))
                {
                    graphic.color = tickColour; // the art highlights its centre tick; here the needle marks the centre
                }
            }

            const int perSide = ticks / CompassMath.TicksPerMark;
            var marks = new Text[perSide * 2 + 1];
            var markY = markTemplate.rectTransform.anchoredPosition.y + offset.y;
            for (var i = 0; i < marks.Length; i++)
            {
                var tick = (i - perSide) * CompassMath.TicksPerMark;
                var existing = bearing.Find("Mark " + tick);
                marks[i] = existing != null && existing.TryGetComponent<Text>(out var text) ? text : Copy(markTemplate, "Mark " + tick, strip);
                marks[i].rectTransform.SetParent(strip, false);
                marks[i].rectTransform.anchoredPosition = new Vector2(tick * spacing, markY);
                marks[i].text = string.Empty;
            }

            return marks;
        }

        // ---- helpers ----

        private static T Part<T>(Transform parent, string name) where T : Component
        {
            var child = parent.Find(name);
            return child != null ? child.GetComponent<T>() : null;
        }

        private static Text Copy(Text source, string name, RectTransform parent)
        {
            var copy = Object.Instantiate(source, parent, false);
            copy.name = name;
            return copy;
        }

        private static RectTransform NewRect(string name, Transform parent)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = Vector2.zero;
            rect.anchoredPosition = Vector2.zero;
            return rect;
        }

        private static void SetY(Transform t, float y)
        {
            var rect = (RectTransform)t;
            rect.anchoredPosition = new Vector2(rect.anchoredPosition.x, y);
        }

        private static void SetIcon(Image image, Sprite sprite)
        {
            image.sprite = sprite;
            image.enabled = sprite != null;
        }

        private static void SetActive(GameObject go, bool active)
        {
            if (go.activeSelf != active)
            {
                go.SetActive(active);
            }
        }

        private static void RemoveOthers(Transform parent, string[] kept)
        {
            if (parent == null)
            {
                return;
            }

            for (var i = parent.childCount - 1; i >= 0; i--)
            {
                var child = parent.GetChild(i);
                if (Array.IndexOf(kept, child.name) < 0)
                {
                    Object.DestroyImmediate(child.gameObject);
                }
            }
        }

        private static void RemoveAll<T>(GameObject root) where T : Component
        {
            foreach (var component in root.GetComponentsInChildren<T>(true))
            {
                Object.DestroyImmediate(component);
            }
        }
    }
}
