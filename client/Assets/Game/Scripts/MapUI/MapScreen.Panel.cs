using Game.Missions;
using Game.UI;
using UnityEngine;
using UnityEngine.UI;
using static Game.UI.HudBuilder;

namespace Game.MapUI
{
    public sealed partial class MapScreen
    {
        internal const int MissionRows = 7;
        private const float Inset = 40f, MissionsTop = -316f, MissionHeight = 56f, MissionText = 60f;

        private static readonly Color RowIdle = new Color(0.17f, 0.2f, 0.21f, 1f);
        private static readonly Color Dim = new Color(0.55f, 0.6f, 0.58f, 1f);

        private struct MissionRow
        {
            public GameObject Root;
            public Text Title, Step, Distance, Risk, Followed;
            public Image Mark, Edge;
            public int Mission, AtStep, Wait;

            /// <summary>It can be done now. A row that waits takes no click.</summary>
            public bool CanFollow;
        }

        private readonly MissionRow[] _missionRows = new MissionRow[MissionRows];
        private readonly MissionList _list = new MissionList();
        private int _firstShown, _saidFirst, _saidCount;
        private RectTransform _panel;
        private Text _name, _where, _risk, _missionsHead, _missionsRange, _noMissions, _tipName, _tipText;
        private Image _riskMark;
        private GameObject _tip, _personLegend, _npcLegend;
        private int _saidPin, _saidMetres, _saidHere;
        private string _saidSquare;

        private void BuildPanel()
        {
            _panel = Framed("Panel", _board, PanelMost, FrameSize);
            var inside = _panel.Find("Inside").GetComponent<Image>();
            inside.color = new Color(inside.color.r, inside.color.g, inside.color.b, 1f); // it may lie over the map
            TopWide(Box("Head", _panel, Head).rectTransform, 17f, -17f, 70f);
            var stripes = _skin.Find(MapSkin.Stripes);
            if (stripes != null)
            {
                var image = Img("Stripes", _panel, new Color(1f, 0.74f, 0.33f, 0.75f));
                image.sprite = stripes;
                image.type = Image.Type.Tiled;
                TopWide(image.rectTransform, 17f, -87f, 10f);
            }

            var screws = _skin.Find(MapSkin.Screws);
            if (screws != null)
            {
                var image = Img("Screws", _panel, RimTint);
                image.sprite = screws;
                image.preserveAspect = true;
                image.rectTransform.anchorMin = image.rectTransform.anchorMax = Vector2.one;
                UiKit.Place(image.rectTransform, -100f, -52f, 108f, 40f);
            }

            Line("Title", _heavy, 38, MapWords.Bone, -30f, 46f).text = _map.Title.ToUpperInvariant();
            _name = Line("Name", _heavy, 46, MapWords.Bone, -112f, 56f);
            _where = Line("Where", _bold, 26, MapWords.Pale, -172f, 32f);
            _riskMark = Box("RiskMark", _panel, Color.white);
            TopLeft(_riskMark.rectTransform, Inset, -218f, 10f, 34f);
            _risk = Line("Risk", _bold, 28, Color.white, -218f, 34f);
            _risk.rectTransform.offsetMin += new Vector2(22f, 0f);
            TopWide(Box("Line", _panel, GridLine).rectTransform, Inset, -270f, 2f);

            _missionsHead = Line("MissionsHead", _bold, 22, MapWords.Pale, -280f, 28f);
            _missionsRange = Line("MissionsRange", _regular, 21, MapWords.Pale, -281f, 28f);
            _missionsRange.alignment = TextAnchor.UpperRight;
            _missionsRange.rectTransform.offsetMax -= new Vector2(84f, 0f);
            BuildMore();
            _noMissions = Line("NoMissions", _regular, 24, MapWords.Pale, MissionsTop, 30f);
            for (var i = 0; i < MissionRows; i++)
            {
                BuildMission(i);
            }

            (_saidFirst, _saidCount) = (-1, -1);
            BuildLegend();
            BuildTip();
            _saidPin = -2;
            _saidSquare = null;
        }

        private void BuildMore()
        {
            var back = Box("Button", _panel, UiKit.Plain);
            back.rectTransform.anchorMin = back.rectTransform.anchorMax = back.rectTransform.pivot = Vector2.one;
            UiKit.Place(back.rectTransform, -Inset, -276f, 74f, 32f);
            var text = Label("Text", back.transform, 20, TextAnchor.MiddleCenter, MapWords.Bone, _bold);
            Stretch(text.rectTransform, 0f);
            text.text = "More";
            _buttons[MoreButton] = new Clickable { Rect = back.rectTransform, Back = back, Text = text, Idle = UiKit.Plain, Does = Does.More };
        }

        private void BuildMission(int index)
        {
            var back = Box("MissionRow", _panel, RowIdle);
            var root = back.rectTransform;
            TopWide(root, Inset - 8f, MissionsTop - index * MissionHeight, MissionHeight - 4f);
            var row = new MissionRow
            {
                Root = back.gameObject,
                Edge = Box("Edge", root, MapWords.Gold),
                Mark = Box("Mark", root, Color.white),
                Title = Part("Title", _bold, 25, 1f, 30f, TextAnchor.UpperLeft),
                Step = Part("Step", _regular, 18, 27f, 34f, TextAnchor.UpperLeft), // a line that is higher than this is not drawn at all
                Distance = Part("Distance", _bold, 23, 3f, 28f, TextAnchor.UpperRight),
                Followed = Part("Followed", _bold, 18, 29f, 22f, TextAnchor.UpperRight),
                Mission = -1,
            };
            TopLeft(row.Edge.rectTransform, 0f, 0f, 5f, MissionHeight - 4f);
            TopLeft(row.Mark.rectTransform, 14f, -9f, 34f, 34f);
            row.Risk = Label("Risk", row.Mark.transform, 24, TextAnchor.MiddleCenter, new Color(0.05f, 0.07f, 0.08f, 1f), _bold);
            row.Risk.GetComponent<Shadow>().enabled = false;
            Stretch(row.Risk.rectTransform, 0f);
            row.Step.horizontalOverflow = HorizontalWrapMode.Wrap; // what does not fit is left out, a word at a time
            row.Step.verticalOverflow = VerticalWrapMode.Truncate;
            row.Step.resizeTextForBestFit = true; // the few long ones a little smaller
            (row.Step.resizeTextMinSize, row.Step.resizeTextMaxSize) = (15, 18);
            row.Followed.color = MapWords.Gold;
            row.Followed.text = "Following";
            _missionRows[index] = row;
            _buttons[FirstMission + index] = new Clickable
            {
                Rect = root, Back = back, Text = row.Title, Idle = RowIdle, Does = Does.Mission, Number = index,
            };

            Text Part(string name, Font font, int size, float down, float height, TextAnchor side)
            {
                var text = Label(name, root, size, side, MapWords.Bone, font);
                TopWide(text.rectTransform, 0f, -down, height);
                text.rectTransform.offsetMin += new Vector2(MissionText, 0f);
                text.rectTransform.offsetMax -= new Vector2(12f, 0f);
                return text;
            }
        }

        /// <returns>The mission in the row of a button, -1 = the button is no row.</returns>
        private int MissionAt(int button) =>
            button >= FirstMission && button < FirstMission + MissionRows ? _missionRows[button - FirstMission].Mission : -1;

        private void BuildLegend()
        {
            TopWide(Box("Line", _panel, GridLine).rectTransform, Inset, -716f, 2f);
            Legend(MapShapes.Arrow, MapWords.You, "You and your view", 0, 0);
            Legend(MapShapes.Diamond, MissionMarkers.Amber, "Mission", 0, 1);
            Legend(MapShapes.Ring, MapWords.Teal, "Safe zone", 1, 0);
            _personLegend = Legend(MapShapes.Person, MapWords.Group, "Your group", 1, 1);
            _npcLegend = Legend(MapShapes.Person, MapWords.Npc, "Quest giver", 1, 1); // the same place: the group wins when both are there
            for (var i = 1; i <= 5; i++)
            {
                var box = Box("Risk", _panel, MapWords.ColourOf(i, false));
                TopLeft(box.rectTransform, Inset + (i - 1) * 40f, -816f, 34f, 34f);
                var number = Label("Number", box.transform, 24, TextAnchor.MiddleCenter, new Color(0.05f, 0.07f, 0.08f, 1f), _bold);
                number.GetComponent<Shadow>().enabled = false;
                Stretch(number.rectTransform, 0f);
                number.text = i.ToString();
            }

            var risk = Line("RiskText", _regular, 23, MapWords.Bone, -818f, 30f);
            risk.rectTransform.offsetMin += new Vector2(210f, 0f);
            risk.text = "Risk: 1 is low, 5 is extreme";
            TopWide(Box("Line", _panel, GridLine).rectTransform, Inset, -868f, 2f);
            Line("Keys", _regular, 23, MapWords.Pale, -880f, 60f).text =
                "Wheel: closer or farther      Drag: move the map\nClick a place: read about it      M: close";

            GameObject Legend(string sign, Color colour, string text, int column, int row)
            {
                var root = Rect("Legend", _panel, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
                Stretch(root, 0f);
                var image = Img("Sign", root, colour);
                image.sprite = _skin.Find(sign);
                var label = Label("Text", root, 23, TextAnchor.MiddleLeft, MapWords.Bone, _regular);
                label.text = text;
                TopLeft(image.rectTransform, Inset + column * 240f, -732f - row * 38f, 28f, 28f);
                TopLeft(label.rectTransform, Inset + 40f + column * 240f, -732f - row * 38f, 190f, 28f);
                return root.gameObject;
            }
        }

        /// <summary>What a narrow window shows instead of the panel: the same about the place, in two lines.</summary>
        private void BuildTip()
        {
            var back = Box("Tip", _chart, MapWords.Dark);
            _tip = back.gameObject;
            back.rectTransform.pivot = new Vector2(0.5f, 0f);
            UiKit.Place(back.rectTransform, 60f, -ChartSize * 0.5f + 10f, 480f, 72f);
            _tipName = Label("Name", back.transform, 28, TextAnchor.MiddleCenter, MapWords.Bone, _bold);
            _tipText = Label("Text", back.transform, 22, TextAnchor.MiddleCenter, MapWords.Pale, _bold);
            UiKit.Place(_tipName.rectTransform, 0f, 15f, 460f, 32f);
            UiKit.Place(_tipText.rectTransform, 0f, -17f, 460f, 26f);
            _tip.SetActive(false);
        }

        private Text Line(string name, Font font, int size, Color colour, float top, float height, Transform parent = null)
        {
            var text = Label(name, parent != null ? parent : _panel, size, TextAnchor.UpperLeft, colour, font);
            TopWide(text.rectTransform, Inset, top, height);
            return text;
        }

        private void DrawPanel(Vector3 feet, float now)
        {
            var pin = _hover >= 0 ? _hover : _chosen;
            var here = pin >= 0 ? -1 : ZoneAt(feet);
            var about = pin >= 0 ? pin : here;
            var square = MapArea.SquareOf(pin >= 0 ? _pins[pin].Uv : _you);
            var metres = pin >= 0 ? Mathf.RoundToInt(Flat(_pins[pin].Zone.Centre - feet)) : -1;
            if (pin != _saidPin || metres != _saidMetres || here != _saidHere || !ReferenceEquals(square, _saidSquare))
            {
                (_saidPin, _saidMetres, _saidHere, _saidSquare) = (pin, metres, here, square);
                var colour = about >= 0 ? MapWords.ColourOf(_pins[about].Zone.Tier, _pins[about].Zone.IsSafe) : MapWords.Pale;
                _name.text = about >= 0 ? _pins[about].Title : "Open country";
                _where.text = pin >= 0 ? $"Square {square}      {MapWords.Distance(metres)} from you" : $"You are here      Square {square}";
                _risk.text = about >= 0 ? MapWords.Risk(_pins[about].Zone.Tier, _pins[about].Zone.IsSafe) : string.Empty;
                _risk.color = _riskMark.color = colour;
                Show(_riskMark.gameObject, about >= 0);
                if (pin >= 0)
                {
                    _tipName.text = _name.text;
                    _tipText.text = $"{_risk.text}      {square}      {MapWords.Distance(metres)}";
                    _tipText.color = colour;
                }
            }

            var hasPanel = _panel.gameObject.activeSelf;
            Show(_tip, pin >= 0 && !hasPanel);
            if (!hasPanel)
            {
                return;
            }

            bool hasPerson = false, hasNpc = false;
            foreach (var marker in _markers)
            {
                hasPerson |= marker.OnMap && marker.Shape == HudMarkerShape.Person;
                hasNpc |= marker.OnMap && marker.Shape == HudMarkerShape.Npc;
            }

            Show(_personLegend, hasPerson);
            Show(_npcLegend, hasNpc && !hasPerson);
            DrawMissions(pin, feet, now);
        }

        /// <summary>The list (ADR 029): the same order as at the quest giver.</summary>
        /// <param name="pin">Only the missions of this place, -1 = all.</param>
        private void DrawMissions(int pin, Vector3 feet, float now)
        {
            _list.Sort(_missions, now, pin); // a pin has the number of its zone
            _firstShown = Mathf.Clamp(_firstShown, 0, Mathf.Max(0, _list.Count - MissionRows));
            SetText(_missionsHead, _list.Count == 0 ? "MISSIONS" : pin >= 0 ? "MISSIONS HERE: CLICK TO FOLLOW" : "MISSIONS: CLICK ONE TO FOLLOW IT");
            SetText(_noMissions, _list.Count > 0 ? string.Empty : pin >= 0 ? "None here" : "None on this map");
            var hasMore = _list.Count > MissionRows;
            Show(_buttons[MoreButton].Rect.gameObject, hasMore);
            Show(_missionsRange.gameObject, hasMore);
            if (hasMore && (_saidFirst != _firstShown || _saidCount != _list.Count))
            {
                (_saidFirst, _saidCount) = (_firstShown, _list.Count);
                _missionsRange.text = $"{_firstShown + 1}-{_firstShown + MissionRows} of {_list.Count}";
            }

            for (var i = 0; i < MissionRows; i++)
            {
                var isUsed = _firstShown + i < _list.Count;
                Show(_missionRows[i].Root, isUsed);
                if (isUsed)
                {
                    DrawMission(ref _missionRows[i], _list[_firstShown + i], feet, now);
                }
            }
        }

        private void DrawMission(ref MissionRow row, int mission, Vector3 feet, float now)
        {
            var place = _missions.CurrentPlace(mission);
            var step = _missions.StepOf(mission);
            var wait = _missions.WaitSeconds(mission, now);
            wait = wait > 90 ? (wait + 59) / 60 * 60 : wait; // the text changes with the minute
            if (row.Mission != mission || row.AtStep != step || row.Wait != wait)
            {
                (row.Mission, row.AtStep, row.Wait, row.CanFollow) = (mission, step, wait, wait == 0);
                var definition = _missions.Places.Catalog.Missions[mission];
                var risk = _list.RiskOf(mission);
                row.Title.text = definition.Title;
                row.Step.text = $"{definition.Place} {MapArea.SquareOf(_area.ToUv(place))}   " +
                                (wait > 0 ? MapWords.Again(wait) : MissionWords.Step(definition, step));
                row.Risk.text = risk > 0 ? risk.ToString() : "?";
                row.Mark.color = wait > 0 ? Dim : (Color)MapWords.ColourOf(risk, false);
                row.Title.color = wait > 0 ? Dim : (Color)MapWords.Gold;
                row.Step.color = wait > 0 ? Dim : (Color)MapWords.Bone;
            }

            SetText(row.Distance, wait > 0 ? "Done" : MapWords.Distance((place - feet).magnitude));
            row.Distance.color = wait > 0 ? Dim : (Color)MapWords.Bone;
            var isFollowed = _missions.Tracked == mission;
            if (row.Followed.gameObject.activeSelf != isFollowed)
            {
                Show(row.Followed.gameObject, isFollowed);
                row.Step.rectTransform.offsetMax = new Vector2(isFollowed ? -100f : -12f, row.Step.rectTransform.offsetMax.y);
            }

            Show(row.Edge.gameObject, isFollowed);
        }

        /// <summary>Where zones overlap the safe one counts, then the one with the highest risk: the order of the names.</summary>
        private int ZoneAt(Vector3 place)
        {
            foreach (var i in _order)
            {
                if (_pins[i].Zone.Contains(place))
                {
                    return i;
                }
            }

            return -1;
        }

        private static float Flat(Vector3 way) => Mathf.Sqrt(way.x * way.x + way.z * way.z);
    }
}
