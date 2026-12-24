using System;
using System.Collections.Generic;
using Game.Core;
using Game.Missions;
using Game.Net;
using Game.Player;
using Game.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Game.MapUI
{
    /// <summary>
    /// The map on M (ADR 018). It only shows what the client has anyway: its own place, the zones of its scene, its missions
    /// and the markers other features hang up. Own handling of the mouse, like the inventory: the HUD has no raycaster.
    /// How it is built is in <c>MapScreen.Build.cs</c>, the panel in <c>MapScreen.Panel.cs</c>.
    /// </summary>
    public sealed partial class MapScreen : IHudPart, IGameScreen
    {
        private const float DragPixels = 6f;
        private const float ZoomStep = 1.3f;
        private const float PickUnits = 24f;
        private const float NotchSeconds = 0.05f;
        private const float TurnDegrees = 0.2f;
        private const float MissionNamesFrom = 2f;
        private const float MissionBesidePin = 40f, SecondBesidePin = 25f, OtherMissions = 0.8f;
        private const float ButtonsWidth = 88f, ButtonsBottom = 80f, NameRoom = 180f;
        private static readonly Vector2 MissionCorner = new Vector2(20f, 16f);

        private static readonly float[] RoundMetres = { 5f, 10f, 20f, 50f, 100f, 200f, 500f, 1000f, 2000f, 5000f };

        /// <summary>What was pressed in this frame.</summary>
        internal struct Input
        {
            public bool Toggle, Escape, HasMouse, Down, Held, Up, Right;
            public Vector2 At;

            /// <summary>Notches, away from the player = closer.</summary>
            public float Wheel;

            /// <param name="keys">False while somebody types: then they are letters.</param>
            public static Input Read(bool keys)
            {
                var input = default(Input);
                var keyboard = keys ? Keyboard.current : null;
                if (keyboard != null)
                {
                    input.Toggle = keyboard.mKey.wasPressedThisFrame;
                    input.Escape = keyboard.escapeKey.wasPressedThisFrame;
                }

                var mouse = Mouse.current;
                if (mouse != null)
                {
                    input.HasMouse = true;
                    input.At = mouse.position.ReadValue();
                    input.Down = mouse.leftButton.wasPressedThisFrame;
                    input.Held = mouse.leftButton.isPressed;
                    input.Up = mouse.leftButton.wasReleasedThisFrame;
                    input.Right = mouse.rightButton.wasPressedThisFrame;
                    input.Wheel = Mathf.Clamp(mouse.scroll.ReadValue().y, -1f, 1f); // browsers count a notch as 1, 3 or 120
                }

                return input;
            }
        }

        private readonly ClientMissions _missions;
        private readonly MapPictures _pictures;
        private readonly AssetRegistry _art;
        private readonly List<HudMarker> _markers = new List<HudMarker>();
        private readonly List<IMapAction> _offered = new List<IMapAction>();

        private HudContext _context;
        private MapInfo _builtFor;
        private MapPicture _map;
        private MapArea _area;
        private MapCamera _view;
        private Vector2 _you;
        private bool _follows = true;
        private bool _names = true;
        private int _shownVersion = -1;
        private float _shownZoom = -1f;
        private Vector2 _pressedAt, _lastAt;
        private bool _pressed, _dragging;
        private int _pressedButton = -1, _pressedMission = -1;
        private bool _listIsOpen; // the panel lies over the map, in a narrow window
        private int _hover = -1, _chosen = -1;
        private Vector2 _menuPlace;
        private float _wheelFrom;
        private float _turn = float.NaN;

        public MapScreen(ClientMissions missions, MapPictures pictures, AssetRegistry art)
        {
            _missions = missions;
            _pictures = pictures;
            _art = art;
        }

        public bool IsOpen => ReferenceEquals(GameScreens.Current, this);

        internal MapCamera View => _view;

        internal bool Follows => _follows;

        public void Build(HudContext context) => _context = context; // the rest at the first M: most players of a short match never press it

        public void Dispose() => GameScreens.Close(this, false);

        public void Update(in HudFrame frame) => Step(frame, Input.Read(!PlayerInputSampler.TypedThisFrame));

        internal void Step(in HudFrame frame, in Input input)
        {
            if (!IsOpen)
            {
                if (input.Toggle && frame.KeysAreFree && frame.Motor != null)
                {
                    Open(frame);
                }

                return;
            }

            if (frame.Motor == null || !ReferenceEquals(MapInfo.Active, _builtFor))
            {
                GameScreens.Close(this, false);
                return;
            }

            if (input.Toggle || input.Escape && !_menu.activeSelf)
            {
                GameScreens.Close(this, true);
                return;
            }

            if (input.Escape)
            {
                CloseMenu();
            }

            FitToWindow();
            if (input.HasMouse && Pointer(input, frame.Now))
            {
                GameScreens.Close(this, true);
                return;
            }

            Draw(frame);
        }

        private void Open(in HudFrame frame)
        {
            if (_root == null || !ReferenceEquals(MapInfo.Active, _builtFor))
            {
                _builtFor = MapInfo.Active;
                _map = MapPictures.For(_pictures, _builtFor != null ? _builtFor.MapId : string.Empty);
                _area = _map.Area;
                BuildScreen();
            }

            GameScreens.Open(this);
            _root.gameObject.SetActive(true);
            _follows = true;
            _listIsOpen = false;
            _window = Vector2.zero;
            _chosen = _hover = -1;
            _firstShown = 0;
            _list.Begin(_missions.Places, _builtFor);
            _shownVersion = -1;
            _shownZoom = -1f;
            _wheelFrom = 0f;
            FitToWindow();
            Draw(frame);
        }

        void IGameScreen.OnClosed()
        {
            _pressed = _dragging = false;
            _pressedButton = -1;
            CloseMenu();
            _root.gameObject.SetActive(false);
        }

        // ------------------------------------------------------------------ the mouse

        /// <returns>True: the button that closes the map was pressed.</returns>
        private bool Pointer(in Input input, float now)
        {
            RectTransformUtility.ScreenPointToLocalPointInRectangle(_chart, input.At, null, out var at);
            var isOnPanel = _panel.gameObject.activeSelf && RectTransformUtility.RectangleContainsScreenPoint(_panel, input.At, null);
            var isOver = _chart.rect.Contains(at) && !isOnPanel;
            var button = _pressed && _pressedButton < 0 ? -1 : ButtonAt(input.At);
            var onMenu = button < 0 && IsOnMenu(input.At);
            PointAt(button);

            if (input.Down && button >= 0 && _buttons[button].Does == Does.Close)
            {
                return true; // at once: a browser captures the mouse again only when the button comes up after that
            }

            if (input.Down && !onMenu) // beside its rows the menu takes the click, and nothing happens
            {
                _pressedButton = button;
                _pressedMission = MissionAt(button);
                _pressed = isOver || button >= 0;
                (_pressedAt, _lastAt, _dragging) = (input.At, at, false);
                if (button < 0)
                {
                    CloseMenu();
                }
            }

            if (_pressed && _pressedButton < 0 && input.Held)
            {
                _dragging |= (input.At - _pressedAt).sqrMagnitude > DragPixels * DragPixels;
                if (_dragging)
                {
                    var before = _view.Version;
                    _view.Drag(at - _lastAt);
                    _follows &= before == _view.Version; // the whole map is seen: there is nothing to drag
                    _lastAt = at;
                }
            }

            if (_pressed && !input.Held)
            {
                if (_pressedButton >= 0)
                {
                    if (_pressedButton == button && _pressedMission == MissionAt(button)) // the list may have changed meanwhile
                    {
                        Click(button);
                    }
                }
                else if (!_dragging)
                {
                    _chosen = PinAt(at); // beside every pin: nothing is chosen any more
                }

                _pressed = _dragging = false;
                _pressedButton = -1;
            }

            if (isOver && input.Wheel != 0f && !_pressed && now >= _wheelFrom)
            {
                _wheelFrom = now + NotchSeconds * Mathf.Abs(input.Wheel); // a touchpad sends a notch in every frame
                var before = _view.Version;
                Zoom(at, input.Wheel);
                _follows &= before == _view.Version;
            }

            if (isOnPanel && input.Wheel != 0f && now >= _wheelFrom)
            {
                _wheelFrom = now + NotchSeconds * Mathf.Abs(input.Wheel);
                _firstShown -= Math.Sign(input.Wheel);
            }

            if (input.Right && !_pressed)
            {
                CloseMenu();
                if (isOver && button < 0 && !onMenu)
                {
                    OpenMenu(at);
                }
            }

            _hover = isOver && !_dragging && button < 0 && !_menu.activeSelf ? PinAt(at) : -1;
            return false;
        }

        private void Zoom(Vector2 at, float notches)
        {
            CloseMenu();
            _view.ZoomAt(at, _view.Zoom * Mathf.Pow(ZoomStep, notches));
        }

        private int PinAt(Vector2 at)
        {
            var best = -1;
            var nearest = PickUnits * PickUnits;
            for (var i = 0; i < _pins.Length; i++)
            {
                var distance = (_pins[i].Root.anchoredPosition - at).sqrMagnitude;
                if (distance < nearest)
                {
                    (best, nearest) = (i, distance);
                }
            }

            return best;
        }

        private void Click(int button)
        {
            switch (_buttons[button].Does)
            {
                case Does.Closer:
                    Zoom(_follows ? _view.ToView(_you) : Vector2.zero, 1f);
                    break;
                case Does.Farther:
                    Zoom(_follows ? _view.ToView(_you) : Vector2.zero, -1f);
                    break;
                case Does.ToMe:
                    _follows = true;
                    break;
                case Does.Names:
                    _names = !_names;
                    _shownZoom = -1f;
                    break;
                case Does.List:
                    CloseMenu(); // the panel would cover it
                    _listIsOpen = !_listIsOpen;
                    _window = Vector2.zero;
                    FitToWindow();
                    break;
                case Does.More:
                    _firstShown = _firstShown + MissionRows < _list.Count ? _firstShown + MissionRows : 0;
                    break;
                case Does.Mission:
                    var mission = MissionAt(button);
                    _missions.Track(_missions.Tracked == mission ? -1 : mission);
                    break;
                case Does.Action:
                    Run(_offered[_buttons[button].Number]);
                    CloseMenu();
                    break;
            }
        }

        // ------------------------------------------------------------------ the menu on right click

        private void OpenMenu(Vector2 at)
        {
            _offered.Clear();
            foreach (var action in MapActions.All)
            {
                try
                {
                    if (_offered.Count < MenuRows && action.IsOffered)
                    {
                        SetText(_buttons[FirstRow + _offered.Count].Text, action.Label ?? string.Empty);
                        _offered.Add(action);
                    }
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            }

            if (_offered.Count == 0)
            {
                return;
            }

            var uv = _view.ToUv(at);
            _menuPlace = _area.ToWorld(uv);
            ShowMenu(at, MapArea.SquareOf(uv));
        }

        private void Run(IMapAction action)
        {
            try
            {
                action.Run(_menuPlace.x, _menuPlace.y);
            }
            catch (Exception e)
            {
                Debug.LogException(e); // its own trouble: the map goes on
            }
        }

        private void CloseMenu()
        {
            if (_menu != null && _menu.activeSelf)
            {
                _menu.SetActive(false);
            }
        }

        // ------------------------------------------------------------------ what is drawn

        private void Draw(in HudFrame frame)
        {
            var feet = frame.Motor.State.Position;
            _you = _area.ToUv(feet);
            if (_follows)
            {
                _view.LookAt(_you);
            }

            if (_shownZoom != _view.Zoom)
            {
                _shownZoom = _view.Zoom;
                MakeRoom();
            }

            if (_shownVersion != _view.Version)
            {
                _shownVersion = _view.Version;
                DrawView();
            }

            Move(_youRoot, _view.ToView(_you));
            var turn = frame.Camera != null ? frame.Camera.transform.eulerAngles.y : frame.Motor.State.Yaw;
            if (!(Mathf.Abs(Mathf.DeltaAngle(_turn, turn)) < TurnDegrees)) // also the first time, when it is no number
            {
                _turn = turn;
                _youRoot.localRotation = Quaternion.Euler(0f, 0f, -turn);
            }

            HudMarkers.Collect(_markers);
            DrawMarkers();
            DrawPanel(feet, frame.Now);
        }

        /// <summary>The picture, the grid and the pins: only when the part of the map that is seen changed.</summary>
        private void DrawView()
        {
            var part = 1f / _view.Zoom;
            _picture.uvRect = new Rect(_view.Centre.x - part * 0.5f, _view.Centre.y - part * 0.5f, part, part);
            for (var i = 0; i < MapArea.Squares; i++)
            {
                var line = (i + 1f) / MapArea.Squares;
                var middle = (i + 0.5f) / MapArea.Squares;
                var upright = _view.ToView(new Vector2(line, 1f - line));
                _upright[i].anchoredPosition = new Vector2(upright.x, 0f);
                _level[i].anchoredPosition = new Vector2(0f, upright.y);
                var letter = _view.ToView(new Vector2(middle, 1f - middle));
                _columns[i].anchoredPosition = new Vector2(letter.x, ChartSize * 0.5f - 14f);
                _rows[i].anchoredPosition = new Vector2(-ChartSize * 0.5f + 14f, letter.y);
            }

            for (var i = 0; i < _pins.Length; i++)
            {
                var at = _view.ToView(_pins[i].Uv);
                _pins[i].At = at + _pins[i].Shift;
                _pins[i].Root.anchoredPosition = _pins[i].At;
                _pins[i].Name.rectTransform.anchoredPosition = at + _pins[i].Shift + new Vector2(0f, _pins[i].NameAt);
                if (_pins[i].Ring != null)
                {
                    _pins[i].Ring.anchoredPosition = at;
                }
            }
        }

        /// <summary>Pins beside each other and names that fit: only when the zoom changed.</summary>
        private void MakeRoom()
        {
            for (var i = 0; i < _pins.Length; i++)
            {
                _exact[i] = _pins[i].Uv * _view.Scale;
            }

            MapLayout.Spread(_exact, _spread, _pins.Length, PinSize + 2f);
            _layout.Names(_spread, _nameSizes, _order, _pins.Length, PinSize, _nameAt);
            for (var i = 0; i < _pins.Length; i++)
            {
                _pins[i].Shift = _spread[i] - _exact[i];
                _pins[i].NameAt = _nameAt[i];
                Show(_pins[i].Name.gameObject, _names && _nameAt[i] != 0f);
                if (_pins[i].Ring != null)
                {
                    _pins[i].Ring.sizeDelta = Vector2.one * (_pins[i].Zone.Radius * 2f / _area.Width * _view.Scale);
                }
            }

            SetText(_scaleText, MapWords.Distance(ScaleMetres()));
            _scaleLine.sizeDelta = new Vector2(ScaleMetres() / _area.Width * _view.Scale, 3f);
            _shownVersion = -1;
        }

        /// <summary>A round number of metres that is at least 60 units long.</summary>
        private float ScaleMetres()
        {
            foreach (var metres in RoundMetres)
            {
                if (metres / _area.Width * _view.Scale >= 60f)
                {
                    return metres;
                }
            }

            return RoundMetres[RoundMetres.Length - 1];
        }

        private void DrawMarkers()
        {
            var shown = 0;
            PlaceSigns();
            var pointed = MissionAt(_pointed);
            var pointedPlace = pointed >= 0 ? _missions.CurrentPlace(pointed) : default;
            for (var i = 0; i < _markers.Count && shown < _signs.Length; i++)
            {
                var marker = _markers[i];
                if (!marker.OnMap)
                {
                    continue;
                }

                var sign = _signs[shown++];
                Show(sign.Root.gameObject, true);
                var isMission = marker.Shape == HudMarkerShape.Diamond;
                var spot = _spots[shown - 1];
                var corner = CornerOf(shown - 1);
                Move(sign.Root, corner == 0 ? spot.At : _pins[spot.Pin].At +
                    new Vector2(corner * MissionCorner.x, _pins[spot.Pin].NameAt > 0f ? -MissionCorner.y : MissionCorner.y));
                var size = isMission && !marker.OnCompass ? OtherMissions : 1f;
                if (sign.Image.rectTransform.localScale.x != size)
                {
                    sign.Image.rectTransform.localScale = new Vector3(size, size, 1f);
                }

                var picture = _skin.Find(MapSkin.SignOf(marker.Shape));
                if (!ReferenceEquals(sign.Image.sprite, picture))
                {
                    sign.Image.sprite = picture;
                }

                sign.Image.color = sign.Text.color = marker.Colour;

                // Thirty names of missions would cover the names of the places: the followed one, the one pointed at in the
                // list, and all of them from close by. The quest giver's covers a place too: only where no legend tells who it is.
                var isNamed = marker.Shape == HudMarkerShape.Person || marker.OnCompass || _view.Zoom >= MissionNamesFrom ||
                              marker.Shape == HudMarkerShape.Npc && !_npcLegend.activeInHierarchy ||
                              isMission && pointed >= 0 && marker.Place == pointedPlace;
                var label = isNamed ? marker.Label ?? string.Empty : string.Empty;
                if (sign.Text.text != label)
                {
                    sign.Text.text = label;
                    sign.Back.sizeDelta = new Vector2(label.Length > 0 ? sign.Text.preferredWidth + 26f : 0f, 24f);
                }

                var place = sign.Root.anchoredPosition;
                var isUnderButtons = place.y > ButtonsBottom && place.x + sign.Back.sizeDelta.x > ChartSize * 0.5f - ButtonsWidth;
                var side = corner < 0 || isUnderButtons ? 1f : 0f;
                if (sign.Back.pivot.x != side) // to the left, or it lies over the pin or under the buttons at the right edge
                {
                    sign.Back.pivot = new Vector2(side, 0.5f);
                    UiKit.Place(sign.Text.rectTransform, side > 0f ? -68f : 68f, 0f, 100f, 24f);
                    sign.Text.alignment = side > 0f ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft;
                }
            }

            for (var i = shown; i < _signs.Length; i++)
            {
                Show(_signs[i].Root.gameObject, false);
            }
        }

        /// <summary>
        /// Nearly every place has a mission, and its sign would hide the place's own. Which pin each mission is close to, before
        /// any is drawn: the nearest one gets the corner, whatever its place in the catalog.
        /// </summary>
        private void PlaceSigns()
        {
            _placed = 0;
            for (var i = 0; i < _markers.Count && _placed < _spots.Length; i++)
            {
                if (!_markers[i].OnMap)
                {
                    continue;
                }

                var spot = new Spot { At = _view.ToView(_area.ToUv(_markers[i].Place)), Pin = -1, Distance = MissionBesidePin };
                for (var pin = 0; pin < _pins.Length && _markers[i].Shape == HudMarkerShape.Diamond; pin++)
                {
                    var distance = (_pins[pin].At - spot.At).magnitude;
                    if (distance < spot.Distance)
                    {
                        (spot.Pin, spot.Distance) = (pin, distance);
                    }
                }

                _spots[_placed++] = spot;
            }
        }

        /// <summary>
        /// Which corner of its pin a sign gets: 1 = right, -1 = left, 0 = none, it stays where it is. The right one, and the left
        /// one for a second mission that would cover the pin. Beside the buttons the other way round, because names go to the left there.
        /// </summary>
        private int CornerOf(int sign)
        {
            var spot = _spots[sign];
            if (spot.Pin < 0)
            {
                return 0;
            }

            var nearer = 0;
            for (var i = 0; i < _placed; i++)
            {
                var other = _spots[i];
                nearer += other.Pin == spot.Pin && (other.Distance < spot.Distance || other.Distance == spot.Distance && i < sign) ? 1 : 0;
            }

            if (nearer > 1 || nearer == 1 && spot.Distance >= SecondBesidePin)
            {
                return 0;
            }

            var pin = _pins[spot.Pin].At;
            var isBesideButtons = pin.y > ButtonsBottom && pin.x > ChartSize * 0.5f - ButtonsWidth - NameRoom;
            return nearer == 0 != isBesideButtons ? 1 : -1;
        }

        /// <summary>Nothing is drawn again for less than a tenth of a unit.</summary>
        private static void Move(RectTransform rect, Vector2 to)
        {
            if ((rect.anchoredPosition - to).sqrMagnitude > 0.01f)
            {
                rect.anchoredPosition = to;
            }
        }

        private static void Show(GameObject go, bool active)
        {
            if (go.activeSelf != active)
            {
                go.SetActive(active);
            }
        }

        private static void SetText(Text text, string value)
        {
            if (!ReferenceEquals(text.text, value) && text.text != value)
            {
                text.text = value;
            }
        }
    }
}
