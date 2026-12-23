using System.Collections.Generic;
using Game.Core;
using Game.MapUI;
using Game.Missions;
using Game.Net;
using Game.Player;
using Game.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Scripting;
using UnityEngine.UI;
using static Game.UI.HudBuilder;

// Nothing references this assembly: it installs itself, so the linker has to be told to keep it.
[assembly: AlwaysLinkAssembly]

namespace Game.SafeZone.UI
{
    /// <summary>
    /// The quest giver (ADR 020 Z7): F near one opens a list of this map's missions, how far the player is with each, and a
    /// button to follow one. The followed mission is what the mission panel and its marker show. The server is told nothing:
    /// a mission is still started at its first place, so there is nothing here to cheat with.
    /// </summary>
    public sealed class QuestGiverScreen : IHudPart, IInteraction, IGameScreen, IMarkerSource
    {
        internal const int RowsPerPage = 5;
        private const float ReachMetres = 2.5f;
        private const float MaxHeight = 1.5f;
        private const float Width = 900f;
        private const float RowHeight = 92f;
        private const float Top = 150f;

        private static readonly Color32 MarkerColour = new Color32(102, 204, 255, 255);

        private sealed class Row
        {
            public GameObject Root;
            public Text Title;
            public Text State;
            public Text Risk;
            public Text Button;
            public Image Edge;
            public int Mission = -1;
            public bool CanFollow;
        }

        private readonly ClientMissions _missions;
        private readonly MissionList _list = new MissionList(); // the order of the map screen
        private readonly Row[] _rows = new Row[RowsPerPage];
        private Canvas _canvas;
        private Text _name;
        private Text _says;
        private Text _more;
        private QuestGiver _near;
        private QuestGiver _prompted;
        private string _prompt = string.Empty;
        private int _page;
        private float _openedAt;
        private int _shownSecond = -1;

        public QuestGiverScreen(ClientMissions missions) => _missions = missions;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Install()
        {
            if (!GameInfo.IsDedicatedServer)
            {
                HudParts.Register(() => new QuestGiverScreen(ClientMissions.Local));
            }
        }

        public bool IsOpen => ReferenceEquals(GameScreens.Current, this);

        internal int Page => _page;

        // ------------------------------------------------------------------ the F key

        public bool TryOffer(in HudFrame frame, out string prompt, out float metres)
        {
            prompt = string.Empty;
            metres = 0f;
            if (frame.Motor == null)
            {
                return false;
            }

            _near = Nearest(QuestGiver.All, frame.Motor.State.Position, out metres);
            if (_near == null)
            {
                return false;
            }

            if (_near != _prompted)
            {
                _prompted = _near;
                _prompt = QuestWords.Prompt(_near.Name);
            }

            prompt = _prompt;
            return true;
        }

        public void Press(in HudFrame frame)
        {
            if (_near != null)
            {
                Open(_near, Time.time, frame.Now);
            }
        }

        internal static QuestGiver Nearest(IReadOnlyList<QuestGiver> all, Vector3 feet, out float metres)
        {
            QuestGiver best = null;
            metres = ReachMetres;
            for (var i = 0; i < all.Count; i++)
            {
                var giver = all[i];
                var to = giver.transform.position - feet;
                var distance = new Vector2(to.x, to.z).magnitude;
                if (Mathf.Abs(to.y) <= MaxHeight && distance <= metres)
                {
                    best = giver;
                    metres = distance;
                }
            }

            return best;
        }

        // ------------------------------------------------------------------ the screen

        /// <param name="now"><see cref="Time.time"/>: the missions' waiting times run on that clock, as on the map.</param>
        /// <param name="openedAt"><see cref="HudFrame.Now"/>, the other clock, for the keys.</param>
        internal void Open(QuestGiver giver, float now, float openedAt)
        {
            GameScreens.Open(this);
            _openedAt = openedAt;
            _page = 0;
            _shownSecond = -1;
            _list.Begin(_missions.Places, MapInfo.Active);
            _name.text = string.IsNullOrWhiteSpace(giver.Name) ? "Stranger" : giver.Name;
            _canvas.gameObject.SetActive(true);
            UiEvents.Need(this, true);
            Refresh(now);
        }

        void IGameScreen.OnClosed()
        {
            _canvas.gameObject.SetActive(false);
            UiEvents.Need(this, false);
        }

        public void Update(in HudFrame frame)
        {
            if (!IsOpen)
            {
                return;
            }

            var keyboard = PlayerInputSampler.TypedThisFrame || frame.Now <= _openedAt ? null : Keyboard.current;
            if (keyboard != null && (keyboard.escapeKey.wasPressedThisFrame || keyboard.fKey.wasPressedThisFrame))
            {
                GameScreens.Close(this, true);
                return;
            }

            if (_shownSecond != (int)Time.time)
            {
                Refresh(Time.time); // the waiting times run, and a step may be done by now
            }
        }

        internal void Refresh(float now)
        {
            _shownSecond = (int)now;
            _list.Sort(_missions, now);
            var pages = Mathf.Max(1, (_list.Count + RowsPerPage - 1) / RowsPerPage);
            _page %= pages;
            _more.transform.parent.gameObject.SetActive(pages > 1);
            _more.text = QuestWords.More(_page, pages);
            _says.text = _list.Count > 0 ? QuestWords.Hello : QuestWords.Nothing;
            for (var i = 0; i < _rows.Length; i++)
            {
                var row = _rows[i];
                var at = _page * RowsPerPage + i;
                row.Mission = at < _list.Count ? _list[at] : -1;
                row.Root.SetActive(row.Mission >= 0);
                if (row.Mission < 0)
                {
                    continue;
                }

                var mission = _missions.Places.Catalog.Missions[row.Mission];
                row.Title.text = QuestWords.Title(mission);
                var wait = _missions.WaitSeconds(row.Mission, now);
                row.State.text = QuestWords.State(mission, _missions.StepOf(row.Mission), wait);
                var risk = _list.RiskOf(row.Mission);
                row.Risk.text = risk > 0 ? MapWords.Risk(risk, false) : string.Empty;
                row.Risk.color = MapWords.ColourOf(risk, false);
                row.CanFollow = wait == 0;
                row.Button.transform.parent.gameObject.SetActive(row.CanFollow);
                row.Button.text = _missions.Tracked == row.Mission ? QuestWords.StopFollowing : QuestWords.Follow;
                row.Edge.enabled = _missions.Tracked == row.Mission;
            }
        }

        /// <summary>The button of a row: follow it, or no longer.</summary>
        internal void Choose(int row)
        {
            var mission = _rows[row].Mission;
            if (mission >= 0 && _rows[row].CanFollow)
            {
                _missions.Track(_missions.Tracked == mission ? -1 : mission);
                _shownSecond = -1;
            }
        }

        internal void NextPage()
        {
            _page++;
            _shownSecond = -1;
        }

        public void Build(HudContext context)
        {
            _canvas = UiKit.Canvas("QuestGiver", 20, context.Over);
            const float height = Top + RowsPerPage * RowHeight + 90f;
            var panel = Img("Panel", _canvas.transform, UiKit.Panel).rectTransform;
            panel.sizeDelta = new Vector2(Width, height);
            _name = Line("Name", panel, 30, UiKit.Amber, 24f, 30f, Width - 60f, context.Font);
            _says = Line("Says", panel, 20, UiKit.Quiet, 74f, 30f, Width - 60f, context.Font);
            for (var i = 0; i < _rows.Length; i++)
            {
                _rows[i] = BuildRow(panel, i, context.Font);
            }

            // No close button: a browser gives the mouse back at a key, not after a click, and then the pause menu would open.
            var hint = Label("Hint", panel, 20, TextAnchor.MiddleCenter, Color.white, context.Font);
            UiKit.Place(hint.rectTransform, Width * 0.5f - 175f, -height * 0.5f + 46f, 290f, 50f);
            hint.text = QuestWords.BackToTheGame;
            var more = UiKit.Button("More", panel, UiKit.Plain, context.Font, NextPage);
            UiKit.Place((RectTransform)more.transform, -Width * 0.5f + 145f, -height * 0.5f + 46f, 230f, 50f);
            _more = more.GetComponentInChildren<Text>(true);
            _canvas.gameObject.SetActive(false);
            Interactions.Register(this);
            HudMarkers.Add(this);
        }

        private Row BuildRow(RectTransform panel, int index, Font font)
        {
            var back = Img("Mission", panel, UiKit.Plain).rectTransform;
            back.anchorMin = back.anchorMax = back.pivot = new Vector2(0f, 1f);
            back.anchoredPosition = new Vector2(30f, -(Top + index * RowHeight));
            back.sizeDelta = new Vector2(Width - 60f, RowHeight - 10f);
            var row = new Row { Root = back.gameObject, Edge = Img("Followed", back, UiKit.Amber) };
            var edge = row.Edge.rectTransform;
            edge.anchorMin = Vector2.zero;
            edge.anchorMax = new Vector2(0f, 1f);
            edge.pivot = new Vector2(0f, 0.5f);
            edge.sizeDelta = new Vector2(5f, 0f);
            edge.anchoredPosition = Vector2.zero;
            row.Title = Line("Title", back, 22, Color.white, 12f, 20f, Width - 300f, font);
            row.Risk = Line("Risk", back, 18, Color.white, 14f, 20f, Width - 300f, font);
            row.Risk.alignment = TextAnchor.UpperRight;
            row.State = Line("State", back, 18, UiKit.Quiet, 46f, 20f, Width - 300f, font);
            var button = UiKit.Button(QuestWords.Follow, back, UiKit.Raised, font, () => Choose(index));
            UiKit.Place((RectTransform)button.transform, (Width - 60f) * 0.5f - 105f, 0f, 180f, 50f);
            row.Button = button.GetComponentInChildren<Text>(true);
            return row;
        }

        private static Text Line(string name, RectTransform parent, int size, Color colour, float down, float right, float width, Font font)
        {
            var text = Label(name, parent, size, TextAnchor.UpperLeft, colour, font);
            var rect = text.rectTransform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(right, -down);
            rect.sizeDelta = new Vector2(width, size + 10f);
            return text;
        }

        // ------------------------------------------------------------------ compass and map

        public void AddMarkers(List<HudMarker> into)
        {
            for (var i = 0; i < QuestGiver.All.Count; i++)
            {
                var giver = QuestGiver.All[i];
                into.Add(new HudMarker
                {
                    Place = giver.transform.position, Shape = HudMarkerShape.Npc, Colour = MarkerColour, Label = giver.Name, OnMap = true,
                });
            }
        }

        public void Dispose()
        {
            Interactions.Remove(this);
            GameScreens.Close(this, false);
            UiEvents.Need(this, false);
            HudMarkers.Remove(this);
        }
    }
}
