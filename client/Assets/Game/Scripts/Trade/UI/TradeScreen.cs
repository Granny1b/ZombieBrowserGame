using System;
using System.Collections.Generic;
using Game.Core;
using Game.Inventory;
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

namespace Game.Trade.UI
{
    /// <summary>
    /// Trade between players (ADR 021): F near another player in a safe zone asks, the one asked answers with a key, and
    /// while they trade this screen shows both sides. The client only asks: what is on the table, the number of the offer
    /// and whether it was handed over is the server's word.
    /// </summary>
    public sealed class TradeScreen : IHudPart, IInteraction, IGameScreen
    {
        private const float AskMetres = 3f;
        private const float NoticeSeconds = 5f;
        private const float Width = 1400f;
        private const float Height = 760f;
        private const float RowHeight = 40f;
        private const int BackpackRows = 12;

        private readonly ClientInventory _inventory;
        private readonly TradeTable _table = new TradeTable();
        private readonly TradeOthers _others = new TradeOthers();
        private readonly List<Row> _backpack = new List<Row>();
        private readonly List<Row> _mine = new List<Row>();
        private readonly List<Row> _theirs = new List<Row>();
        private readonly List<uint> _offerable = new List<uint>();
        private Canvas _canvas;
        private Text _title;
        private Text _state;
        private Text _theirsTitle;
        private Button _confirm;
        private Text _confirmText;
        private Text _line;
        private Text _panelLine;
        private Text _backpackTitle;
        private GameObject _cancel;
        private Text _hint;
        private int _firstRow;
        private bool _leftOpen;
        private bool _over; // open, but the trade has ended: its result stays until Escape
        private bool _cancelSent;
        private string _result = string.Empty;
        private int _questionFor = -2;
        private string _questionName;
        private string _question = string.Empty;
        private int _askingFor = -2;
        private string _askingName;
        private string _asking = string.Empty;
        private string _prompt = string.Empty;
        private int _near = -1;
        private int _promptedFor = -2;
        private int _shownVersion = -1;
        private bool _cancelAsked;
        private bool _confirmAsked;
        private float _openedAt;
        private string _notice = string.Empty;
        private float _noticeUntil;

        private sealed class Row
        {
            public Text Text;
            public Button Button;
            public uint Handle;
        }

        public TradeScreen(ClientInventory inventory)
        {
            _inventory = inventory;
            _inventory.TradeEnded += OnEnded;
            _inventory.Answered += OnAnswered;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Install()
        {
            if (!GameInfo.IsDedicatedServer)
            {
                HudParts.Register(() => new TradeScreen(ClientInventory.Local));
            }
        }

        public bool IsOpen => ReferenceEquals(GameScreens.Current, this);

        internal TradeTable Table => _table;

        internal string Line => _line != null ? _line.text : string.Empty;

        private string PartnerName(int clientId) => TradeWords.NameOf(ClientPlayers.NameOf(clientId), clientId);

        // ------------------------------------------------------------------ the F key

        public bool TryOffer(in HudFrame frame, out string prompt, out float metres)
        {
            prompt = string.Empty;
            metres = 0f;
            var trade = _inventory.Trade;
            if (frame.Motor == null || TradePartners.Finder == null || trade.IsTrading || trade.Asking >= 0 || trade.AskedBy >= 0)
            {
                return false;
            }

            var feet = frame.Motor.State.Position;
            if (!MapInfo.IsSafe(feet) || !TradePartners.Finder.TryFindNearest(feet, AskMetres, out _near, out metres))
            {
                return false;
            }

            if (_near != _promptedFor)
            {
                _promptedFor = _near;
                _prompt = TradeWords.Prompt(PartnerName(_near));
            }

            prompt = _prompt;
            return true;
        }

        public void Press(in HudFrame frame)
        {
            if (_near >= 0)
            {
                _inventory.RequestTrade(InventoryRequestKind.TradeAsk, (uint)_near);
            }
        }

        // ------------------------------------------------------------------ every frame

        public void Update(in HudFrame frame)
        {
            var trade = _inventory.Trade;
            _others.Look(trade, _inventory.TradeVersion);
            if (!trade.IsTrading)
            {
                _leftOpen = false;
            }

            if (TradeScreenRules.Opens(trade.IsTrading, IsOpen, _leftOpen, frame.IsAlive, PlayerInputSampler.ScreenOpen,
                    GameScreens.Current != null))
            {
                Open(frame.Now);
            }
            else if (IsOpen && trade.IsTrading && _over)
            {
                Begin(frame.Now); // a new trade while the result of the last one was shown
            }
            else if (IsOpen && !trade.IsTrading && !_over)
            {
                ShowOver(); // never closes by itself: a browser would not give the mouse back to the game
            }

            if (IsOpen)
            {
                UpdateOpen(frame);
            }

            if (!IsOpen || _over)
            {
                Answer(frame);
            }

            ShowLine(frame.Now);
        }

        /// <summary>The question of another player: Y or 9, N or 0, or Shift + N.</summary>
        private void Answer(in HudFrame frame)
        {
            var trade = _inventory.Trade;
            var keyboard = Keyboard.current;
            if (keyboard == null || !TradeScreenRules.MayAnswer(trade.AskedBy >= 0, frame.IsAlive, frame.KeysAreFree,
                    GameScreens.Current != null, PlayerInputSampler.TypedThisFrame))
            {
                return;
            }

            // Ctrl + 9 and Ctrl + 0 belong to the browser.
            var digits = !keyboard.ctrlKey.isPressed && !keyboard.altKey.isPressed;
            var answer = TradeScreenRules.AnswerOf(
                LetterKeys.Find(keyboard.allKeys, "Y", keyboard.yKey).wasPressedThisFrame,
                LetterKeys.Find(keyboard.allKeys, "N", keyboard.nKey).wasPressedThisFrame,
                digits && keyboard.digit9Key.wasPressedThisFrame, digits && keyboard.digit0Key.wasPressedThisFrame,
                keyboard.shiftKey.isPressed);
            if (answer != null)
            {
                _inventory.RequestTrade(InventoryRequestKind.TradeAnswer, (uint)trade.AskedBy, (int)answer.Value);
            }
        }

        private void ShowLine(float now)
        {
            var trade = _inventory.Trade;
            var notice = now < _noticeUntil ? _notice : null;
            var question = trade.AskedBy >= 0 ? Question(trade.AskedBy) : null;

            // While the panel is open it covers the line: what it would say is shown inside the panel then.
            var under = IsOpen ? string.Empty
                : notice ?? question ?? (trade.Asking >= 0 ? Asking(trade.Asking) : string.Empty);
            if (_line.text != under)
            {
                _line.text = under;
            }

            var inside = !IsOpen ? string.Empty : notice ?? (_over ? question ?? _result : string.Empty);
            if (_panelLine.text != inside)
            {
                _panelLine.text = inside;
            }
        }

        // Built again only when the player or the name changes (a name may arrive late; client numbers are used again).
        private string Question(int clientId)
        {
            var name = ClientPlayers.NameOf(clientId);
            if (_questionFor != clientId || !ReferenceEquals(_questionName, name))
            {
                (_questionFor, _questionName) = (clientId, name);
                _question = TradeWords.Question(PartnerName(clientId));
            }

            return _question;
        }

        private string Asking(int clientId)
        {
            var name = ClientPlayers.NameOf(clientId);
            if (_askingFor != clientId || !ReferenceEquals(_askingName, name))
            {
                (_askingFor, _askingName) = (clientId, name);
                _asking = TradeWords.Asking(PartnerName(clientId));
            }

            return _asking;
        }

        private void OnEnded(TradeEnd end, bool theirs)
        {
            var text = TradeWords.Ended(end, theirs, _others.NameAt(end, _inventory.Trade, _inventory.TradeVersion));
            _others.Look(_inventory.Trade, _inventory.TradeVersion);
            if (IsOpen && !_over && !string.IsNullOrEmpty(text))
            {
                _result = text; // the end of this trade, shown until the player goes back to the game
            }

            Notice(text);
        }

        private void OnAnswered(InventoryRequest request, InventoryReply reply, int amount)
        {
            if (request.Kind.IsTrade() && reply != InventoryReply.Done)
            {
                Notice(TradeWords.Refused(reply));
            }
        }

        private void Notice(string text)
        {
            if (!string.IsNullOrEmpty(text))
            {
                _notice = text;
                _noticeUntil = Time.unscaledTime + NoticeSeconds;
            }
        }

        // ------------------------------------------------------------------ the screen

        private void Open(float now)
        {
            GameScreens.Open(this);
            _openedAt = now;
            Begin(now);
            _canvas.gameObject.SetActive(true);
            UiEvents.Need(this, true);
        }

        /// <summary>A new trade on the open screen.</summary>
        private void Begin(float now)
        {
            _cancelAsked = _confirmAsked = _over = _cancelSent = false;
            _result = TradeWords.Over;
            _shownVersion = -1;
            _firstRow = 0;
            _table.Begin(now);
            _cancel.SetActive(true);
            _hint.text = string.Empty;
        }

        /// <summary>The trade has ended: what is on the table stays, greyed, with the result, until Escape.</summary>
        private void ShowOver()
        {
            _over = true;
            _cancel.SetActive(false);
            _confirm.interactable = false;
            _state.text = TradeWords.Over;
            _hint.text = TradeWords.BackToTheGame;
            foreach (var row in _backpack)
            {
                row.Button.interactable = false;
            }

            foreach (var row in _mine)
            {
                row.Button.interactable = false;
            }

            foreach (var row in _theirs)
            {
                row.Text.color = UiKit.Quiet;
            }
        }

        private void Cancel()
        {
            if (!_cancelSent)
            {
                _cancelSent = _inventory.RequestTrade(InventoryRequestKind.TradeCancel); // not sent (too many waiting): again
            }
        }

        void IGameScreen.OnClosed()
        {
            _canvas.gameObject.SetActive(false);
            UiEvents.Need(this, false);
            if (_inventory.Trade.IsTrading)
            {
                _leftOpen = true;
                Cancel(); // closed by another screen or a death: no trade
            }
        }

        private void UpdateOpen(in HudFrame frame)
        {
            var keyboard = PlayerInputSampler.TypedThisFrame || frame.Now <= _openedAt ? null : Keyboard.current;
            var trade = _inventory.Trade;
            var step = TradeScreenRules.WhileOpen(trade.IsTrading, keyboard != null && keyboard.escapeKey.wasPressedThisFrame, _cancelAsked);
            _cancelAsked = false;
            if (step == TradeScreenStep.Cancel || step == TradeScreenStep.CancelAndClose)
            {
                Cancel();
            }

            if (step == TradeScreenStep.Close || step == TradeScreenStep.CancelAndClose)
            {
                GameScreens.Close(this, true); // on the key: the browser gives the mouse back when it comes up
                return;
            }

            if (_over)
            {
                return;
            }

            if (_confirmAsked)
            {
                _confirmAsked = false;
                if (_table.MayConfirm(trade, frame.Now))
                {
                    _inventory.RequestTrade(InventoryRequestKind.TradeConfirm, trade.Number);
                }
            }

            var scroll = Mouse.current != null ? Mouse.current.scroll.ReadValue().y : 0f;
            var page = TradeTable.Scroll(_firstRow, scroll, _offerable.Count, BackpackRows);
            if (page != _firstRow)
            {
                _firstRow = page;
                _shownVersion = -1;
            }

            if (_shownVersion != _inventory.Version)
            {
                _shownVersion = _inventory.Version;
                _table.Look(_inventory, frame.Now);
                Refresh();
            }

            var may = _table.MayConfirm(trade, frame.Now);
            if (_confirm.interactable != may)
            {
                _confirm.interactable = may;
            }
        }

        private void Refresh()
        {
            var trade = _inventory.Trade;
            var content = ItemContent.Active;
            var partner = PartnerName(trade.Partner);
            _title.text = TradeWords.Title + partner;
            _theirsTitle.text = partner.ToUpperInvariant() + TradeWords.Gives;
            _state.text = TradeWords.State(new TradeShown
            {
                MineConfirmed = trade.MineConfirmed, TheirsConfirmed = trade.TheirsConfirmed, Carrying = trade.Carrying,
                Changed = _table.AnyNew,
            }, partner);
            _confirmText.text = trade.MineConfirmed ? TradeWords.Confirmed : TradeWords.Confirm;

            _offerable.Clear();
            foreach (var item in _inventory.Backpack)
            {
                if (!item.IsEmpty && !trade.Mine.Contains(item.Handle))
                {
                    _offerable.Add(item.Handle);
                }
            }

            _firstRow = TradeTable.Scroll(_firstRow, 0f, _offerable.Count, BackpackRows);
            _backpackTitle.text = TradeWords.BackpackPage(_firstRow, BackpackRows, _offerable.Count);
            for (var i = 0; i < _backpack.Count; i++)
            {
                var at = _firstRow + i;
                Show(_backpack[i], at < _offerable.Count ? _offerable[at] : 0u, content, string.Empty);
            }

            for (var i = 0; i < _mine.Count; i++)
            {
                Show(_mine[i], i < trade.Mine.Count ? trade.Mine[i] : 0u, content, string.Empty);
            }

            for (var i = 0; i < _theirs.Count; i++)
            {
                var row = _theirs[i];
                var shown = i < trade.Theirs.Count;
                row.Text.transform.parent.gameObject.SetActive(shown || i == 0);
                if (!shown)
                {
                    row.Text.text = i == 0 ? TradeWords.Nothing : string.Empty;
                    row.Text.color = UiKit.Quiet;
                    continue;
                }

                var item = trade.Theirs[i];
                var isNew = _table.IsNew(i);
                row.Text.text = (isNew ? TradeWords.New : string.Empty) +
                                TradeWords.Item(content, item.Item, item.Quantity, item.Durability, item.LoadedRounds, item.LoadedAmmo, item.Parts);
                row.Text.color = isNew ? UiKit.Amber : Color.white;
            }
        }

        private void Show(Row row, uint handle, ItemContent content, string prefix)
        {
            row.Handle = handle;
            row.Button.gameObject.SetActive(handle != 0u);
            if (handle == 0u || !Find(handle, out var item))
            {
                return;
            }

            row.Text.text = prefix + TradeWords.Item(content, item.Item, item.Quantity, item.Durability, item.LoadedRounds, -1, item.Parts);
            row.Button.interactable = !_inventory.Trade.Carrying;
        }

        private bool Find(uint handle, out ItemView found)
        {
            foreach (var item in _inventory.Backpack)
            {
                if (item.Handle == handle)
                {
                    found = item;
                    return true;
                }
            }

            found = default;
            return false;
        }

        /// <summary>A row of the backpack or of the own side was clicked.</summary>
        internal void Click(bool offer, int index)
        {
            var rows = offer ? _backpack : _mine;
            if (index < rows.Count && rows[index].Handle != 0u && !_inventory.Trade.Carrying)
            {
                _inventory.RequestTrade(offer ? InventoryRequestKind.TradeOffer : InventoryRequestKind.TradeTakeBack, rows[index].Handle);
            }
        }

        internal void AskConfirm() => _confirmAsked = true;

        internal void AskCancel() => _cancelAsked = true;

        public void Build(HudContext context)
        {
            // Over the inventory, the stash and the map, so a question can be read and answered there; below the
            // centre, under the mission bar, away from the party (+260) and mission (+210) notices.
            // Its own canvas, so it is drawn over every game screen, whatever order the parts were built in: the keys work there.
            var layer = UiKit.Canvas("TradeQuestion", 25, context.Over);
            _line = Label("TradeLine", layer.transform, 24, TextAnchor.MiddleCenter, UiKit.Amber, context.Font);
            var line = _line.rectTransform;
            line.anchorMin = line.anchorMax = new Vector2(0.5f, 0.5f);
            line.anchoredPosition = new Vector2(0f, -300f);
            line.sizeDelta = new Vector2(1400f, 60f);
            _line.text = string.Empty;

            _canvas = UiKit.Canvas("Trade", 20, context.Over);
            var panel = Img("Panel", _canvas.transform, UiKit.Panel).rectTransform;
            panel.sizeDelta = new Vector2(Width, Height);
            _title = Text("Title", panel, 30, UiKit.Amber, 24f, 30f, Width - 60f, context.Font);
            _state = Text("State", panel, 20, UiKit.Quiet, 70f, 30f, Width - 60f, context.Font);
            const float column = (Width - 80f) / 3f;
            _backpackTitle = Text("Backpack", panel, 18, UiKit.Quiet, 120f, 30f, column, context.Font);
            _backpackTitle.text = TradeWords.YourBackpack;
            Text("Mine", panel, 18, UiKit.Quiet, 120f, 40f + column, column, context.Font).text = TradeWords.YouGive;
            _theirsTitle = Text("TheirsTitle", panel, 18, UiKit.Quiet, 120f, 50f + 2f * column, column, context.Font);
            for (var i = 0; i < BackpackRows; i++)
            {
                _backpack.Add(BuildRow(panel, "Offer", 30f, i, column, context.Font, true));
            }

            for (var i = 0; i < TradeRules.MaxOffers; i++)
            {
                _mine.Add(BuildRow(panel, "Mine", 40f + column, i, column, context.Font, false));
            }

            for (var i = 0; i < TradeRules.MaxOffers; i++)
            {
                var back = Img("Theirs", panel, UiKit.Plain).rectTransform;
                Place(back, 50f + 2f * column, i, column);
                var text = Label("Item", back, 18, TextAnchor.MiddleLeft, Color.white, context.Font);
                Fill(text.rectTransform);
                FitIn(text);
                _theirs.Add(new Row { Text = text });
            }

            _confirm = UiKit.Button(TradeWords.Confirm, panel, UiKit.Main, context.Font, AskConfirm);
            UiKit.Place((RectTransform)_confirm.transform, Width * 0.5f - 145f, -Height * 0.5f + 46f, 230f, 50f);
            _confirmText = _confirm.GetComponentInChildren<Text>(true);
            _panelLine = Label("Notice", panel, 20, TextAnchor.MiddleLeft, UiKit.Amber, context.Font);
            var notice = _panelLine.rectTransform;
            notice.anchorMin = notice.anchorMax = notice.pivot = new Vector2(0f, 0f);
            notice.anchoredPosition = new Vector2(30f, 20f);
            notice.sizeDelta = new Vector2(Width - 560f, 56f);
            _panelLine.text = string.Empty;
            // Cancel only says no: the screen stays until Escape, because a browser gives the mouse back at a key, not a click.
            var cancel = UiKit.Button(TradeWords.Cancel, panel, UiKit.Plain, context.Font, AskCancel);
            UiKit.Place((RectTransform)cancel.transform, Width * 0.5f - 395f, -Height * 0.5f + 46f, 230f, 50f);
            _cancel = cancel.gameObject;
            _hint = Label("Hint", panel, 20, TextAnchor.MiddleCenter, Color.white, context.Font);
            UiKit.Place(_hint.rectTransform, Width * 0.5f - 270f, -Height * 0.5f + 46f, 480f, 50f);
            _hint.text = string.Empty;
            _canvas.gameObject.SetActive(false);
            Interactions.Register(this);
        }

        private Row BuildRow(RectTransform panel, string name, float right, int index, float width, Font font, bool offer)
        {
            var button = UiKit.Button(string.Empty, panel, UiKit.Raised, font, () => Click(offer, index));
            var rect = (RectTransform)button.transform;
            Place(rect, right, index, width);
            var text = button.GetComponentInChildren<Text>(true);
            text.name = name;
            text.fontSize = 18;
            text.alignment = TextAnchor.MiddleLeft;
            Fill(text.rectTransform);
            FitIn(text);
            button.gameObject.SetActive(false);
            return new Row { Text = text, Button = button };
        }

        private static void Place(RectTransform rect, float right, int index, float width)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(right, -(155f + index * RowHeight));
            rect.sizeDelta = new Vector2(width, RowHeight - 6f);
        }

        /// <summary>A weapon with all its parts is a long line: smaller, on two lines, but never cut off or over the next column.</summary>
        private static void FitIn(Text text)
        {
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            text.resizeTextForBestFit = true;
            text.resizeTextMinSize = 10;
            text.resizeTextMaxSize = 18;
        }

        private static void Fill(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(12f, 0f);
            rect.offsetMax = new Vector2(-8f, 0f);
        }

        private static Text Text(string name, RectTransform parent, int size, Color colour, float down, float right, float width, Font font)
        {
            var text = Label(name, parent, size, TextAnchor.UpperLeft, colour, font);
            var rect = text.rectTransform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(right, -down);
            rect.sizeDelta = new Vector2(width, size + 10f);
            return text;
        }

        public void Dispose()
        {
            _inventory.TradeEnded -= OnEnded;
            _inventory.Answered -= OnAnswered;
            Interactions.Remove(this);
            GameScreens.Close(this, false);
            UiEvents.Need(this, false);
        }
    }

    /// <summary>What the trade screen does in a frame (<see cref="TradeScreenRules.WhileOpen"/>).</summary>
    public enum TradeScreenStep
    {
        None,

        /// <summary>Tell the server no; the screen stays and shows how it ended.</summary>
        Cancel,

        CancelAndClose,

        /// <summary>The trade is over already: only back to the game.</summary>
        Close,
    }

    /// <summary>When the trade screen opens, closes and takes an answer, without the screen.</summary>
    public static class TradeScreenRules
    {
        /// <summary>
        /// It opens by itself over the game or another game screen, but never under the pause menu: there it would be
        /// hidden, and the menu's way back would capture the mouse over it. It opens the first frame after the menu closed.
        /// A screen that closed it while the trade still runs (<paramref name="leftOpen"/>) keeps its place.
        /// </summary>
        public static bool Opens(bool trading, bool isOpen, bool leftOpen, bool alive, bool screenOpen, bool gameScreenOpen) =>
            trading && !isOpen && !leftOpen && alive && (!screenOpen || gameScreenOpen);

        /// <summary>
        /// Only a key closes it (a browser gives the mouse back at a key, not after a click or by itself): Escape cancels a
        /// running trade and closes, after the end it only closes. The Cancel button only tells the server.
        /// </summary>
        public static TradeScreenStep WhileOpen(bool trading, bool escape, bool cancelClicked) =>
            escape ? (trading ? TradeScreenStep.CancelAndClose : TradeScreenStep.Close)
            : cancelClicked && trading ? TradeScreenStep.Cancel
            : TradeScreenStep.None;

        /// <summary>
        /// 9 and 0 are for keyboards whose Y or N is somewhere else than the game knows (<see cref="LetterKeys"/>). Shift + 0
        /// is a plain no: a French keyboard needs Shift for the digit.
        /// </summary>
        public static TradeAnswer? AnswerOf(bool y, bool n, bool nine, bool zero, bool shift) =>
            y || nine ? TradeAnswer.Yes
            : n && shift ? TradeAnswer.ShutOut
            : n || zero ? TradeAnswer.No
            : (TradeAnswer?)null;

        /// <summary>
        /// The keys answer a question in the game and also with a game screen open (the inventory, the stash, the map; none of
        /// them uses those keys), but not while somebody types, and not under the pause menu.
        /// </summary>
        public static bool MayAnswer(bool asked, bool alive, bool keysAreFree, bool gameScreenOpen, bool typed) =>
            asked && alive && (keysAreFree || gameScreenOpen && !typed);
    }

    /// <summary>
    /// Whom the end of a trade or question is about. The message that tells the end names nobody any more, and who left is
    /// gone from <see cref="ClientPlayers"/> by then, so the numbers and the last names are kept from the frame before.
    /// </summary>
    public sealed class TradeOthers
    {
        private struct Person
        {
            private string _name;

            /// <summary>The client id, -1 = nobody.</summary>
            public int Id { get; private set; }

            public static Person Nobody => new Person { Id = -1 };

            /// <summary>A name that never came while the player was looked at may be there by now.</summary>
            public string Name => TradeWords.NameOf(_name ?? ClientPlayers.NameOf(Id), Id);

            public void Look(int clientId)
            {
                if (clientId != Id)
                {
                    (Id, _name) = (clientId, null);
                }

                var name = clientId >= 0 ? ClientPlayers.NameOf(clientId) : null;
                if (!string.IsNullOrWhiteSpace(name))
                {
                    _name = name; // it may come late, and it stays when the player has left
                }
            }
        }

        private Person _partner = Person.Nobody;
        private Person _asked = Person.Nobody;
        private Person _asker = Person.Nobody;
        private int _version;

        /// <summary>Every frame, and after every end.</summary>
        /// <param name="version"><see cref="ClientInventory.TradeVersion"/>.</param>
        public void Look(TradeView trade, int version)
        {
            _version = version;
            _partner.Look(trade.Partner);
            _asked.Look(trade.Asking);
            _asker.Look(trade.AskedBy);
        }

        /// <summary>The name for <see cref="TradeWords.Ended"/>, before <see cref="Look"/> has seen the message with the end.</summary>
        public string NameAt(TradeEnd end, TradeView now, int version)
        {
            if (end == TradeEnd.NoRoom || end == TradeEnd.TooHeavy)
            {
                _partner.Look(now.Partner); // only the attempt is over: the trade goes on
                return _partner.Id >= 0 ? _partner.Name : TradeWords.Somebody;
            }

            if (end != TradeEnd.Busy && _partner.Id >= 0)
            {
                return _partner.Name;
            }

            // A question ended, or it became a trade that was over before the client was told of it. It is the question that
            // is gone now. After a message nobody looked at, it could be a question that was never seen here.
            var asked = IsOver(_asked, now.Asking, now);
            var asker = IsOver(_asker, now.AskedBy, now);
            return version != _version + 1 || asked == asker && _asked.Id != _asker.Id ? TradeWords.Somebody
                : asked ? _asked.Name
                : asker ? _asker.Name
                : TradeWords.Somebody;
        }

        /// <summary>Not when it became the trade that runs now: then the end is about somebody else.</summary>
        private static bool IsOver(in Person before, int now, TradeView trade) =>
            before.Id >= 0 && before.Id != now && before.Id != trade.Partner;
    }

    /// <summary>
    /// What the trade screen marks and allows, without the screen: which of the other one's items are new since the last
    /// look, and when confirming is possible (1.5 s after a change, for comfort; the offer's number is what protects).
    /// </summary>
    public sealed class TradeTable
    {
        private readonly List<TradeItem> _seen = new List<TradeItem>();
        private readonly List<bool> _new = new List<bool>();
        private uint _number;
        private float _changedAt = float.NegativeInfinity;

        public bool AnyNew => _new.Contains(true);

        public bool IsNew(int index) => index >= 0 && index < _new.Count && _new[index];

        public void Begin(float now)
        {
            _seen.Clear();
            _new.Clear();
            _number = 0u;
            _changedAt = now;
        }

        /// <summary>A new message: marks what the other side has that it did not have before.</summary>
        public void Look(ClientInventory inventory, float now) => Look(inventory.Trade, now);

        public void Look(TradeView trade, float now)
        {
            if (trade.Number == _number)
            {
                return;
            }

            _number = trade.Number;
            _changedAt = now;
            var before = new List<TradeItem>(_seen);
            _new.Clear();
            foreach (var item in trade.Theirs)
            {
                var at = before.FindIndex(b => b.Item == item.Item && b.Quantity == item.Quantity && b.Durability == item.Durability &&
                                               b.LoadedRounds == item.LoadedRounds && b.LoadedAmmo == item.LoadedAmmo && b.Parts.Equals(item.Parts));
                _new.Add(at < 0);
                if (at >= 0)
                {
                    before.RemoveAt(at);
                }
            }

            _seen.Clear();
            _seen.AddRange(trade.Theirs);
        }

        public bool MayConfirm(TradeView trade, float now) =>
            trade.IsTrading && !trade.Carrying && !trade.MineConfirmed && trade.Number == _number &&
            trade.Mine.Count + trade.Theirs.Count > 0 && now - _changedAt >= TradeRules.ConfirmDelaySeconds;

        /// <summary>The first backpack row shown after a turn of the wheel (up = earlier), always within the list.</summary>
        public static int Scroll(int first, float wheel, int count, int rows)
        {
            var next = first + (wheel < 0f ? 1 : wheel > 0f ? -1 : 0);
            return Math.Max(0, Math.Min(next, count - rows));
        }
    }
}
