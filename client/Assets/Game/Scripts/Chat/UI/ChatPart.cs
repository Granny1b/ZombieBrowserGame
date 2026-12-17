using System;
using Game.Net;
using Game.Net.Combat;
using Game.Player;
using Game.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using static Game.UI.HudBuilder;
using Object = UnityEngine.Object;

namespace Game.Chat.UI
{
    /// <summary>The keys of one frame, as far as the chat wants to know them.</summary>
    internal struct ChatKeys
    {
        /// <summary>Went down in this frame.</summary>
        public bool Enter, Escape, Tab;

        public bool EnterIsDown;

        /// <summary>Alt+Enter is the desktop's fullscreen.</summary>
        public bool Alt;

        public static ChatKeys Read()
        {
            var keyboard = Keyboard.current;
            if (keyboard == null)
            {
                return default;
            }

            return new ChatKeys
            {
                Alt = keyboard.altKey.isPressed,
                Enter = keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame,
                EnterIsDown = keyboard.enterKey.isPressed || keyboard.numpadEnterKey.isPressed,
                Escape = keyboard.escapeKey.wasPressedThisFrame,
                Tab = keyboard.tabKey.wasPressedThisFrame && !keyboard.altKey.isPressed && !keyboard.ctrlKey.isPressed,
            };
        }
    }

    /// <summary>
    /// The chat on the screen (ADR 016 C11): the newest lines at the bottom left, and the line to type in while it is open.
    /// Reads <see cref="ClientChat"/> only. The text field tells early in the frame what happened to it; that is kept and acted
    /// on in <see cref="Update"/>, as <see cref="GameScreens"/> wants it.
    /// </summary>
    public sealed class ChatPart : IHudPart, IGameScreen
    {
        internal const int Rows = 18;
        private const int ClosedRows = 8;
        private const float Left = 28f;
        private const float Bottom = 220f;
        private const float Width = 560f;
        private const float ClosedHeight = 230f;
        private const float OpenHeight = 430f;
        private const float FieldHeight = 46f;
        private const float Gap = 4f;
        private const float WidestName = 260f;
        private const string Cut = "...:";
        private const double FadeAfter = 10d;
        private const double FadeFor = 1.5d;

        private sealed class Row
        {
            public GameObject Root;
            public RectTransform Place;
            public CanvasGroup Group;
            public Text Name;
            public Text Text;
            public double At;
            public float Alpha;
        }

        private readonly ClientChat _chat;
        private readonly Row[] _rows = new Row[Rows];
        private HudContext _hud;
        private RectTransform _list;
        private GameObject _line; // the canvas of the text field, made when it is needed first
        private Text _channelLabel;
        private int _shownVersion = -1;
        private int _shownRows;
        private bool _shownOpen;
        private int _shownOwnId = -1;
        private float _shownScale;

        private ChatChannel _channel; // what the player chose
        private ChatChannel _shownChannel;
        private bool _dead;
        private string _draft = string.Empty;
        private string _submitted;
        private bool _cancelled;
        private bool _enterWasUp;
        private bool _hadMouse;
        private bool _closing;
        private int _focusedFrame;

        public ChatPart(ClientChat chat) => _chat = chat;

        internal UiTextField Field { get; private set; }

        internal bool IsOpen => ReferenceEquals(GameScreens.Current, this);

        /// <summary>Near waits while the player is dead, and is there again afterwards.</summary>
        internal ChatChannel Channel => _dead && _channel == ChatChannel.Near ? ChatChannel.All : _channel;

        internal RectTransform List => _list;

        /// <summary>The dead may write too, only not to those near them.</summary>
        public bool StaysWhenDead => true;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register() => HudParts.Register(() => new ChatPart(ClientChat.Local));

        public void Build(HudContext context)
        {
            _hud = context;
            _list = Rect("Lines", context.Under, Vector2.zero, Vector2.zero, new Vector2(Left, Bottom), new Vector2(Width, ClosedHeight));
            _list.gameObject.AddComponent<RectMask2D>();
            for (var i = 0; i < Rows; i++)
            {
                var place = Rect("Line", _list, Vector2.zero, Vector2.zero, Vector2.zero, new Vector2(Width, 20f));
                _rows[i] = new Row
                {
                    Root = place.gameObject,
                    Place = place,
                    Group = place.gameObject.AddComponent<CanvasGroup>(),
                    Name = Part("Name", place),
                    Text = Part("Text", place),
                    Alpha = 1f,
                };
                _rows[i].Name.horizontalOverflow = HorizontalWrapMode.Overflow;
                place.gameObject.SetActive(false);
            }

            Text Part(string name, RectTransform parent)
            {
                var label = Label(name, parent, 19, TextAnchor.UpperLeft, Color.white, context.Font);
                label.horizontalOverflow = HorizontalWrapMode.Wrap;
                label.rectTransform.anchorMin = label.rectTransform.anchorMax = label.rectTransform.pivot = new Vector2(0f, 1f);
                return label;
            }
        }

        public void Update(in HudFrame frame) => Step(frame, ChatKeys.Read(),
            NetServices.Session is { ClientState: NetConnectionState.Started }, Time.unscaledTimeAsDouble, Time.frameCount);

        internal void Step(in HudFrame frame, in ChatKeys keys, bool connected, double now, int frameCount)
        {
            var submitted = _submitted;
            var cancelled = _cancelled || keys.Escape;
            _submitted = null;
            _cancelled = false;
            _dead = !frame.IsAlive && ClientCombatEvents.LocalDead;
            if (!connected)
            {
                GameScreens.Close(this, false);
                _draft = string.Empty;
            }
            else if (IsOpen)
            {
                Write(keys, submitted, cancelled, now, frameCount);
            }
            else if (keys.Enter && !keys.Alt && GameScreens.Current == null && (frame.KeysAreFree || _dead && OthersAreClosed))
            {
                Open(frameCount);
            }

            Show(now);
        }

        private static bool OthersAreClosed => !PlayerInputSampler.ScreenOpen && !PlayerInputSampler.TypedThisFrame;

        private void Open(int frameCount)
        {
            if (Field == null)
            {
                BuildLine();
            }

            _hadMouse = Cursor.lockState == CursorLockMode.Locked;
            GameScreens.Open(this);
            UiEvents.Need(this, true);
            _line.SetActive(true);
            Field.text = _draft;
            _draft = string.Empty;
            _enterWasUp = false;
            ShowChannel();
            Focus(frameCount);
        }

        private void Write(in ChatKeys keys, string submitted, bool cancelled, double now, int frameCount)
        {
            // The Enter that opened it is often still down, and a browser repeats it.
            var repeated = !_enterWasUp;
            _enterWasUp |= !keys.EnterIsDown;
            if (submitted != null && !repeated && !keys.Alt)
            {
                var result = _chat.Send(Channel, submitted, now);
                if (result == ChatSendResult.Sent || result == ChatSendResult.Empty)
                {
                    CloseIt();
                    return;
                }

                _chat.Tell(result == ChatSendResult.TooFast ? ChatNotice.TooFast : ChatNotice.NotSent, now);
            }
            else if (cancelled)
            {
                CloseIt();
                return;
            }

            if (keys.Tab)
            {
                _channel = Next(Channel, _dead);
            }

            if (_shownChannel != Channel) // also by a death or a new life
            {
                ShowChannel();
            }

            // A click beside it, or an Enter that sent nothing, took the focus away. It needs a frame to come back.
            if (!Field.isFocused && frameCount - _focusedFrame > 2 || submitted != null)
            {
                Focus(frameCount);
            }
        }

        internal static ChatChannel Next(ChatChannel channel, bool dead)
        {
            switch (channel)
            {
                case ChatChannel.All: return dead ? ChatChannel.Party : ChatChannel.Near;
                case ChatChannel.Near: return ChatChannel.Party;
                default: return ChatChannel.All;
            }
        }

        private void Focus(int frameCount)
        {
            _focusedFrame = frameCount;
            Field.ActivateInputField();
        }

        private void CloseIt()
        {
            _closing = true;
            GameScreens.Close(this, _hadMouse);
        }

        /// <summary>Not closed by the player: what they were writing is there again next time.</summary>
        public void OnClosed()
        {
            _draft = _closing || Field == null ? string.Empty : Field.text;
            _closing = false;
            _submitted = null;
            _cancelled = false;
            if (_line != null)
            {
                _line.SetActive(false);
            }

            UiEvents.Need(this, false);
        }

        public void Dispose()
        {
            GameScreens.Close(this, false);
            UiEvents.Need(this, false);
            if (_line != null)
            {
                Object.Destroy(_line);
            }
        }

        private void BuildLine()
        {
            _line = UiKit.Canvas("ChatLine", 20, _hud.Over).gameObject;
            var back = Img("Back", _line.transform, new Color(0f, 0f, 0f, 0.6f));
            Corner(back.rectTransform, Left - 12f, Bottom - FieldHeight - 34f, Width + 24f, OpenHeight + FieldHeight + 46f);
            _channelLabel = Label("Channel", _line.transform, 21, TextAnchor.MiddleLeft, Color.white, _hud.Font);
            Corner(_channelLabel.rectTransform, Left, Bottom - FieldHeight - 4f, 70f, FieldHeight);
            Field = UiKit.Field("Text", _line.transform, "Write to the others", string.Empty, ChatRules.MaxCharacters, _hud.Font);
            Corner((RectTransform)Field.transform, Left + 74f, Bottom - FieldHeight - 4f, Width - 74f, FieldHeight);
            Field.onValidateInput = (_, _, letter) => char.IsControl(letter) ? ' ' : letter; // pasted line breaks
            Field.Submitted += value => _submitted ??= value;
            Field.Cancelled += () => _cancelled = true;
            var help = Label("Help", _line.transform, 16, TextAnchor.MiddleLeft, UiKit.Quiet, _hud.Font);
            Corner(help.rectTransform, Left, Bottom - FieldHeight - 30f, Width, 24f);
            help.text = ChatTexts.Help;
        }

        private static void Corner(RectTransform rect, float x, float y, float width, float height)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.zero;
            UiKit.Place(rect, x, y, width, height);
        }

        private void ShowChannel()
        {
            _shownChannel = Channel;
            _channelLabel.text = ChatTexts.ChannelName(_shownChannel);
            _channelLabel.color = ChatTexts.ChannelColour(_shownChannel);
        }

        // ------------------------------------------------------------------ the lines

        private void Show(double now)
        {
            var open = IsOpen;
            var ownId = _chat.OwnId;
            var scale = _list.lossyScale.y; // in a window of another size the same text breaks elsewhere
            if (_shownVersion != _chat.Version || _shownOpen != open || _shownOwnId != ownId || _shownScale != scale)
            {
                _shownVersion = _chat.Version;
                _shownOpen = open;
                _shownOwnId = ownId;
                _shownScale = scale;
                _list.SetParent(open ? _line.transform : _hud.Under, false); // above the dark field, or below the inventory
                _list.sizeDelta = new Vector2(Width, open ? OpenHeight : ClosedHeight);
                Arrange(open ? Rows : ClosedRows, open ? OpenHeight : ClosedHeight);
            }

            for (var i = 0; i < _shownRows; i++)
            {
                var row = _rows[i];
                var alpha = open ? 1f : Mathf.Clamp01((float)((row.At + FadeAfter + FadeFor - now) / FadeFor));
                if (alpha != row.Alpha)
                {
                    row.Alpha = alpha;
                    row.Group.alpha = alpha;
                }
            }
        }

        /// <summary>The newest at the bottom, as many as fit. The text stands beside the name, also in its second line (C6).</summary>
        private void Arrange(int most, float height)
        {
            var y = 0f;
            var shown = 0;
            while (shown < most && shown < _chat.Count)
            {
                ref readonly var entry = ref _chat[_chat.Count - 1 - shown];
                var row = _rows[shown];
                row.At = entry.At;
                row.Root.SetActive(true);
                var x = 0f;
                if (entry.Notice == ChatNotice.None)
                {
                    row.Name.text = ChatTexts.From(entry, _shownOwnId);
                    Shorten(row.Name);
                    row.Name.color = entry.Writer == _shownOwnId ? ChatTexts.Own : ChatTexts.ChannelColour(entry.Channel);
                    row.Text.text = entry.Text;
                    row.Text.color = Color.white;
                    x = row.Name.preferredWidth;
                    row.Name.rectTransform.sizeDelta = new Vector2(x, 24f);
                    x += 8f;
                }
                else
                {
                    row.Name.text = string.Empty;
                    row.Text.text = ChatTexts.Of(entry.Notice);
                    row.Text.color = UiKit.Amber;
                }

                var text = row.Text.rectTransform;
                text.anchoredPosition = new Vector2(x, 0f);
                text.sizeDelta = new Vector2(Width - x, 24f); // the width first: the height depends on it
                var high = Mathf.Ceil(Mathf.Max(row.Text.preferredHeight, 22f));
                if (shown > 0 && y + high > height)
                {
                    row.Root.SetActive(false); // half a line has no name
                    break;
                }

                shown++;
                text.sizeDelta = new Vector2(Width - x, high);
                row.Place.anchoredPosition = new Vector2(0f, y);
                row.Place.sizeDelta = new Vector2(Width, high);
                y += high + Gap;
            }

            for (var i = shown; i < _shownRows; i++)
            {
                _rows[i].Root.SetActive(false);
            }

            _shownRows = shown;
        }

        // The widest names there can be would leave no room for the text.
        private static void Shorten(Text name)
        {
            while (name.preferredWidth > WidestName)
            {
                name.text = name.text.Substring(0, name.text.Length - (name.text.EndsWith(Cut, StringComparison.Ordinal) ? Cut.Length + 1 : 1)) + Cut;
            }
        }
    }
}
