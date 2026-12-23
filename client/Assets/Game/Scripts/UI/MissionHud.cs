using System.Globalization;
using Game.Core;
using Game.Missions;
using Game.Net;
using Game.Player;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using static Game.UI.HudBuilder;

namespace Game.UI
{
    /// <summary>What the mission display says.</summary>
    public static class MissionWords
    {
        public static string Step(MissionDefinition mission, int step) =>
            $"{step + 1} / {mission.Steps.Length}   {mission.Steps[step].Text}";

        public static string Distance(int metres) => metres.ToString(CultureInfo.InvariantCulture) + " m";

        public static string Wait(int seconds) => seconds > 90
            ? $"Done. You can do it again in {(seconds + 59) / 60} minutes"
            : $"Done. You can do it again in {seconds} seconds";

        public static string Hold(MissionStep step) => $"Hold [F]   {step.Text}";

        public static string Stay(MissionStep step) => $"Stay here   {step.Text}";

        public const string Finished = "Mission complete. Your crate is in front of you.";
    }

    /// <summary>Which mission the panel shows. Pure.</summary>
    public static class MissionChoice
    {
        /// <summary>A mission that nobody started shows itself this close to its first place, metres.</summary>
        public const float ShowsWithin = 40f;

        /// <summary>The one whose bar is filling; else the followed one; else the nearest started one; else the nearest one close by. -1 = none.</summary>
        public static int Find(ClientMissions missions, Vector3 feet)
        {
            if (missions.Tracked >= 0)
            {
                for (var i = 0; i < missions.Places.Count; i++)
                {
                    if (missions.Runs(i))
                    {
                        return i;
                    }
                }

                return missions.Tracked;
            }

            var best = -1;
            var bestStarted = false;
            var bestDistance = float.MaxValue;
            for (var i = 0; missions.Places != null && i < missions.Places.Count; i++)
            {
                if (!missions.Places.Has(i))
                {
                    continue;
                }

                var distance = (missions.CurrentPlace(i) - feet).magnitude;
                var started = missions.IsStarted(i) || missions.Runs(i);
                if (!started && (bestStarted || distance > ShowsWithin) || started == bestStarted && distance >= bestDistance)
                {
                    continue;
                }

                (best, bestStarted, bestDistance) = (i, started, distance);
            }

            return best;
        }
    }

    /// <summary>
    /// The missions on the HUD (ADR 013): a panel with the mission, the next step and how far it is, a marker over the place,
    /// and the bar while F is held or the player stays there. Draws only what <see cref="ClientMissions"/> knows.
    /// </summary>
    public sealed class MissionHud
    {
        private const float NoticeSeconds = 6f;
        private const float BarWidth = 320f;
        private const float MarkerHeight = 2.2f;
        private const float EdgeMargin = 70f;

        private static readonly Color Shade = new Color(0f, 0f, 0f, 0.72f);
        private static readonly Color Amber = new Color(1f, 0.75f, 0.3f, 1f);

        private readonly ClientMissions _missions;
        private readonly RectTransform _root;
        private readonly GameObject _panel;
        private readonly Text _title, _step, _distance, _prompt, _notice, _markerText;
        private readonly RectTransform _marker, _barFill;
        private readonly GameObject _bar;
        private int _shownMission = -1, _shownStep = -1, _shownWait = -1, _shownMetres = -1;
        private string _noticeText = string.Empty;
        private float _noticeUntil;

        /// <summary>A step was done: F starts nothing more until it was up once.</summary>
        private bool _letGoFirst;

        public MissionHud(ClientMissions missions, RectTransform root, Font font)
        {
            _missions = missions;
            _root = root;

            var panel = Rect("Mission", root, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(28f, -250f), new Vector2(440f, 104f));
            _panel = panel.gameObject;
            Stretch(Img("Background", panel, Shade).rectTransform, 0f);
            var edge = Img("Edge", panel, Amber).rectTransform;
            edge.anchorMin = Vector2.zero;
            edge.anchorMax = new Vector2(0f, 1f);
            edge.pivot = new Vector2(0f, 0.5f);
            edge.sizeDelta = new Vector2(4f, 0f);
            edge.anchoredPosition = Vector2.zero;
            _title = Line("Title", panel, font, 22, Amber, -10f);
            _step = Line("Step", panel, font, 20, Color.white, -40f);
            _distance = Line("Distance", panel, font, 18, new Color(0.85f, 0.85f, 0.85f, 1f), -70f);

            _marker = Rect("MissionMarker", root, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            var diamond = Img("Diamond", _marker, Amber).rectTransform;
            diamond.sizeDelta = new Vector2(13f, 13f);
            diamond.localRotation = Quaternion.Euler(0f, 0f, 45f);
            var outline = diamond.gameObject.AddComponent<Outline>();
            outline.effectColor = new Color(0f, 0f, 0f, 0.7f);
            _markerText = Label("Distance", _marker, 18, TextAnchor.MiddleCenter, Amber, font);
            _markerText.rectTransform.anchoredPosition = new Vector2(0f, -22f);

            _prompt = Label("MissionPrompt", root, 24, TextAnchor.MiddleCenter, Color.white, font);
            _prompt.rectTransform.anchoredPosition = new Vector2(0f, -222f); // below the texts of items
            var bar = Rect("MissionBar", root, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, -250f), new Vector2(BarWidth, 12f));
            _bar = bar.gameObject;
            Stretch(Img("Background", bar, Shade).rectTransform, 0f);
            _barFill = Img("Fill", bar, Amber).rectTransform;
            _barFill.anchorMin = Vector2.zero;
            _barFill.anchorMax = Vector2.one;
            _barFill.offsetMin = new Vector2(2f, 2f);
            _barFill.offsetMax = new Vector2(-2f, -2f);

            _notice = Label("MissionNotice", root, 28, TextAnchor.MiddleCenter, Amber, font);
            _notice.rectTransform.anchoredPosition = new Vector2(0f, 210f);
            missions.StepDone += OnStepDone;
            Hide();
        }

        /// <summary>A bot in a window holds F itself: the missing key does not let go for it.</summary>
        private static bool BotHolds => NetServices.Launch != null && NetServices.Launch.Mode == LaunchMode.Bot;

        /// <summary>The HUD is gone.</summary>
        public void Dispose() => _missions.StepDone -= OnStepDone;

        /// <param name="motor">Null = no living player.</param>
        /// <param name="keys">False while a screen has the keys.</param>
        /// <summary>Holding F does a step where the player stands, as of the last frame.</summary>
        public bool IsAtStep { get; private set; }

        /// <param name="promptIsFree">F has nothing to pick up or open here.</param>
        public void Update(IPlayerMotorView motor, Camera camera, bool keys, bool promptIsFree, float now)
        {
            if (_missions.Places == null || _missions.Places.Available == 0)
            {
                return;
            }

            Set(_notice, keys && Time.unscaledTime < _noticeUntil ? _noticeText : string.Empty);
            if (motor == null || camera == null)
            {
                _missions.LetGo();
                IsAtStep = false;
                Hide();
                return;
            }

            var state = motor.State;
            var eye = HitboxLayout.Eye(state.Position, state.Posture);
            var shown = Keys(state.Position, eye, keys, promptIsFree, now); // sets _holdPrompt
            if (shown < 0)
            {
                shown = MissionChoice.Find(_missions, state.Position);
            }

            if (shown < 0 || !keys)
            {
                Hide();
                return;
            }

            ShowPanel(shown, state.Position, now);
            ShowBar(shown, now); // sets _stayPrompt
            Set(_prompt, _holdPrompt.Length > 0 ? _holdPrompt : _stayPrompt); // once a frame, so the text is not rebuilt
            ShowMarker(shown, state.Position, camera, now);
        }

        /// <summary>F at a place. Returns the mission it is about, -1 = none here.</summary>
        private int Keys(Vector3 feet, Vector3 eye, bool keys, bool promptIsFree, float now)
        {
            var keyboard = Keyboard.current;
            var active = keys && keyboard != null && Cursor.lockState == CursorLockMode.Locked;
            _letGoFirst &= keyboard != null && keyboard.fKey.isPressed;
            var here = _missions.FindHold(feet, eye, now, MissionReach.IsInSight);
            IsAtStep = here >= 0;
            if (_missions.Holding >= 0)
            {
                if (here != _missions.Holding || !active && !BotHolds || active && !keyboard.fKey.isPressed)
                {
                    _missions.LetGo();
                }
                else
                {
                    _missions.Hold(here, now);
                }
            }
            else if (here >= 0 && active && promptIsFree && keyboard.fKey.isPressed && !_letGoFirst) // also when F just picked something up
            {
                _missions.Hold(here, now);
            }

            _holdPrompt = here >= 0 && keys && promptIsFree ? PromptOf(here) : string.Empty;
            return here;
        }

        private int _promptMission = -1, _promptStep = -1, _stayMission = -1, _stayStep = -1;
        private string _promptText = string.Empty, _stayText = string.Empty, _holdPrompt = string.Empty, _stayPrompt = string.Empty;

        private string PromptOf(int mission)
        {
            var step = _missions.StepOf(mission);
            if (mission != _promptMission || step != _promptStep)
            {
                (_promptMission, _promptStep) = (mission, step);
                _promptText = MissionWords.Hold(_missions.CurrentStep(mission));
            }

            return _promptText;
        }

        private void ShowPanel(int mission, Vector3 feet, float now)
        {
            var definition = _missions.Places.Catalog.Missions[mission];
            var step = _missions.StepOf(mission);
            var wait = _missions.WaitSeconds(mission, now);
            wait = wait > 90 ? (wait + 59) / 60 * 60 : wait; // the text changes with the minute
            if (mission != _shownMission || step != _shownStep || wait != _shownWait)
            {
                (_shownMission, _shownStep, _shownWait, _shownMetres) = (mission, step, wait, -1);
                _title.text = $"{definition.Title}   ({definition.Place})";
                _step.text = wait > 0 ? MissionWords.Wait(wait) : MissionWords.Step(definition, step);
            }

            var metres = wait > 0 ? -2 : Mathf.RoundToInt((_missions.CurrentPlace(mission) - feet).magnitude);
            if (metres != _shownMetres)
            {
                _shownMetres = metres;
                _distance.text = metres >= 0 ? MissionWords.Distance(metres) : string.Empty;
                _markerText.text = _distance.text;
            }

            Show(_panel, true);
        }

        private void ShowBar(int mission, float now)
        {
            var runs = _missions.Runs(mission);
            Show(_bar, runs);
            _stayPrompt = string.Empty;
            if (!runs)
            {
                return;
            }

            _barFill.anchorMax = new Vector2(_missions.Progress(mission, now), 1f);
            var step = _missions.CurrentStep(mission);
            if (step.Kind == MissionStepKind.Stay)
            {
                var index = _missions.StepOf(mission);
                if (mission != _stayMission || index != _stayStep)
                {
                    (_stayMission, _stayStep) = (mission, index);
                    _stayText = MissionWords.Stay(step);
                }

                _stayPrompt = _stayText;
            }
        }

        private void ShowMarker(int mission, Vector3 feet, Camera camera, float now)
        {
            var place = _missions.CurrentPlace(mission);
            var there = MissionReach.IsNear(feet, place, _missions.CurrentStep(mission).RadiusM);
            Show(_marker.gameObject, !there && _missions.WaitSeconds(mission, now) == 0);
            if (!there)
            {
                var view = camera.WorldToViewportPoint(place + Vector3.up * MarkerHeight);
                _marker.anchoredPosition = MarkerAt(view, _root.rect.size);
            }
        }

        /// <summary>Where the marker stands on the screen, from its middle. What is beside or behind the player is at the edge.</summary>
        public static Vector2 MarkerAt(Vector3 view, Vector2 screen)
        {
            var at = new Vector2((view.x - 0.5f) * screen.x, (view.y - 0.5f) * screen.y);
            var edge = screen * 0.5f - new Vector2(EdgeMargin, EdgeMargin);
            if (view.z <= 0f)
            {
                at = new Vector2(at.x > 0f ? -edge.x : edge.x, 0f); // behind: the picture is mirrored
            }

            return new Vector2(Mathf.Clamp(at.x, -edge.x, edge.x), Mathf.Clamp(at.y, -edge.y, edge.y));
        }

        private void OnStepDone(int mission, bool last)
        {
            _letGoFirst = true;
            GameAudio.PlayOwn(last ? "sfx.loot.open" : "sfx.loot.pickup");
            if (last)
            {
                (_noticeText, _noticeUntil) = (MissionWords.Finished, Time.unscaledTime + NoticeSeconds);
            }
        }

        private void Hide()
        {
            Show(_panel, false);
            Show(_bar, false);
            Show(_marker.gameObject, false);
            Set(_prompt, string.Empty);
        }

        private static Text Line(string name, RectTransform panel, Font font, int size, Color colour, float y)
        {
            var text = Label(name, panel, size, TextAnchor.UpperLeft, colour, font);
            var rect = text.rectTransform;
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(16f, y);
            rect.sizeDelta = new Vector2(-24f, size + 8f);
            return text;
        }

        private static void Set(Text text, string value)
        {
            if (!ReferenceEquals(text.text, value) && text.text != value)
            {
                text.text = value;
            }
        }

        private static void Show(GameObject go, bool active)
        {
            if (go.activeSelf != active)
            {
                go.SetActive(active);
            }
        }
    }
}
