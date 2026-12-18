using Game.UI;
using UnityEngine;
using UnityEngine.UI;
using static Game.UI.HudBuilder;

namespace Game.MapUI
{
    public sealed partial class MapScreen
    {
        private const int MostMissions = 4;
        private const float Inset = 40f, MissionsTop = -318f, MissionHeight = 92f, BesideMetres = 60f;

        private struct MissionRow
        {
            public GameObject Root;
            public Text Title, Step, Distance;
            public int Mission, AtStep, Wait;
        }

        private readonly MissionRow[] _missionRows = new MissionRow[MostMissions];
        private RectTransform _panel;
        private Text _name, _where, _risk, _missionsHead, _noMissions, _tipName, _tipText;
        private Image _riskMark;
        private GameObject _tip, _personLegend, _npcLegend;
        private int _saidPin, _saidMetres, _saidHere;
        private string _saidSquare;

        private void BuildPanel()
        {
            _panel = Framed("Panel", _board, PanelMost, FrameSize);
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

            _missionsHead = Line("MissionsHead", _bold, 22, MapWords.Pale, -282f, 28f);
            _noMissions = Line("NoMissions", _regular, 24, MapWords.Pale, MissionsTop, 30f);
            for (var i = 0; i < MostMissions; i++)
            {
                var top = MissionsTop - i * MissionHeight;
                var root = Rect("Mission", _panel, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
                Stretch(root, 0f);
                var row = new MissionRow
                {
                    Root = root.gameObject,
                    Title = Line("Title", _bold, 27, MapWords.Gold, top, 32f, root),
                    Step = Line("Step", _regular, 23, MapWords.Bone, top - 32f, 56f, root),
                    Distance = Line("Distance", _bold, 25, MapWords.Bone, top, 32f, root),
                    Mission = -1,
                };
                row.Distance.alignment = TextAnchor.UpperRight;
                row.Step.horizontalOverflow = HorizontalWrapMode.Wrap;
                row.Step.verticalOverflow = VerticalWrapMode.Truncate;
                _missionRows[i] = row;
            }

            BuildLegend();
            BuildTip();
            _saidPin = -2;
            _saidSquare = null;
        }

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

        private void DrawPanel(Vector3 feet)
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
            DrawMissions(pin, feet);
        }

        /// <param name="pin">Only the missions of this place, -1 = all.</param>
        private void DrawMissions(int pin, Vector3 feet)
        {
            SetText(_missionsHead, pin >= 0 ? "MISSIONS HERE" : "MISSIONS");
            var places = _missions.Places;
            var shown = 0;
            for (var i = 0; places != null && i < places.Count && shown < MostMissions; i++)
            {
                if (!places.Has(i))
                {
                    continue;
                }

                var place = _missions.CurrentPlace(i);
                if (pin >= 0 && NearestPin(place) != pin)
                {
                    continue;
                }

                ref var row = ref _missionRows[shown++];
                var step = _missions.StepOf(i);
                var wait = _missions.WaitSeconds(i, Time.time);
                wait = wait > 90 ? (wait + 59) / 60 * 60 : wait; // the text changes with the minute
                if (row.Mission != i || row.AtStep != step || row.Wait != wait)
                {
                    (row.Mission, row.AtStep, row.Wait) = (i, step, wait);
                    var mission = places.Catalog.Missions[i];
                    row.Title.text = mission.Title;
                    row.Step.text = wait > 0 ? MissionWords.Wait(wait) : MissionWords.Step(mission, step);
                }

                SetText(row.Distance, wait > 0 ? string.Empty : MapWords.Distance((place - feet).magnitude));
                Show(row.Root, true);
            }

            SetText(_noMissions, shown > 0 ? string.Empty : pin >= 0 ? "None" : "None on this map");
            for (var i = shown; i < MostMissions; i++)
            {
                Show(_missionRows[i].Root, false);
            }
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

        /// <returns>-1: out in the open.</returns>
        private int NearestPin(Vector3 place)
        {
            var best = -1;
            var nearest = float.MaxValue;
            for (var i = 0; i < _pins.Length; i++)
            {
                var distance = Flat(_pins[i].Zone.Centre - place);
                if (distance < nearest && distance < _pins[i].Zone.Radius + BesideMetres)
                {
                    (best, nearest) = (i, distance);
                }
            }

            return best;
        }

        private static float Flat(Vector3 way) => Mathf.Sqrt(way.x * way.x + way.z * way.z);
    }
}
