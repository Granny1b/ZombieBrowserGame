using Game.Core;
using Game.Inventory;
using Game.Net;
using Game.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using static Game.UI.HudBuilder;

namespace Game.Survival.UI
{
    /// <summary>
    /// Food, water, bleeding, the use bar and the quick keys on the HUD (ADR 023 S7, D13). Reads only
    /// <see cref="ClientSurvival"/> and <see cref="ClientInventory"/>. With the Field Kit look its own art shows food, water
    /// and bleeding (<see cref="FieldKitView.SetNeeds"/>); otherwise this part draws plain bars. The use bar and the keys are
    /// drawn in both looks. Keys 5 to 8 ask the server to use the first stack of their kind in the backpack; the server's
    /// refusals are shown by the loot prompt, which hears every answer. Nothing is allocated per frame: texts are cached
    /// and changed only when their value changes.
    /// </summary>
    public sealed class SurvivalHud : IHudPart
    {
        private const float NoticeSeconds = 2.5f;
        private const float CellWidth = 76f;
        private const float CellGap = 8f;
        private const float BarWidth = 320f; // the mission bar's

        /// <summary>The use bar's height on the HUD: under the mission bar (-250) and its prompt (-222), which can show too.</summary>
        internal const float UseBarY = -306f;

        /// <summary>With the inventory open the bar goes this far under its board and notice line: half the bar, a gap, its words.</summary>
        internal const float UnderInventory = 42f;

        /// <summary>The lowest the bar goes: its bottom stays on the 1080-unit canvas.</summary>
        internal const float LowestUseBarY = -528f;

        private static readonly Color Back = new Color(0f, 0f, 0f, 0.55f);
        private static readonly Color FoodColour = new Color(1f, 0.741f, 0.349f, 0.95f);
        private static readonly Color WaterColour = new Color(0.498f, 0.867f, 0.831f, 0.95f);
        private static readonly Color Empty = new Color(0.95f, 0.25f, 0.2f, 0.95f);
        private static readonly Color BleedColour = new Color(0.55f, 0.04f, 0.04f, 0.9f);
        private static readonly Color UseColour = new Color(1f, 0.78f, 0.3f, 1f);
        private static readonly Color Bright = new Color(1f, 1f, 1f, 0.95f);
        private static readonly Color Faded = new Color(1f, 1f, 1f, 0.35f);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register() => HudParts.Register(() => new SurvivalHud(ClientInventory.Local));

        private readonly ClientInventory _inventory;
        private readonly UseTimer _use = new UseTimer();
        private readonly int[] _counts = new int[QuickUse.Keys];
        private readonly int[] _shownCounts = { -1, -1, -1, -1 };

        // Needs, plain look
        private RectTransform _needs;
        private RectTransform _foodFill, _waterFill;
        private Image _foodImage, _waterImage;
        private GameObject _bleeding;
        private bool _needsShown;
        private int _shownFood = -1, _shownWater = -1;
        private bool _shownBleeding, _shownStarving, _shownThirsty;
        private int _needsPlace = -1; // 0 plain look, else the canvas width beside a kit without the art
        private RectTransform _waterBack;

        // Use bar
        private GameObject _useBar;
        private RectTransform _useFill;
        private Text _useText;
        private RectTransform _useBarRect;
        private float _useBarY = UseBarY;
        private float _shownProgress = -1f;
        private GameAudio.Voice _voice;

        // Quick keys
        private RectTransform _keys;
        private readonly Text[] _countTexts = new Text[QuickUse.Keys];
        private readonly Text[] _wordTexts = new Text[QuickUse.Keys];
        private readonly Image[] _icons = new Image[QuickUse.Keys];
        private readonly Image[] _cells = new Image[QuickUse.Keys];
        private Text _notice;
        private float _noticeUntil;
        private bool _keysShown;
        private int _keysPlace = -1;

        // Content
        private System.Func<string, Sprite> _iconOf;
        private ItemContent _content;
        private QuickKind[] _kinds;
        private UseLines _lines;
        private int _countedVersion = int.MinValue;
        private float _nextContentLook;

        public SurvivalHud(ClientInventory inventory) => _inventory = inventory;

        public void Build(HudContext context)
        {
            _iconOf = context.Icon;
            BuildNeeds(context.Under, context.Font);
            BuildUseBar(context.Over, context.Font); // over the inventory screen (D13)
            BuildKeys(context.Under, context.Font);
            SurvivalWordsWarm();
        }

        public void Update(in HudFrame frame)
        {
            var alive = frame.IsAlive;
            var status = ClientSurvival.Status;
            var known = ClientSurvival.HasStatus && alive;
            var kit = FieldKitView.Active;
            FindContent(frame.Now);

            // Needs: the kit's art when it has it, else the plain bars.
            var kitNeeds = kit != null && kit.HasNeeds;
            if (kitNeeds)
            {
                kit.SetNeeds(known, status.Food, status.Water, status.IsBleeding, status.IsStarving, status.IsThirsty);
            }

            ShowNeeds(known && !kitNeeds, kit != null, status);

            // The use: bar, words and sound.
            var change = UseChange.None;
            if (known)
            {
                var clock = NetServices.Clock;
                change = _use.Follow(status, clock != null, clock != null ? clock.Tick.Value : 0u, frame.Now);
            }
            else if (_use.IsRunning)
            {
                _use.Reset(); // dead or gone: whatever ran is over
                change = UseChange.Cancelled;
            }

            OnUse(change);
            ShowUse(known && _use.IsRunning, frame.Now);

            // Quick keys.
            var keys = alive && _kinds != null;
            ShowKeys(keys, kit != null);
            if (keys)
            {
                Recount();
                if (frame.KeysAreFree)
                {
                    ReadKeys(frame.Now);
                }
            }

            if (_notice.enabled && frame.Now >= _noticeUntil)
            {
                _notice.enabled = false;
            }
        }

        public void Dispose()
        {
            _voice.Stop();
            _use.Reset();
        }

        // ------------------------------------------------------------------ needs

        private void BuildNeeds(RectTransform parent, Font font)
        {
            // Above the plain health bar (bottom-left, 28 high from the edge, 40 tall), below the chat lines (220).
            _needs = Rect("SurvivalNeeds", parent, Vector2.zero, Vector2.zero, new Vector2(28f, 76f), new Vector2(360f, 44f));
            _foodFill = Bar("Food", new Vector2(0f, 0f), FoodColour, SurvivalWords.Food, out _foodImage);
            _waterFill = Bar("Water", new Vector2(184f, 0f), WaterColour, SurvivalWords.Water, out _waterImage);
            _waterBack = (RectTransform)_waterFill.parent;
            var bleeding = Img("Bleeding", _needs, BleedColour).rectTransform;
            bleeding.anchorMin = bleeding.anchorMax = bleeding.pivot = Vector2.zero;
            bleeding.anchoredPosition = new Vector2(0f, 22f);
            bleeding.sizeDelta = new Vector2(150f, 22f);
            var word = Label("Word", bleeding, 15, TextAnchor.MiddleCenter, Color.white, font);
            Stretch(word.rectTransform, 0f);
            word.text = SurvivalWords.Bleeding;
            _bleeding = bleeding.gameObject;
            _bleeding.SetActive(false);
            _needs.gameObject.SetActive(false);

            RectTransform Bar(string name, Vector2 at, Color colour, string text, out Image fillImage)
            {
                var back = Img(name, _needs, Back).rectTransform;
                back.anchorMin = back.anchorMax = back.pivot = Vector2.zero;
                back.anchoredPosition = at;
                back.sizeDelta = new Vector2(176f, 16f);
                fillImage = Img("Fill", back, colour);
                var fill = fillImage.rectTransform;
                fill.anchorMin = Vector2.zero;
                fill.anchorMax = Vector2.one;
                fill.offsetMin = new Vector2(2f, 2f);
                fill.offsetMax = new Vector2(-2f, -2f);
                var label = Label("Word", back, 11, TextAnchor.MiddleLeft, new Color(0f, 0f, 0f, 0.8f), font);
                Stretch(label.rectTransform, 0f);
                label.rectTransform.offsetMin = new Vector2(6f, 0f);
                label.text = text;
                return fill;
            }
        }

        private void ShowNeeds(bool shown, bool kitLook, in SurvivalStatus status)
        {
            if (shown != _needsShown)
            {
                _needsShown = shown;
                _needs.gameObject.SetActive(shown);
            }

            if (!shown)
            {
                return;
            }

            // A Field Kit copy made before ADR 023 has no gauges: the plain bars then stand on top of each other between the
            // kit's vitals and its weapon slots, which shrink with the kit below 1920 units.
            var width = ((RectTransform)_needs.parent).rect.width;
            var place = kitLook ? Mathf.Max(1, Mathf.RoundToInt(width)) : 0;
            if (place != _needsPlace)
            {
                _needsPlace = place;
                var scale = Mathf.Min(1f, width / 1920f);
                _needs.anchoredPosition = kitLook ? new Vector2(480f * scale, 28f) : new Vector2(28f, 76f);
                _waterBack.anchoredPosition = kitLook ? new Vector2(0f, 18f) : new Vector2(184f, 0f);
                _bleeding.GetComponent<RectTransform>().anchoredPosition = kitLook ? new Vector2(0f, 36f) : new Vector2(0f, 22f);
            }

            Fill(_foodFill, status.Food, ref _shownFood);
            Fill(_waterFill, status.Water, ref _shownWater);
            if (status.IsStarving != _shownStarving)
            {
                _shownStarving = status.IsStarving;
                _foodImage.color = _shownStarving ? Empty : FoodColour;
            }

            if (status.IsThirsty != _shownThirsty)
            {
                _shownThirsty = status.IsThirsty;
                _waterImage.color = _shownThirsty ? Empty : WaterColour;
            }

            if (status.IsBleeding != _shownBleeding)
            {
                _shownBleeding = status.IsBleeding;
                _bleeding.SetActive(_shownBleeding);
            }

            static void Fill(RectTransform fill, int permille, ref int shown)
            {
                permille = Mathf.Clamp(permille, 0, 1000);
                if (permille != shown)
                {
                    shown = permille;
                    fill.anchorMax = new Vector2(permille / 1000f, 1f);
                }
            }
        }

        // ------------------------------------------------------------------ use bar

        private void BuildUseBar(RectTransform parent, Font font)
        {
            var bar = Rect("UseBar", parent, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, UseBarY), new Vector2(BarWidth, 12f));
            bar.gameObject.AddComponent<Image>().color = Back;
            _useFill = Img("Fill", bar, UseColour).rectTransform;
            _useFill.anchorMin = Vector2.zero;
            _useFill.anchorMax = new Vector2(0f, 1f);
            _useFill.offsetMin = new Vector2(2f, 2f);
            _useFill.offsetMax = new Vector2(-2f, -2f);
            _useText = Label("Words", bar, 20, TextAnchor.LowerCenter, Color.white, font);
            var words = _useText.rectTransform;
            words.anchorMin = new Vector2(0.5f, 1f);
            words.anchorMax = new Vector2(0.5f, 1f);
            words.pivot = new Vector2(0.5f, 0f);
            words.anchoredPosition = new Vector2(0f, 4f);
            words.sizeDelta = new Vector2(600f, 28f);
            _useBar = bar.gameObject;
            _useBar.SetActive(false);
            _useBarRect = bar;
        }

        private void OnUse(UseChange change)
        {
            switch (change)
            {
                case UseChange.Started:
                    _voice.Stop();
                    var kind = KindOf(_use.Item);
                    var sound = SurvivalSounds.Of(kind);
                    _voice = sound != null ? GameAudio.PlayOwn(sound) : default;
                    _useText.text = _lines != null ? _lines.Of(_use.Item) : SurvivalWords.Doing(kind);
                    _shownProgress = -1f;
                    break;
                case UseChange.Cancelled:
                    _voice.Stop();
                    _voice = default;
                    break;
                case UseChange.Finished:
                    _voice = default; // the sound ends by itself
                    break;
            }
        }

        private void ShowUse(bool shown, float now)
        {
            if (_useBar.activeSelf != shown)
            {
                _useBar.SetActive(shown);
            }

            if (!shown)
            {
                return;
            }

            // Under the inventory while it is open: a right-click there starts a use too, and its refusals are said there.
            var inventory = InventoryLowest();
            var y = float.IsNaN(inventory) ? UseBarY : Mathf.Max(LowestUseBarY, Mathf.Min(UseBarY, inventory - UnderInventory));
            if (y != _useBarY)
            {
                _useBarY = y;
                _useBarRect.anchoredPosition = new Vector2(0f, y);
            }

            var progress = _use.Progress(now);
            if (!Mathf.Approximately(progress, _shownProgress))
            {
                _shownProgress = progress;
                _useFill.anchorMax = new Vector2(progress, 1f);
            }
        }

        // ------------------------------------------------------------------ quick keys

        private void BuildKeys(RectTransform parent, Font font)
        {
            var width = QuickUse.Keys * CellWidth + (QuickUse.Keys - 1) * CellGap;
            _keys = Rect("QuickKeys", parent, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 40f), new Vector2(width, 56f));
            for (var i = 0; i < QuickUse.Keys; i++)
            {
                var cell = Img("Key" + SurvivalWords.KeyNames[i], _keys, Back);
                var rect = cell.rectTransform;
                rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.zero;
                rect.anchoredPosition = new Vector2(i * (CellWidth + CellGap), 0f);
                rect.sizeDelta = new Vector2(CellWidth, 56f);
                _cells[i] = cell;

                var icon = Img("Icon", rect, Color.white);
                Stretch(icon.rectTransform, 8f);
                icon.preserveAspect = true;
                icon.enabled = false;
                _icons[i] = icon;

                var word = Label("Word", rect, 11, TextAnchor.MiddleCenter, Bright, font);
                Stretch(word.rectTransform, 2f);
                word.text = SurvivalWords.ShortNames[i];
                _wordTexts[i] = word;

                var key = Label("Key", rect, 14, TextAnchor.UpperLeft, UseColour, font);
                Stretch(key.rectTransform, 4f);
                key.text = SurvivalWords.KeyNames[i];

                var count = Label("Count", rect, 16, TextAnchor.LowerRight, Bright, font);
                Stretch(count.rectTransform, 4f);
                _countTexts[i] = count;
            }

            _notice = Label("Notice", _keys, 18, TextAnchor.LowerCenter, Color.white, font);
            var notice = _notice.rectTransform;
            notice.anchorMin = new Vector2(0.5f, 1f);
            notice.anchorMax = new Vector2(0.5f, 1f);
            notice.pivot = new Vector2(0.5f, 0f);
            notice.anchoredPosition = new Vector2(0f, 6f);
            notice.sizeDelta = new Vector2(600f, 26f);
            _notice.enabled = false;
            _keys.gameObject.SetActive(false);
        }

        private void ShowKeys(bool shown, bool kitLook)
        {
            if (shown != _keysShown)
            {
                _keysShown = shown;
                _keys.gameObject.SetActive(shown);
            }

            // The kit's weapon slots stand at the bottom centre (up to about 146): the keys go above them.
            var place = kitLook ? 1 : 0;
            if (shown && place != _keysPlace)
            {
                _keysPlace = place;
                _keys.anchoredPosition = new Vector2(0f, kitLook ? 160f : 40f);
            }
        }

        private void Recount()
        {
            if (_inventory.Version == _countedVersion)
            {
                return;
            }

            _countedVersion = _inventory.Version;
            QuickUse.Count(_inventory.Backpack, _kinds, _counts);
            for (var i = 0; i < QuickUse.Keys; i++)
            {
                var count = Mathf.Min(_counts[i], HudText.CachedCounts - 1);
                if (count == _shownCounts[i])
                {
                    continue;
                }

                _shownCounts[i] = count;
                _countTexts[i].text = HudText.MagazineCount(count);
                var colour = count > 0 ? Bright : Faded;
                _countTexts[i].color = colour;
                _wordTexts[i].color = colour;
                _icons[i].color = count > 0 ? Color.white : Faded;
            }
        }

        private void ReadKeys(float now)
        {
            var keyboard = Keyboard.current;
            if (keyboard == null || keyboard.ctrlKey.isPressed || keyboard.altKey.isPressed)
            {
                return; // Ctrl + a digit belongs to the browser
            }

            if (keyboard.digit5Key.wasPressedThisFrame) Press(QuickKind.Bandage, now);
            if (keyboard.digit6Key.wasPressedThisFrame) Press(QuickKind.Medkit, now);
            if (keyboard.digit7Key.wasPressedThisFrame) Press(QuickKind.Food, now);
            if (keyboard.digit8Key.wasPressedThisFrame) Press(QuickKind.Drink, now);
        }

        /// <summary>Asks for one use of the first stack of that kind. Whatever the server says, the loot prompt shows.</summary>
        internal bool Press(QuickKind kind, float now)
        {
            var slot = QuickUse.FirstStack(_inventory.Backpack, _kinds, kind);
            if (slot < 0)
            {
                Tell(SurvivalWords.NoneLeft[(int)kind], now);
                return false;
            }

            // False: no connection, or this stack has a request on its way already. Nothing to say either way.
            return InventoryActions.Use(_inventory.Backpack[slot]).Send(_inventory);
        }

        private void Tell(string words, float now)
        {
            _notice.text = words;
            _notice.enabled = true;
            _noticeUntil = now + NoticeSeconds;
        }

        // ------------------------------------------------------------------ content

        /// <summary>The items' kinds and pictures, again when the content changed. Looked for at most once a second.</summary>
        private void FindContent(float now)
        {
            if (FixedContent || now < _nextContentLook)
            {
                return;
            }

            _nextContentLook = now + 1f;
            var content = ItemContent.Active;
            if (content == null || ReferenceEquals(content, _content))
            {
                return;
            }

            _content = content;
            var kinds = QuickUse.KindsOf(content.Catalog);
            Adopt(kinds, new UseLines(content, kinds));
            for (var k = 0; k < QuickUse.Keys; k++)
            {
                var sprite = PictureOf((QuickKind)k);
                _icons[k].sprite = sprite;
                _icons[k].enabled = sprite != null;
                _wordTexts[k].enabled = sprite == null;
            }
        }

        /// <summary>The lowest point of the open inventory screen, NaN when it is closed. Tests say it themselves.</summary>
        internal System.Func<float> InventoryLowest { get; set; } =
            () => GameScreens.Current is InventoryScreen screen ? screen.Lowest : float.NaN;

        /// <summary>Tests give the items' kinds themselves; then the part does not look for the content.</summary>
        internal bool FixedContent { get; set; }

        /// <summary>The kinds of the items by catalog index, and the use bar's lines (null: the words without the name).</summary>
        internal void Adopt(QuickKind[] kinds, UseLines lines)
        {
            _kinds = kinds;
            _lines = lines;
            _countedVersion = int.MinValue;
        }

        /// <summary>For tests: what the keys and the use bar show.</summary>
        internal string NoticeText => _notice.enabled ? _notice.text : string.Empty;

        internal string CountText(QuickKind kind) => _countTexts[(int)kind].text;

        internal string UseText => _useBar.activeSelf ? _useText.text : string.Empty;

        internal float UseShown => _useBar.activeSelf ? _useFill.anchorMax.x : -1f;

        internal RectTransform UseBar => _useBarRect;

        internal bool NeedsShown => _needs.gameObject.activeSelf;

        internal float FoodShown => _foodFill.anchorMax.x;

        internal bool BleedingShown => _needsShown && _bleeding.activeSelf;

        internal bool KeysShown => _keys.gameObject.activeSelf;

        private Sprite PictureOf(QuickKind kind)
        {
            for (var i = 0; _iconOf != null && i < _kinds.Length; i++)
            {
                var definition = _kinds[i] == kind ? _content.Definition(i) : null;
                if (definition != null && !string.IsNullOrEmpty(definition.IconId))
                {
                    var sprite = _iconOf(definition.IconId);
                    if (sprite != null)
                    {
                        return sprite;
                    }
                }
            }

            return null;
        }

        private QuickKind KindOf(int item) => _kinds != null && item >= 0 && item < _kinds.Length ? _kinds[item] : QuickKind.None;

        private static void SurvivalWordsWarm() => HudText.WarmCounts(); // the counts' strings, before the first frame
    }
}
