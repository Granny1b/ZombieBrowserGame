using System;
using Game.Core;
using Game.Player;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using static Game.UI.HudBuilder;
using static Game.UI.UiKit;

namespace Game.UI
{
    /// <summary>
    /// The player's settings (ADR 035), over the menu or over the paused game. It has a canvas of its own, because it opens
    /// from games without accounts too. What is changed counts at once and is stored at once; there is no "save".
    /// </summary>
    public sealed class SettingsScreen : MonoBehaviour
    {
        private const float Left = -345f;
        private const float Right = 415f;

        // Only what this build really reads: the keys are in about twelve files and cannot be chosen yet.
        private static readonly string[] Keys =
        {
            "W A S D", "Walk",
            "Shift", "Run (hold)",
            "Left Alt", "Walk slowly, on and off",
            "Space", "Jump, climb over",
            "C", "Crouch, on and off",
            "Left mouse", "Shoot, strike",
            "Right mouse", "Aim (hold)",
            "Mouse wheel", "Next weapon; closer and farther in a scope",
            "1 2 3 4", "Choose a weapon",
            "R", "Reload",
            "B", "Single shots, automatic",
            "V", "Look your weapon over",
            "Q", "Look over the other shoulder",
            "F", "Take, open, talk; hold it for missions",
            "G", "Drop the weapon in your hands",
            "5 6 7 8", "Bandage, medkit, food, drink",
            "Tab or I", "Backpack",
            "M", "Map",
            "P", "Friends and party",
            "Enter", "Chat",
            "Y / N", "Answer a trade",
            "F8", "Report a problem",
            "Esc", "Free the mouse, pause",
        };

        private static SettingsScreen _screen;

        private Font _font;
        private GameObject _canvasRoot;
        private Image _shade;
        private RectTransform _content;
        private bool _isOpen;
        private bool _wants; // clicks come early in the frame, and the menu must still see its Escape
        private int _closedFrame = -1;
        private bool _fullScreen; // what was asked for: the window changes only at the end of the frame, or not at all
        private bool _seenFullScreen;

        public static bool IsOpen => _screen != null && _screen._isOpen;

        /// <summary>An Escape in this frame is, or was, for the settings.</summary>
        public static bool HasEscape => _screen != null && (_screen._isOpen || _screen._closedFrame == Time.frameCount);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => _screen = null;

        public static void Open()
        {
            if (_screen == null)
            {
                _screen = new GameObject(nameof(SettingsScreen)).AddComponent<SettingsScreen>();
                if (Application.isPlaying)
                {
                    DontDestroyOnLoad(_screen.gameObject);
                }

                _screen.Build();
            }

            _screen._wants = true;
            _screen.Step(false);
        }

        /// <summary>Whoever is under it goes away.</summary>
        public static void Close()
        {
            if (_screen != null)
            {
                _screen._wants = false;
                _screen.Step(false);
            }
        }

        private void Build()
        {
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            _canvasRoot = UiKit.Canvas("Canvas", 60, transform).gameObject; // the menu has 50
            _shade = Img("Shade", _canvasRoot.transform, Color.black);
            _shade.raycastTarget = true;
            Stretch(_shade.rectTransform, 0f);
            _canvasRoot.SetActive(false);
        }

        private void Update()
        {
            var keyboard = Keyboard.current;
            Step(keyboard != null && keyboard.escapeKey.wasPressedThisFrame);
            Window(Screen.fullScreen);
        }

        internal void Step(bool escape)
        {
            _wants &= !escape || AccountMenu.Report is { IsOpen: true }; // then it is for the report on top
            if (_wants == _isOpen)
            {
                return;
            }

            _isOpen = _wants;
            _closedFrame = _isOpen ? -1 : Time.frameCount;
            PlayerInputSampler.SetScreen(this, _isOpen);
            UiEvents.Need(this, _isOpen);
            _canvasRoot.SetActive(_isOpen);
            if (_isOpen)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
                _fullScreen = _seenFullScreen = Screen.fullScreen;
                Draw();
            }
        }

        /// <summary>The window has changed, by this page or by Alt+Enter: the page says what is true.</summary>
        internal void Window(bool isFull)
        {
            if (isFull == _seenFullScreen)
            {
                return;
            }

            _seenFullScreen = isFull;
            if (isFull != _fullScreen)
            {
                _fullScreen = isFull;
                if (_isOpen)
                {
                    Draw();
                }
            }
        }

        private void OnDestroy()
        {
            PlayerInputSampler.SetScreen(this, false);
            UiEvents.Need(this, false);
        }

        // ------------------------------------------------------------------ the page

        private void Draw()
        {
            if (_content != null)
            {
                _content.gameObject.SetActive(false); // it is there until the end of the frame
                if (Application.isPlaying) Destroy(_content.gameObject);
                else DestroyImmediate(_content.gameObject);
            }

            // In the game one sees behind it what the picture settings do.
            _shade.color = Game.Net.NetServices.LocalPlayer != null ? new Color(0.02f, 0.03f, 0.03f, 0.25f) : new Color(0.03f, 0.04f, 0.04f, 1f);
            _content = Rect("Page", _canvasRoot.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            var settings = GameSettings.Active;
            var isDesktop = Application.platform != RuntimePlatform.WebGLPlayer;

            Place(Img("Box", _content, new Color(Panel.r, Panel.g, Panel.b, 1f)).rectTransform, 0f, 0f, 1640f, 940f); // the pause menu is behind it
            Say("SETTINGS", Left, 415f, 700f, 34, Color.white);
            var y = 345f;
            Bar("Mouse speed", 1, 40, Mathf.RoundToInt(settings.mouseSpeed * 10f), v => (v * 0.1f).ToString("0.0"), v => GameSettings.Change(s => s.mouseSpeed = v * 0.1f));
            Bar("Mouse speed in a scope", 1, 40, Mathf.RoundToInt(settings.scopeSpeed * 10f), v => (v * 0.1f).ToString("0.0"), v => GameSettings.Change(s => s.scopeSpeed = v * 0.1f));
            Switch("Mouse up looks down", settings.invert, on => GameSettings.Change(s => s.invert = on));
            Bar("Volume", 0, 20, Mathf.RoundToInt(settings.volume * 20f), v => v * 5 + " %", v => GameSettings.Change(s => s.volume = v * 0.05f));
            y -= 14f;
            Say("Picture", Left - 185f, y, 330f, 22, Color.white);
            Level("Low", PictureLevel.Low, -145f);
            Level("Medium", PictureLevel.Medium, 0f);
            Level("High", PictureLevel.High, 145f);
            y -= 44f;
            Say(settings.Picture switch
            {
                PictureLevel.Low => "For slow computers: softer, less detail far away.",
                PictureLevel.High => "For fast computers: sharper, more detail far away.",
                _ => "The picture the game was made with.",
            }, Left + 165f, y, 440f, 18, Quiet);
            y -= 48f;
            Bar("Sharpness", GameSettings.SharpnessLeast / 5, GameSettings.SharpnessMost / 5, Mathf.RoundToInt(PictureSettings.Sharpness * 0.2f), v => v * 5 + " %",
                v => GameSettings.Change(s => s.sharpness = v * 5));
            Switch("Screen effects", settings.screenEffects, on => GameSettings.Change(s => s.screenEffects = on));
            Switch("Show the frame rate", settings.showFrameRate, on => GameSettings.Change(s => s.showFrameRate = on));
            if (isDesktop)
            {
                Switch("Full screen", _fullScreen, on => Screen.fullScreen = _fullScreen = on);
                Switch("Wait for the screen (vsync)", settings.vsync, on => GameSettings.Change(s => s.vsync = on));
            }

            Push("Back", Left - 250f, -415f, 200f, Main, Close);
            Push("Reset", Left - 30f, -415f, 200f, Plain, () =>
            {
                GameSettings.Reset();
                Draw();
            });
            Say("Kept on this computer only.", Left + 255f, -415f, 330f, 18, Quiet);
            DrawKeys(isDesktop);

            void Bar(string text, int least, int most, int value, Func<int, string> words, Action<int> changed)
            {
                Say(text, Left - 185f, y, 330f, 22, Color.white);
                var says = Say(words(value), Left + 330f, y, 110f, 22, Color.white);
                Place((RectTransform)UiKit.Slider(text, _content, least, most, value, v =>
                {
                    says.text = words(v);
                    changed(v);
                }).transform, Left + 105f, y, 320f, 40f);
                y -= 58f;
            }

            void Switch(string text, bool isOn, Action<bool> changed)
            {
                Say(text, Left - 185f, y, 330f, 22, Color.white);
                Push(isOn ? "On" : "Off", Left + 5f, y, 120f, isOn ? Main : Plain, () =>
                {
                    changed(!isOn);
                    Draw();
                }).name = text;
                y -= 58f;
            }

            void Level(string text, PictureLevel level, float x) => Push(text, Left + 15f + 145f + x, y, 135f, settings.Picture == level ? Main : Plain, () =>
            {
                GameSettings.Change(s => (s.picture, s.sharpness) = ((int)level, 0)); // each level has its own sharpness
                Draw();
            });
        }

        private void DrawKeys(bool isDesktop)
        {
            Say("KEYS", Right, 415f, 700f, 34, Color.white);
            var y = 355f;
            for (var i = 0; i < Keys.Length; i += 2)
            {
                Say(isDesktop && Keys[i] == "C" ? "C or Ctrl" : Keys[i], Right - 260f, y, 180f, 20, Amber);
                Say(Keys[i + 1], Right + 90f, y, 500f, 20, Color.white);
                y -= 36f;
            }
        }

        private Text Say(string text, float x, float y, float width, int size, Color colour)
        {
            var label = Label("Line", _content, size, TextAnchor.MiddleLeft, colour, _font);
            Place(label.rectTransform, x, y, width, 40f);
            label.text = text;
            return label;
        }

        private Button Push(string text, float x, float y, float width, Color colour, Action action)
        {
            var button = UiKit.Button(text, _content, colour, _font, action);
            Place((RectTransform)button.transform, x, y, width, 46f);
            return button;
        }
    }
}
