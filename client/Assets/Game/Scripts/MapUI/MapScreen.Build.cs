using System;
using Game.Net;
using Game.UI;
using UnityEngine;
using UnityEngine.UI;
using static Game.UI.HudBuilder;
using static Game.UI.UiKit;

namespace Game.MapUI
{
    public sealed partial class MapScreen
    {
        private const float FrameSize = 980f, ChartSize = 946f, PinSize = 32f, Gap = 14f;
        private const float PanelLeast = 560f, PanelMost = 680f;
        private const float MenuWidth = 300f, MenuRow = 46f;
        private const int ListButton = 5, MoreButton = 6, FirstMission = 7, FirstRow = FirstMission + MissionRows, MenuRows = 6; // the menu last: it lies on top
        internal const int MostSigns = 40;

        private static readonly Color Shade = new Color(0.02f, 0.03f, 0.035f, 0.82f);
        private static readonly Color RimTint = new Color32(0x9C, 0x95, 0x88, 0xFF);
        private static readonly Color PictureTint = new Color32(0xC4, 0xCE, 0xC5, 0xFF); // a little dark, so that the signs stand out
        private static readonly Color Sea = new Color32(0x1B, 0x26, 0x2A, 0xFF);
        private static readonly Color GridLine = new Color32(0xD5, 0xE4, 0xDB, 0x40);
        private static readonly Color EdgeShade = new Color(0f, 0f, 0f, 0.45f);
        private static readonly Color Head = new Color32(0x22, 0x30, 0x31, 0xFF);
        private static readonly Color Pointed = new Color(0.4f, 0.43f, 0.42f, 1f);

        private enum Does
        {
            Close,
            Closer,
            Farther,
            ToMe,
            Names,
            List,
            More,
            Mission,
            Action,
        }

        private struct Clickable
        {
            public RectTransform Rect;
            public Image Back;
            public Text Text;
            public Color Idle;
            public Does Does;
            public int Number;
        }

        private sealed class Pin
        {
            public MapZone Zone;
            public string Title;
            public Vector2 Uv, Shift, At;
            public RectTransform Root, Ring;
            public Text Name;
            public float NameAt;
        }

        private struct Sign
        {
            public RectTransform Root, Back;
            public Image Image;
            public Text Text;
        }

        /// <summary>Where a sign belongs, and the pin it is close to (-1 = none).</summary>
        private struct Spot
        {
            public Vector2 At;
            public int Pin;
            public float Distance;
        }

        private readonly MapLayout _layout = new MapLayout();
        private readonly RectTransform[] _upright = new RectTransform[MapArea.Squares], _level = new RectTransform[MapArea.Squares];
        private readonly RectTransform[] _columns = new RectTransform[MapArea.Squares], _rows = new RectTransform[MapArea.Squares];
        private readonly Sign[] _signs = new Sign[MostSigns];

        private MapSkin _skin;
        private Font _regular, _bold, _heavy;
        private RectTransform _root, _board, _frame, _chart, _youRoot, _scaleLine, _menuRect;
        private RawImage _picture;
        private Text _scaleText, _menuHead;
        private GameObject _menu;
        private Clickable[] _buttons;
        private int _pointed = -1;
        private Pin[] _pins = Array.Empty<Pin>();
        private Vector2[] _exact, _spread, _nameSizes;
        private readonly Spot[] _spots = new Spot[MostSigns];
        private int _placed;
        private float[] _nameAt;
        private int[] _order;
        private Vector2 _window;

        private static Vector2 Middle => new Vector2(0.5f, 0.5f);

        private void BuildScreen()
        {
            if (_root != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(_root.gameObject);
                else UnityEngine.Object.DestroyImmediate(_root.gameObject);
            }

            _skin ??= new MapSkin(_art);
            _regular = _skin.Font(MapSkin.Regular, _context.Font);
            _bold = _skin.Font(MapSkin.SemiBold, _context.Font);
            _heavy = _skin.Font(MapSkin.ExtraBold, _context.Font);
            _view = new MapCamera(ChartSize);
            _window = Vector2.zero;
            _pointed = -1;
            _turn = float.NaN;

            // A canvas inside the HUD's: what moves here does not make the rest of the HUD be built again, and the other way round.
            _root = Rect("Map", _context.Over, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            Stretch(_root, 0f);
            _root.gameObject.AddComponent<Canvas>();
            Stretch(Box("Shade", _root, Shade).rectTransform, 0f);
            _board = Rect("Board", _root, Middle, Middle, Vector2.zero, Vector2.zero);
            _frame = Framed("Frame", _board, FrameSize, FrameSize);
            _chart = Rect("Chart", _frame, Middle, Middle, Vector2.zero, new Vector2(ChartSize, ChartSize));
            _chart.gameObject.AddComponent<RectMask2D>();
            BuildPicture();
            BuildPins();
            BuildSigns();
            BuildEdges();
            BuildButtons();
            BuildPanel();
            _root.gameObject.SetActive(false);
        }

        private void BuildPicture()
        {
            _picture = Rect("Picture", _chart, Middle, Middle, Vector2.zero, new Vector2(ChartSize, ChartSize)).gameObject.AddComponent<RawImage>();
            _picture.raycastTarget = false;
            _picture.texture = MapSkin.PictureOf(_map.PictureId, _art);
            _picture.color = _picture.texture != null ? PictureTint : Sea;
            for (var i = 0; i < MapArea.Squares; i++)
            {
                _upright[i] = Box("Line", _chart, GridLine).rectTransform;
                _level[i] = Box("Line", _chart, GridLine).rectTransform;
                _upright[i].sizeDelta = new Vector2(1.5f, ChartSize);
                _level[i].sizeDelta = new Vector2(ChartSize, 1.5f);
            }
        }

        private void BuildPins()
        {
            var zones = _builtFor != null ? _builtFor.Zones : Array.Empty<MapZone>();
            var count = zones.Length;
            _pins = new Pin[count];
            (_exact, _spread, _nameSizes) = (new Vector2[count], new Vector2[count], new Vector2[count]);
            (_nameAt, _order) = (new float[count], new int[count]);
            var rings = Layer("Rings");
            var pins = Layer("Pins");
            var names = Layer("Names"); // apart from the pins: letters are another picture, and every change of it costs a draw call
            for (var i = 0; i < count; i++)
            {
                var zone = zones[i];
                var known = _map.TryFind(zone.Id, out var place);
                var colour = MapWords.ColourOf(zone.Tier, zone.IsSafe);
                var pin = new Pin
                {
                    Zone = zone,
                    Title = known && !string.IsNullOrWhiteSpace(place.Name) ? place.Name : string.IsNullOrWhiteSpace(zone.Name) ? zone.Id : zone.Name,
                    Uv = _area.ToUv(zone.Centre),
                    Root = Rect("Pin", pins, Middle, Middle, Vector2.zero, new Vector2(PinSize, PinSize)),
                };
                if (zone.IsSafe)
                {
                    var ring = Img("Ring", rings, colour);
                    ring.sprite = _skin.Find(MapShapes.Ring);
                    pin.Ring = ring.rectTransform;
                }

                Stretch(Box("Edge", pin.Root, colour).rectTransform, 0f);
                Stretch(Box("Back", pin.Root, MapWords.Dark).rectTransform, 2.5f);
                var icon = _skin.HasArt && known ? _skin.Find(place.Icon) : null;
                if (icon != null)
                {
                    var image = Img("Icon", pin.Root, colour);
                    image.sprite = icon;
                    Stretch(image.rectTransform, 4f);
                }
                else
                {
                    var number = Label("Risk", pin.Root, 20, TextAnchor.MiddleCenter, colour, _bold);
                    Stretch(number.rectTransform, 0f);
                    number.text = zone.IsSafe ? "S" : zone.Tier > 0 ? zone.Tier.ToString() : "?";
                }

                pin.Name = Label("Name", names, 19, TextAnchor.MiddleCenter, zone.IsSafe ? MapWords.Teal : MapWords.Bone, _bold);
                pin.Name.text = pin.Title;
                _nameSizes[i] = new Vector2(pin.Name.preferredWidth + 6f, 21f);
                _order[i] = i;
                _pins[i] = pin;
            }

            Array.Sort(_order, (a, b) => Importance(b).CompareTo(Importance(a)));
        }

        /// <summary>Whose name stays when two do not fit: a safe place, then the risk, then the size.</summary>
        private double Importance(int pin)
        {
            var zone = _pins[pin].Zone;
            return (zone.IsSafe ? 1e6 : 0.0) + zone.Tier * 1e5 + Mathf.Min(zone.Radius, 9000f) - pin * 1e-3;
        }

        private void BuildSigns()
        {
            var layer = Layer("Signs");
            for (var i = 0; i < _signs.Length; i++)
            {
                var root = Rect("Sign", layer, Middle, Middle, Vector2.zero, Vector2.zero);
                var back = Box("Back", root, new Color(0.04f, 0.06f, 0.07f, 0.8f)).rectTransform; // or a name of a place shows through
                back.pivot = new Vector2(0f, 0.5f);
                var image = Img("Image", root, Color.white);
                image.rectTransform.sizeDelta = new Vector2(26f, 26f);
                image.gameObject.AddComponent<Outline>().effectColor = new Color(0f, 0f, 0f, 0.8f);
                var text = Label("Label", root, 19, TextAnchor.MiddleLeft, Color.white, _bold);
                UiKit.Place(text.rectTransform, 68f, 0f, 100f, 24f);
                root.gameObject.SetActive(false);
                _signs[i] = new Sign { Root = root, Back = back, Image = image, Text = text };
            }

            _youRoot = Rect("You", layer, Middle, Middle, Vector2.zero, Vector2.zero);
            var cone = Img("View", _youRoot, new Color32(0x99, 0xFF, 0xFF, 0xB0));
            cone.sprite = _skin.Find(MapShapes.Cone);
            cone.rectTransform.pivot = new Vector2(0.5f, 0f);
            UiKit.Place(cone.rectTransform, 0f, 0f, 84f, 84f);
            var arrow = Img("Arrow", _youRoot, MapWords.You);
            arrow.sprite = _skin.Find(MapShapes.Arrow);
            arrow.rectTransform.sizeDelta = new Vector2(34f, 34f);
            arrow.gameObject.AddComponent<Outline>().effectColor = new Color(0f, 0f, 0f, 0.9f);
        }

        private void BuildEdges()
        {
            var corner = -ChartSize * 0.5f;
            UiKit.Place(Box("Above", _chart, EdgeShade).rectTransform, 0f, -corner - 14f, ChartSize, 28f);
            UiKit.Place(Box("Beside", _chart, EdgeShade).rectTransform, corner + 14f, -14f, 28f, ChartSize - 28f);
            for (var i = 0; i < MapArea.Squares; i++)
            {
                _columns[i] = Edge(((char)('A' + i)).ToString());
                _rows[i] = Edge((i + 1).ToString());
            }

            var back = Box("ScaleBack", _chart, new Color(0f, 0f, 0f, 0.55f));
            back.rectTransform.pivot = Vector2.zero;
            UiKit.Place(back.rectTransform, corner + 34f, corner + 10f, 232f, 40f);
            var n = Label("N", _chart, 22, TextAnchor.MiddleCenter, MapWords.Bone, _bold);
            UiKit.Place(n.rectTransform, corner + 50f, corner + 30f, 20f, 24f);
            n.text = "N";
            var north = Img("North", _chart, MapWords.Bone);
            north.sprite = _skin.Find(MapShapes.Arrow);
            UiKit.Place(north.rectTransform, corner + 70f, corner + 30f, 20f, 20f);
            var line = Box("Scale", _chart, MapWords.Bone);
            line.rectTransform.pivot = new Vector2(0f, 0.5f);
            _scaleLine = line.rectTransform;
            _scaleLine.anchoredPosition = new Vector2(corner + 92f, corner + 18f);
            _scaleText = Label("ScaleText", _chart, 18, TextAnchor.MiddleLeft, MapWords.Bone, _bold);
            UiKit.Place(_scaleText.rectTransform, corner + 142f, corner + 34f, 100f, 22f);

            RectTransform Edge(string text)
            {
                var label = Label("Square", _chart, 20, TextAnchor.MiddleCenter, MapWords.Bone, _bold);
                label.text = text;
                label.rectTransform.sizeDelta = new Vector2(30f, 24f);
                return label.rectTransform;
            }
        }

        private void BuildButtons()
        {
            _buttons = new Clickable[FirstRow + MenuRows];
            var x = ChartSize * 0.5f - 46f;
            var y = ChartSize * 0.5f - 60f; // below the letters
            Add(0, _chart, "X", Does.Close, y);
            Add(1, _chart, "+", Does.Closer, y - 70f);
            Add(2, _chart, "-", Does.Farther, y - 122f);
            Add(3, _chart, "To me", Does.ToMe, y - 174f);
            Add(4, _chart, "Names", Does.Names, y - 226f);
            Add(ListButton, _chart, "Missions", Does.List, y - 296f); // only where the panel has no room beside the map

            var menu = Box("Menu", _frame, MapWords.Gold);
            _menu = menu.gameObject;
            _menuRect = menu.rectTransform;
            _menuRect.pivot = new Vector2(0f, 1f);
            Stretch(Box("Back", _menuRect, MapWords.Dark).rectTransform, 2f);
            _menuHead = Label("Head", _menuRect, 20, TextAnchor.MiddleLeft, MapWords.Pale, _bold);
            TopLeft(_menuHead.rectTransform, 14f, -6f, MenuWidth - 28f, 28f);
            for (var i = 0; i < MenuRows; i++)
            {
                Add(FirstRow + i, _menuRect, string.Empty, Does.Action, 0f, i);
                TopLeft(_buttons[FirstRow + i].Rect, 6f, -38f - i * MenuRow, MenuWidth - 12f, MenuRow - 4f);
            }

            _menu.SetActive(false);

            void Add(int at, RectTransform parent, string text, Does does, float height, int number = 0)
            {
                var image = Box("Button", parent, Plain);
                UiKit.Place(image.rectTransform, x, height, 72f, 46f);
                var label = Label("Text", image.transform, text.Length == 1 ? 30 : text.Length > 6 ? 18 : 22, TextAnchor.MiddleCenter, MapWords.Bone, _bold);
                Stretch(label.rectTransform, 0f);
                label.text = text;
                _buttons[at] = new Clickable { Rect = image.rectTransform, Back = image, Text = label, Idle = Plain, Does = does, Number = number };
            }
        }

        private void ShowMenu(Vector2 at, string square)
        {
            for (var i = 0; i < MenuRows; i++)
            {
                Show(_buttons[FirstRow + i].Rect.gameObject, i < _offered.Count);
            }

            SetText(_menuHead, "Square " + square);
            var size = new Vector2(MenuWidth, 42f + _offered.Count * MenuRow);
            var edge = ChartSize * 0.5f;
            _menuRect.sizeDelta = size;
            _menuRect.anchoredPosition = new Vector2(Mathf.Min(at.x, edge - size.x), Mathf.Max(at.y, size.y - edge));
            _menu.SetActive(true);
        }

        private bool IsOnMenu(Vector2 screen) => _menu.activeSelf && RectTransformUtility.RectangleContainsScreenPoint(_menuRect, screen, null);

        private int ButtonAt(Vector2 screen)
        {
            var last = IsOnMenu(screen) ? FirstRow : 0; // the menu lies on top: nothing under it is hit
            for (var i = _buttons.Length - 1; i >= last; i--)
            {
                var isDone = _buttons[i].Does == Does.Mission && !_missionRows[_buttons[i].Number].CanFollow;
                if (!isDone && _buttons[i].Rect.gameObject.activeInHierarchy && RectTransformUtility.RectangleContainsScreenPoint(_buttons[i].Rect, screen, null))
                {
                    return i;
                }
            }

            return -1;
        }

        private void PointAt(int button)
        {
            if (button == _pointed)
            {
                return;
            }

            if (_pointed >= 0)
            {
                _buttons[_pointed].Back.color = _buttons[_pointed].Idle;
            }

            _pointed = button;
            if (button >= 0)
            {
                _buttons[button].Back.color = Pointed;
            }
        }

        /// <summary>
        /// The panel needs room beside the map; without it the map keeps the whole height, and the button "Missions" lays the
        /// panel over the map's western half.
        /// </summary>
        private void FitToWindow()
        {
            var window = _context.Over.rect.size;
            if (window == _window || window.x < 1f || window.y < 1f)
            {
                return;
            }

            _window = window;
            var beside = Mathf.Min(window.x - FrameSize - Gap - 40f, PanelMost);
            var hasPanel = beside >= PanelLeast;
            Show(_buttons[ListButton].Rect.gameObject, !hasPanel);
            Show(_panel.gameObject, hasPanel || _listIsOpen);
            _frame.anchoredPosition = new Vector2(hasPanel ? -(beside + Gap) * 0.5f : 0f, 0f);
            if (hasPanel)
            {
                _panel.sizeDelta = new Vector2(beside, FrameSize);
                _panel.anchoredPosition = new Vector2((FrameSize + Gap) * 0.5f, 0f);
            }
            else
            {
                _panel.sizeDelta = new Vector2(PanelLeast, FrameSize);
                _panel.anchoredPosition = new Vector2((PanelLeast - FrameSize) * 0.5f, 0f);
            }

            _board.localScale = Vector3.one * Mathf.Min(1f, (window.x - 20f) / FrameSize, (window.y - 20f) / FrameSize);
        }

        // ------------------------------------------------------------------ building blocks

        private RectTransform Layer(string name) => Rect(name, _chart, Middle, Middle, Vector2.zero, Vector2.zero);

        private Image Box(string name, Transform parent, Color colour)
        {
            var image = Img(name, parent, colour);
            image.sprite = _skin.Plain;
            return image;
        }

        /// <summary>A steel frame with a dark inside.</summary>
        private RectTransform Framed(string name, Transform parent, float width, float height)
        {
            var root = Rect(name, parent, Middle, Middle, Vector2.zero, new Vector2(width, height));
            var rim = Img("Rim", root, new Color(0.23f, 0.25f, 0.25f, 1f));
            Stretch(rim.rectTransform, 0f);
            var art = _skin.Find(MapSkin.Rim);
            if (art != null)
            {
                rim.sprite = art;
                rim.type = Image.Type.Sliced;
                rim.color = RimTint;
            }

            Stretch(Box("Inside", root, MapWords.Dark).rectTransform, (FrameSize - ChartSize) * 0.5f);
            return root;
        }

        private static void TopLeft(RectTransform rect, float x, float y, float width, float height)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            UiKit.Place(rect, x, y, width, height);
        }

        private static void TopWide(RectTransform rect, float inset, float y, float height)
        {
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 1f);
            rect.anchoredPosition = new Vector2(0f, y);
            rect.sizeDelta = new Vector2(-2f * inset, height);
        }
    }
}
