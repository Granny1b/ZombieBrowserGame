using System;
using Game.Account;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.Reports;
using Game.Core;
using Game.Net;
using Game.Player;
using Game.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using static Game.UI.HudBuilder;
using static Game.UI.UiKit;

namespace Game.Reports
{
    /// <summary>
    /// F8, or the button of the pause menu: a bug report (ADR 041). The picture is taken first, then the player sees it, writes
    /// a sentence and sends both, or leaves the picture out. Nothing is sent, and no picture is taken, without that.
    /// It has a canvas of its own over everything, because it opens in the menu, in the game and over other screens. Opens and
    /// closes late in the frame, like <see cref="GameScreens"/>.
    /// </summary>
    public sealed class ReportScreen : MonoBehaviour, IReportScreen
    {
        internal const string About =
            "This goes to the makers of the game: your text, this picture if you leave it on, where you are in the game, your " +
            "graphics card and browser, and the last messages of the game's log. Your password is never in it.";

        internal const string Thanks = "Thank you. Your report has arrived.";

        internal const string TryWithout = "No answer. It may work without the picture.";

        /// <summary>A picture is up to 400 KB on the way: on a slow line that takes longer than any other call may.</summary>
        internal const float UploadSeconds = 60f;

        private const float FrameRateSeconds = 1f;

        /// <summary>Takes a picture of the screen: says when it is taken, and later what it is.</summary>
        internal delegate void Camera(Action taken, Action<byte[], Texture2D> ready);

        private AccountClient _account;
        private Func<ClientJoin> _join;
        private Camera _camera;
        private Font _font;
        private GameObject _canvasRoot;
        private RectTransform _content;
        private RawImage _preview;
        private Text _previewSays;
        private Text _tick;
        private Text _says;
        private Button _send;

        private bool _isTaking;
        private bool _isSending;
        private bool _isDone;
        private bool _wantsToClose; // clicks come early in the frame
        private int _shot; // numbers the pictures: a late one is not for the next report
        private GameObject[] _hidden = Array.Empty<GameObject>();
        private string _text = string.Empty; // stays when the screen is closed without sending
        private string _textOf = string.Empty; // the account that wrote it
        private bool _withPicture;
        private bool _pictureIsReady;
        private byte[] _jpg;
        private Texture2D _picture;
        private ReportRequest _facts;
        private float _frameRate;
        private float _frameSeconds;
        private int _frames;

        public bool IsOpen { get; private set; }

        public bool CanOpen => _account != null && _account.State == AccountState.LoggedIn && !IsOpen && !_isTaking && !_isSending;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Listen() =>
            LogRing.Listen(GameInfo.IsDedicatedServer || Application.isBatchMode ? null : new LogRing(ReportCleaner.Clean));

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (GameInfo.IsDedicatedServer || Application.isBatchMode)
            {
                return;
            }

            var go = new GameObject(nameof(ReportScreen));
            DontDestroyOnLoad(go);
            go.AddComponent<ReportScreen>();
        }

        private void Start()
        {
            if (AccountHost.Active == null || NetServices.Launch is { Mode: LaunchMode.Bot })
            {
                Destroy(gameObject); // nobody would take a report
                return;
            }

            Use(AccountHost.Active, () => NetServices.Join, (taken, ready) => StartCoroutine(ReportPicture.Take(taken, ready)));
        }

        internal void Use(AccountClient account, Func<ClientJoin> join, Camera camera)
        {
            (_account, _join, _camera) = (account, join, camera);
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            _canvasRoot = UiKit.Canvas("Canvas", 70, transform).gameObject; // the menu has 50, the settings 60
            var shade = Img("Shade", _canvasRoot.transform, new Color(0.02f, 0.03f, 0.03f, 0.62f));
            shade.raycastTarget = true;
            Stretch(shade.rectTransform, 0f);
            _canvasRoot.SetActive(false);
            AccountMenu.Report = this;
        }

        private void OnDestroy()
        {
            if (ReferenceEquals(AccountMenu.Report, this))
            {
                AccountMenu.Report = null;
            }

            HideForPicture(false);
            DropPicture();
            PlayerInputSampler.SetScreen(this, false);
            UiEvents.Need(this, false);
        }

        // ------------------------------------------------------------------ every frame

        private void LateUpdate()
        {
            if (_account == null)
            {
                return;
            }

            _frames++;
            _frameSeconds += Time.unscaledDeltaTime;
            if (_frameSeconds >= FrameRateSeconds)
            {
                (_frameRate, _frames, _frameSeconds) = (_frames / _frameSeconds, 0, 0f);
            }

            var keyboard = Keyboard.current;
            Step(keyboard != null && keyboard.f8Key.wasPressedThisFrame, keyboard != null && keyboard.escapeKey.wasPressedThisFrame);
        }

        internal void Step(bool key, bool escape)
        {
            if (IsOpen)
            {
                if (escape || _wantsToClose)
                {
                    Close();
                }
            }
            else if (key && !PlayerInputSampler.TypedThisFrame)
            {
                Open(null);
            }
        }

        /// <inheritdoc/>
        public void Open(GameObject without)
        {
            if (!CanOpen)
            {
                return;
            }

            if (_textOf != _account.AccountId)
            {
                (_text, _textOf) = (string.Empty, _account.AccountId);
            }

            _isTaking = true;
            _facts = ReportFacts.Now(_account, _join(), _frameRate);
            var chat = ReportPicture.Chat();
            _hidden = new GameObject[chat.Length + 1];
            chat.CopyTo(_hidden, 1);
            _hidden[0] = without;
            HideForPicture(true);
            DropPicture();
            var shot = ++_shot;
            _camera(Show, (jpg, picture) => Ready(shot, jpg, picture));
        }

        private void HideForPicture(bool hide)
        {
            foreach (var part in _hidden)
            {
                ReportPicture.Hide(part, hide);
            }

            if (!hide)
            {
                _hidden = Array.Empty<GameObject>();
            }
        }

        private void DropPicture()
        {
            (_jpg, _pictureIsReady) = (null, false);
            if (_picture != null)
            {
                if (Application.isPlaying) Destroy(_picture);
                else DestroyImmediate(_picture);
                _picture = null;
            }
        }

        private void Show()
        {
            HideForPicture(false);
            GameScreens.Close(GameScreens.Current, false); // the inventory reads the mouse by itself and would take the clicks
            (_isTaking, IsOpen, _isDone, _wantsToClose, _withPicture) = (false, true, false, false, true);
            PlayerInputSampler.SetScreen(this, true);
            UiEvents.Need(this, true);
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            _canvasRoot.SetActive(true);
            Draw();
        }

        private void Ready(int shot, byte[] jpg, Texture2D picture)
        {
            if (shot != _shot || !IsOpen && !_isTaking)
            {
                if (picture != null)
                {
                    if (Application.isPlaying) Destroy(picture);
                    else DestroyImmediate(picture);
                }

                return;
            }

            (_jpg, _picture, _pictureIsReady) = (ReportPicture.Fits(jpg) ? jpg : null, picture, true);
            Refresh();
        }

        private void Close()
        {
            IsOpen = _wantsToClose = false;
            _shot++;
            DropPicture();
            _canvasRoot.SetActive(false);
            PlayerInputSampler.SetScreen(this, false);
            UiEvents.Need(this, false);
            if (!PlayerInputSampler.ScreenOpen && NetServices.LocalPlayer != null) // not over the pause menu
            {
                Cursor.lockState = CursorLockMode.Locked; // the key or button coming up is what a browser waits for
                Cursor.visible = false;
            }
        }

        // ------------------------------------------------------------------ sending

        private void Send()
        {
            if (_isSending || _isDone)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(_text))
            {
                Say("Write in a sentence what went wrong.");
                return;
            }

            if (_withPicture && !_pictureIsReady)
            {
                return; // nobody sends what they have not seen
            }

            _isSending = true;
            Say("One moment...");
            Refresh();
            var request = ReportFacts.With(_facts, _text, _withPicture ? _jpg : null);
            _account.Send<ReportResponse>(true, ApiRoutes.Reports, request, (answer, code) =>
            {
                _isSending = false;
                if (answer != null)
                {
                    _text = string.Empty;
                    _isDone = true;
                }

                if (this == null || !IsOpen)
                {
                    return;
                }

                if (_isDone)
                {
                    Draw();
                }
                else
                {
                    Say(code == ApiErrorCodes.TooManyRequests ? "You have sent several reports already. Try again later."
                        : code == AccountClient.NoAnswer && request.picture.Length > 0 ? TryWithout
                        : MenuText.Of(code));
                    Refresh();
                }
            }, UploadSeconds);
        }

        private void Say(string text)
        {
            if (_says != null)
            {
                _says.text = text;
            }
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

            (_preview, _previewSays, _tick, _says, _send) = (null, null, null, null, null);
            _content = Rect("Page", _canvasRoot.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            var solid = new Color(Panel.r, Panel.g, Panel.b, 1f);
            if (_isDone)
            {
                Place(Img("Box", _content, solid).rectTransform, 0f, 0f, 760f, 260f);
                Write(Thanks, 0f, 50f, 700f, 50f, 26, Color.white, TextAnchor.MiddleCenter);
                Back(0f, -55f);
                return;
            }

            Place(Img("Box", _content, solid).rectTransform, 0f, 0f, 1240f, 660f);
            Write("REPORT A PROBLEM", 0f, 280f, 1160f, 50f, 34, Color.white);
            Write("What went wrong? A sentence is enough.", -300f, 220f, 560f, 40f, 22, Color.white);
            var field = UiKit.Field("Report", _content, "Write here", _text, ReportRules.MaxTextLength, _font, isTall: true);
            Place((RectTransform)field.transform, -300f, 45f, 560f, 300f);
            field.onValueChanged.AddListener(value =>
            {
                if (!field.wasCanceled) // Escape closes the screen; what was written stays for the next time
                {
                    _text = value;
                }
            });

            Place(Img("Frame", _content, Color.black).rectTransform, 300f, 65f, 560f, 315f);
            _preview = Rect("Preview", _content, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero).gameObject.AddComponent<RawImage>();
            _preview.raycastTarget = false;
            _previewSays = Write(string.Empty, 300f, 65f, 520f, 80f, 22, Color.white, TextAnchor.MiddleCenter);
            var box = UiKit.Button(string.Empty, _content, Raised, _font, () =>
            {
                _withPicture = !_withPicture;
                Refresh();
            });
            box.name = "Picture";
            Place((RectTransform)box.transform, 40f, -125f, 40f, 40f);
            _tick = box.GetComponentInChildren<Text>();
            Write("Send this picture too", 330f, -125f, 500f, 40f, 22, Color.white);
            var about = Write(About, 0f, -190f, 1160f, 60f, 18, Quiet);
            about.horizontalOverflow = HorizontalWrapMode.Wrap;
            _send = UiKit.Button("Send", _content, Main, _font, Send);
            Place((RectTransform)_send.transform, -480f, -275f, 200f, 54f);
            Back(-260f, -275f);
            _says = Write(string.Empty, 220f, -275f, 720f, 54f, 22, Amber);
            Refresh();
            field.ActivateInputField();
        }

        private void Refresh()
        {
            if (_preview == null)
            {
                return;
            }

            _preview.texture = _picture;
            _preview.enabled = _picture != null;
            if (_picture != null)
            {
                var scale = Mathf.Min(560f / _picture.width, 315f / _picture.height);
                Place(_preview.rectTransform, 300f, 65f, _picture.width * scale, _picture.height * scale);
            }

            var has = _jpg != null;
            _preview.color = _withPicture ? Color.white : new Color(1f, 1f, 1f, 0.15f);
            _previewSays.text = !_pictureIsReady ? "One moment..." : !has ? "There is no picture. Your text is enough." : _withPicture ? string.Empty : "The picture is not sent.";
            _tick.text = _withPicture && (has || !_pictureIsReady) ? "X" : string.Empty;
            _send.interactable = !_isSending && (!_withPicture || _pictureIsReady);
        }

        private Text Write(string text, float x, float y, float width, float height, int size, Color colour, TextAnchor alignment = TextAnchor.MiddleLeft)
        {
            var label = Label("Line", _content, size, alignment, colour, _font);
            Place(label.rectTransform, x, y, width, height);
            label.text = text;
            return label;
        }

        /// <summary>On button down: then the button coming up gives the mouse back to the game in a browser.</summary>
        private void Back(float x, float y)
        {
            var button = UiKit.Button("Back", _content, Plain, _font, () => _wantsToClose = true);
            Place((RectTransform)button.transform, x, y, 200f, 54f);
            button.gameObject.AddComponent<PressWatch>().Pressed = () => _wantsToClose = true;
        }

        private sealed class PressWatch : MonoBehaviour, IPointerDownHandler
        {
            public Action Pressed;

            public void OnPointerDown(PointerEventData eventData) => Pressed();
        }
    }
}
