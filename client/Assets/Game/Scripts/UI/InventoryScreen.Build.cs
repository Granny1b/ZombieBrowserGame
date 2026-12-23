using Game.Inventory;
using UnityEngine;
using UnityEngine.UI;
using static Game.UI.HudBuilder;

namespace Game.UI
{
    /// <summary>The parts of the inventory screen, built in code once.</summary>
    public sealed partial class InventoryScreen
    {
        /// <summary>The largest body: everything worn and a full large backpack. A test checks it.</summary>
        internal const int LeftCells = 42;

        /// <summary>8 slots without a backpack and 24 more with the largest; a test checks that every item content fits.</summary>
        internal const int PackCells = 36;

        private const int LeftColumns = 6;
        private const float LeftCell = 72f;
        private const int PackColumns = 6;
        private const int Rows = 6;
        private const float Cell = 86f;
        private const float Gap = 6f;
        private const float CellStep = Cell + Gap;
        private const float Pad = 16f;
        private const float Head = 46f;
        private const float Foot = 44f;
        private const float SmallWorn = 118f;
        private const float WeaponHigh = 96f;
        private const float PartCell = (WornWidth - 4f * Gap) / WeaponParts.Places;
        private const float PartsHead = 24f;
        private const float WornWidth = 3f * SmallWorn + 2f * Gap;
        private const float BoardY = 20f;
        private const float BoardHeight = Head + Rows * CellStep - Gap + 2f * Pad + Foot;
        private const float NoticeBelow = 30f;
        private const float NoticeHeight = 40f;

        /// <summary>
        /// The lowest point the screen draws on (the board and the notice line under it) at its usual size, from the centre of
        /// the HUD's 1080-unit canvas. A HUD part that must stay readable while the screen is open goes below
        /// <see cref="Lowest"/>, on the layer over it.
        /// </summary>
        public const float LowestY = BoardY - BoardHeight / 2f - NoticeBelow - NoticeHeight / 2f;

        /// <summary><see cref="LowestY"/> at the size the board has now: it grows in a low window and shrinks in a narrow one.</summary>
        public float Lowest => BoardY - (BoardY - LowestY) * _fit;

        private static readonly Color Backdrop = new Color(0.02f, 0.03f, 0.03f, 0.62f);
        private static readonly Color Panel = new Color(0.07f, 0.08f, 0.08f, 0.9f);
        private static readonly Color Plain = new Color(1f, 1f, 1f, 0.07f);
        private static readonly Color ChosenBack = new Color(1f, 0.75f, 0.35f, 0.14f);
        private static readonly Color Hover = new Color(1f, 1f, 1f, 0.2f);
        private static readonly Color Button = new Color(1f, 1f, 1f, 0.14f);
        private static readonly Color ButtonHover = new Color(1f, 1f, 1f, 0.3f);
        private static readonly Color Good = new Color(0.35f, 0.9f, 0.4f, 0.28f);
        private static readonly Color Bad = new Color(0.95f, 0.25f, 0.2f, 0.28f);
        private static readonly Color Quiet = new Color(0.72f, 0.75f, 0.73f, 1f);
        private static readonly Color Amber = new Color(1f, 0.75f, 0.35f, 1f);
        private static readonly Color Red = new Color(0.95f, 0.3f, 0.22f, 1f);

        /// <summary>One per <see cref="EquipSlot"/>: the key of a weapon slot, or what is worn there.</summary>
        private static readonly string[] WornNames = { "1", "2", "3", "4", "Vest", "Helmet", "Backpack" };

        private readonly Font _font;
        private readonly RectTransform _canvas;

        private RectTransform _root;
        private CanvasGroup _group;
        private RectTransform _board;
        private RectTransform _leftPanel;
        private RectTransform _packPanel;
        private RectTransform _wornPanel;
        private RectTransform _takeAllButton;
        private Image _takeAllBack;
        private RectTransform _pageButtons;
        private Image _backBack;
        private Image _nextBack;
        private Text _leftTitle;
        private Text _leftMore;
        private Text _packTitle;
        private Text _weight;
        private Image _weightFill;
        private RectTransform _ghost;
        private Image _ghostIcon;
        private Text _ghostText;
        private RectTransform _tip;
        private Text _tipName;
        private Text _tipText;
        private Text _notice;
        private Text _partsTitle;

        /// <summary>One square of the screen, and what it showed last.</summary>
        internal sealed class Slot
        {
            public ItemSpot Spot;
            public RectTransform Root;
            public Image Back;
            public Image Stripe;
            public Image Icon;
            public Text Name;
            public Text Count;
            public Text Label;
            public ItemView Item;

            /// <summary>A body or crate on the ground, to be opened.</summary>
            public uint Container;

            /// <summary>The stash: why nothing can be done with it.</summary>
            public StashLock Lock;

            public StashLock DrawnLock;

            /// <summary>A place for a part: how many in the backpack would go there.</summary>
            public int InPack;

            public int DrawnInPack;
            public int Version = -1;
            public float PopAt = -1f;

            public bool IsEmpty => Item.IsEmpty && Container == 0u;
            public uint Handle => Item.IsEmpty ? Container : Item.Handle;
        }

        private void Build()
        {
            _root = Rect("Inventory", _canvas, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            Stretch(_root, 0f);
            _group = _root.gameObject.AddComponent<CanvasGroup>();
            _group.interactable = _group.blocksRaycasts = false;
            Stretch(Img("Shade", _root, Backdrop).rectTransform, 0f);

            const float left = LeftColumns * (LeftCell + Gap) - Gap + 2f * Pad;
            const float worn = WornWidth + 2f * Pad;
            const float pack = PackColumns * CellStep - Gap + 2f * Pad;
            const float height = BoardHeight;
            _board = Rect("Board", _root, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, BoardY),
                new Vector2(left + worn + pack + 2f * Pad, height));
            BuildLeft(left, height);
            BuildWorn(left + Pad, worn, height);
            BuildPack(left + worn + 2f * Pad, pack, height);
            BuildParts();

            _notice = Label("Notice", _board, 24, TextAnchor.MiddleCenter, Amber, _font);
            _notice.rectTransform.anchorMin = Vector2.zero;
            _notice.rectTransform.anchorMax = new Vector2(1f, 0f);
            _notice.rectTransform.sizeDelta = new Vector2(0f, NoticeHeight);
            _notice.rectTransform.anchoredPosition = new Vector2(0f, -NoticeBelow);

            _ghost = Rect("Dragged", _root, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(110f, 110f));
            _ghostIcon = Img("Icon", _ghost, Color.white);
            Stretch(_ghostIcon.rectTransform, 0f);
            _ghostIcon.preserveAspect = true;
            _ghostText = Label("Name", _ghost, 18, TextAnchor.MiddleCenter, Color.white, _font);
            Stretch(_ghostText.rectTransform, 0f);
            _ghost.gameObject.SetActive(false);

            _tip = Img("Tip", _root, new Color(0.03f, 0.04f, 0.04f, 0.96f)).rectTransform;
            _tip.pivot = new Vector2(0f, 1f);
            _tip.sizeDelta = new Vector2(330f, 142f);
            _tipName = Label("Name", _tip, 21, TextAnchor.UpperLeft, Color.white, _font);
            Stretch(_tipName.rectTransform, 12f);
            _tipText = Label("Text", _tip, 17, TextAnchor.UpperLeft, Quiet, _font);
            Stretch(_tipText.rectTransform, 12f);
            _tipText.rectTransform.offsetMax = new Vector2(-12f, -42f);
            _tipText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _tip.gameObject.SetActive(false);
            _root.gameObject.SetActive(false);
        }

        private void BuildLeft(float width, float height)
        {
            _leftPanel = PanelAt("Left", 0f, width, height, out _leftTitle);
            for (var i = 0; i < LeftCells; i++)
            {
                AddSlot(_leftPanel, new ItemSpot(ItemArea.Ground), Grid(i, LeftColumns, LeftCell), new Vector2(LeftCell, LeftCell), null);
            }

            _leftMore = FootText(_leftPanel, TextAnchor.MiddleLeft);
            _takeAllBack = Img("TakeAll", _leftPanel, Button);
            _takeAllButton = _takeAllBack.rectTransform;
            _takeAllButton.anchorMin = _takeAllButton.anchorMax = _takeAllButton.pivot = new Vector2(1f, 0f);
            _takeAllButton.anchoredPosition = new Vector2(-Pad, 12f);
            _takeAllButton.sizeDelta = new Vector2(150f, 34f);
            var text = Label("Text", _takeAllButton, 18, TextAnchor.MiddleCenter, Color.white, _font);
            Stretch(text.rectTransform, 0f);
            text.text = "Take all  [F]";

            _pageButtons = Rect("Pages", _leftPanel, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-Pad, 12f), new Vector2(150f, 34f));
            _backBack = PageButton("Back", 0f, "<");
            _nextBack = PageButton("Next", 78f, ">");
            _pageButtons.gameObject.SetActive(false);
        }

        private Image PageButton(string name, float x, string sign)
        {
            var back = Img(name, _pageButtons, Button);
            TopLeft(back.rectTransform, new Vector2(x, 0f), new Vector2(72f, 34f));
            var text = Label("Text", back.transform, 20, TextAnchor.MiddleCenter, Color.white, _font);
            Stretch(text.rectTransform, 0f);
            text.text = sign;
            return back;
        }

        private void BuildWorn(float x, float width, float height)
        {
            var panel = PanelAt("Worn", x, width, height, out var title);
            title.text = "WORN";
            var wide = new Vector2(WornWidth, WeaponHigh);
            var half = new Vector2((WornWidth - Gap) * 0.5f, WeaponHigh);
            var small = new Vector2(SmallWorn, WeaponHigh);
            _wornPanel = panel;
            const float row = WeaponHigh + Gap;
            Worn(panel, EquipSlot.Primary, 0f, 0f, wide);
            Worn(panel, EquipSlot.Secondary, 0f, row, wide);
            Worn(panel, EquipSlot.Sidearm, 0f, 2f * row, half);
            Worn(panel, EquipSlot.Melee, half.x + Gap, 2f * row, half);
            Worn(panel, EquipSlot.Helmet, 0f, 3f * row, small);
            Worn(panel, EquipSlot.Armor, SmallWorn + Gap, 3f * row, small);
            Worn(panel, EquipSlot.Backpack, 2f * (SmallWorn + Gap), 3f * row, small);
            var keys = Label("Keys", panel, 17, TextAnchor.LowerLeft, Quiet, _font);
            Stretch(keys.rectTransform, Pad);
            keys.text = "Drag: move, fit parts      Shift + drag: half\nRight-click: take, wear, put away\nG: drop      1-4: to a weapon slot\nTab: close";
        }

        /// <summary>The places for parts of the chosen weapon, under what is worn (ADR 034; after the artist's HUD_Attachments).</summary>
        private void BuildParts()
        {
            const float down = 4f * (WeaponHigh + Gap);
            _partsTitle = Label("Parts", _wornPanel, 16, TextAnchor.MiddleLeft, Quiet, _font);
            TopLeft(_partsTitle.rectTransform, new Vector2(Pad, -Head - Pad - down), new Vector2(WornWidth, PartsHead));
            for (var place = 0; place < WeaponParts.Places; place++)
            {
                AddSlot(_wornPanel, new ItemSpot(ItemArea.Parts, place),
                    new Vector2(Pad + place * (PartCell + Gap), -Head - Pad - down - PartsHead), new Vector2(PartCell, PartCell),
                    InventoryActions.PlaceNames[place]);
                var label = _slots[_slots.Count - 1].Label;
                label.fontSize = 13;
                label.alignment = TextAnchor.UpperCenter;
            }
        }

        private void BuildPack(float x, float width, float height)
        {
            _packPanel = PanelAt("Pack", x, width, height, out _packTitle);
            for (var i = 0; i < PackCells; i++)
            {
                AddSlot(_packPanel, new ItemSpot(ItemArea.Backpack, i), Grid(i, PackColumns, Cell), new Vector2(Cell, Cell), null);
            }

            _weight = FootText(_packPanel, TextAnchor.MiddleRight);
            var bar = Img("WeightBar", _packPanel, Plain).rectTransform;
            bar.anchorMin = bar.anchorMax = bar.pivot = Vector2.zero;
            bar.anchoredPosition = new Vector2(Pad, 24f);
            bar.sizeDelta = new Vector2(width - 2f * Pad - 170f, 10f);
            _weightFill = Img("Fill", bar, Quiet);
            Stretch(_weightFill.rectTransform, 0f);
        }

        private static Vector2 Grid(int cell, int columns, float size) =>
            new Vector2(Pad + cell % columns * (size + Gap), -Head - Pad - cell / columns * (size + Gap));

        private RectTransform PanelAt(string name, float x, float width, float height, out Text title)
        {
            var rect = Img(name, _board, Panel).rectTransform;
            TopLeft(rect, new Vector2(x, 0f), new Vector2(width, height));
            title = Label("Title", rect, 20, TextAnchor.MiddleLeft, Color.white, _font);
            title.fontStyle = FontStyle.Bold;
            TopLeft(title.rectTransform, new Vector2(Pad, -8f), new Vector2(width - 2f * Pad, Head));
            return rect;
        }

        private Text FootText(RectTransform panel, TextAnchor alignment)
        {
            var text = Label("Foot", panel, 18, alignment, Quiet, _font);
            text.rectTransform.anchorMin = Vector2.zero;
            text.rectTransform.anchorMax = new Vector2(1f, 0f);
            text.rectTransform.offsetMin = new Vector2(Pad, 12f);
            text.rectTransform.offsetMax = new Vector2(-Pad, 46f);
            return text;
        }

        private void Worn(RectTransform panel, EquipSlot slot, float x, float down, Vector2 size) =>
            AddSlot(panel, new ItemSpot(ItemArea.Equipment, (int)slot), new Vector2(Pad + x, -Head - Pad - down), size, WornNames[(int)slot]);

        private void AddSlot(RectTransform parent, ItemSpot spot, Vector2 position, Vector2 size, string label)
        {
            var back = Img("Slot", parent, Plain);
            TopLeft(back.rectTransform, position, size);
            var slot = new Slot { Spot = spot, Root = back.rectTransform, Back = back, Icon = Img("Icon", back.transform, Color.white) };
            Stretch(slot.Icon.rectTransform, 8f);
            slot.Icon.preserveAspect = true;
            slot.Icon.enabled = false;
            slot.Stripe = Img("Stripe", back.transform, Color.white);
            slot.Stripe.rectTransform.anchorMin = Vector2.zero;
            slot.Stripe.rectTransform.anchorMax = new Vector2(1f, 0f);
            slot.Stripe.rectTransform.offsetMin = Vector2.zero;
            slot.Stripe.rectTransform.offsetMax = new Vector2(0f, 3f);
            slot.Stripe.enabled = false;
            slot.Name = Label("Name", back.transform, 15, TextAnchor.MiddleCenter, Quiet, _font);
            slot.Name.horizontalOverflow = HorizontalWrapMode.Wrap;
            slot.Name.verticalOverflow = VerticalWrapMode.Truncate; // a long name never runs onto the count
            slot.Name.resizeTextForBestFit = true;
            slot.Name.resizeTextMinSize = 10;
            slot.Name.resizeTextMaxSize = 15;
            Stretch(slot.Name.rectTransform, 4f);
            slot.Count = Label("Count", back.transform, 18, TextAnchor.LowerRight, Color.white, _font);
            Stretch(slot.Count.rectTransform, 6f);
            if (label != null)
            {
                var number = label.Length == 1;
                slot.Label = Label("Label", back.transform, 15, number ? TextAnchor.UpperLeft : TextAnchor.MiddleCenter,
                    new Color(1f, 1f, 1f, 0.4f), _font);
                Stretch(slot.Label.rectTransform, 6f);
                slot.Label.text = label;
            }

            _slots.Add(slot);
        }

        private static void TopLeft(RectTransform rect, Vector2 position, Vector2 size)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
        }
    }
}
