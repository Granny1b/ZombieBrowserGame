using System;
using System.Collections.Generic;
using System.Globalization;
using Game.Net;
using Game.UI;
using UnityEngine;
using UnityEngine.UI;
using static Game.UI.HudBuilder;

namespace Game.Admin.UI
{
    /// <summary>The look of the panel and its buttons. Built when it is opened for the first time: most players never do.</summary>
    public sealed partial class AdminPanel
    {
        private const int RowsPerPage = 14;
        private const float Wide = 1560f, High = 880f;
        private const float LeftX = -520f, RightX = 270f; // the middles of the two columns
        private const float Left = -740f, Right = 740f; // the edges of what is on a page

        private sealed class Row
        {
            public GameObject Root;
            public Button Button;
            public Text Name, State, Place;
            public GameObject Mark;
            public Guid Character;
        }

        /// <summary>A button that shows one of several things; every click shows the next.</summary>
        private sealed class Choice
        {
            public int Index;
            public Func<int, string> Name;
            public int Count;
            public Text Text;

            public void Next() => Step(1);

            public void Step(int by)
            {
                Index = Count > 0 ? (Index + by + Count) % Count : 0;
                Show();
            }

            public void Show() => Text.text = Count > 0 ? Name(Index) : "-";
        }

        /// <summary>A button that wants to be clicked twice.</summary>
        private sealed class Sure
        {
            public Text Text;
            public string Usual;
            public float Until;
            public float From; // not before: a fast double click is no second thought
        }

        private HudContext _context;
        private Canvas _canvas;
        private readonly Row[] _rows = new Row[RowsPerPage];
        private readonly List<Button> _forChosen = new List<Button>(); // only for who is in the game
        private readonly List<Button> _forAccount = new List<Button>(); // also for who has left
        private readonly List<Sure> _sures = new List<Sure>();
        private Text _pageText, _chosenText, _godText, _godLine, _notice, _noticeInPanel;
        private readonly Text[] _numbers = new Text[4];
        private UiTextField _reason;
        private Choice _time, _zombie, _count, _crate, _zone;

        // ------------------------------------------------------------------ always there

        private void BuildLines()
        {
            _godLine = Label("God mode", _context.Under, 22, TextAnchor.MiddleCenter, UiKit.Amber, _context.Font);
            var rect = _godLine.rectTransform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 1f);
            rect.anchoredPosition = new Vector2(0f, -212f); // below the compass and the news
            _notice = Label("Admin notice", _context.Over, 24, TextAnchor.MiddleCenter, UiKit.Amber, _context.Font);
            UiKit.Place(_notice.rectTransform, 0f, 250f, 1200f, 90f);
            _notice.horizontalOverflow = HorizontalWrapMode.Wrap;
        }

        private void ShowLines(bool isAdmin)
        {
            Set(_godLine, isAdmin && _admin.GodMode ? "GOD MODE" : string.Empty);
            var notice = _now < _noticeUntil ? _noticeText : string.Empty;
            Set(_notice, IsOpen ? string.Empty : notice);
            if (_noticeInPanel != null)
            {
                Set(_noticeInPanel, notice);
            }
        }

        // ------------------------------------------------------------------ the panel

        private void BuildPanel()
        {
            if (_canvas != null)
            {
                return;
            }

            _canvas = UiKit.Canvas("Admin panel", 20, _context.Over);
            var panel = Img("Panel", _canvas.transform, UiKit.Panel);
            panel.raycastTarget = true;
            UiKit.Place(panel.rectTransform, 0f, 0f, Wide, High);
            var on = panel.transform;

            Title(on, "ADMIN", LeftX - 220f, 400f, 30, Color.white);
            // No button for it: a browser gives the mouse back to the game only with a key.
            Title(on, "F10 closes", 620f, 400f, 20, UiKit.Quiet);
            _noticeInPanel = Words(on, Left, -410f, 1480f, 50f, 22, UiKit.Amber, TextAnchor.MiddleLeft);

            // In the order of PageNames.
            var players = Page("Players page", on);
            BuildPlayers(players);
            BuildChosen(players);
            BuildOwn(players);
            BuildBag(players);
            BuildWeapons(Page("Weapons page", on));
            BuildWorld(Page("World page", on));
            BuildThings(Page("Things page", on));
            BuildServer(Page("Server page", on));
            BuildTabs(on);
            BuildQuestion(on);
        }

        private void BuildPlayers(Transform on)
        {
            Title(on, "Players", LeftX - 220f, 350f, 22, UiKit.Quiet);
            for (var i = 0; i < RowsPerPage; i++)
            {
                var row = _rows[i] = new Row();
                var image = Img("Row", on, UiKit.Plain);
                UiKit.Place(image.rectTransform, LeftX, 306f - i * 44f, 460f, 40f);
                row.Root = image.gameObject;
                row.Button = UiKit.Clickable(image, () => Choose(row.Character));
                var mark = Img("Mark", image.transform, UiKit.Amber);
                UiKit.Place(mark.rectTransform, -227f, 0f, 6f, 40f);
                row.Mark = mark.gameObject;
                row.Name = Cell(image.transform, -212f, TextAnchor.MiddleLeft, Color.white);
                UiKit.Place(row.Name.rectTransform, -212f, 0f, 222f, 36f);
                row.Name.horizontalOverflow = HorizontalWrapMode.Wrap;
                row.Name.verticalOverflow = VerticalWrapMode.Truncate;
                (row.Name.resizeTextForBestFit, row.Name.resizeTextMinSize, row.Name.resizeTextMaxSize) = (true, 8, 18); // a wide name is drawn smaller
                row.State = Cell(image.transform, 20f, TextAnchor.MiddleLeft, UiKit.Quiet);
                row.Place = Cell(image.transform, 218f, TextAnchor.MiddleRight, UiKit.Quiet);
            }

            Button(on, "<", LeftX - 180f, -330f, 90f, () => Turn(-1));
            _pageText = Label("Page", on, 20, TextAnchor.MiddleCenter, UiKit.Quiet, _context.Font);
            UiKit.Place(_pageText.rectTransform, LeftX, -330f, 200f, 40f);
            Button(on, ">", LeftX + 180f, -330f, 90f, () => Turn(1));
        }

        private void BuildChosen(Transform on)
        {
            _chosenText = Title(on, string.Empty, RightX - 480f, 350f, 24, Color.white);
            const float y1 = 296f, y2 = 236f, y3 = 176f;
            ForChosen(Button(on, "Teleport to", RightX - 405f, y1, 150f, () => AskAbout(AdminAction.TeleportToPlayer, "Teleport to")));
            ForChosen(Button(on, "Bring here", RightX - 240f, y1, 150f, () => AskAbout(AdminAction.Bring, "Bring")));
            ForChosen(Button(on, "Heal", RightX - 95f, y1, 110f, () => AskAbout(AdminAction.Heal, "Heal")));
            ForChosen(Button(on, "Look in the backpack", RightX + 100f, y1, 250f, AskBag));
            ForChosen(SureButton(on, "Kick", RightX + 322.5f, y1, 165f, () => AskAbout(AdminAction.Kick, "Kick")));

            _time = ChoiceButton(on, RightX - 375f, y2, 210f, AdminWords.Times.Length, i => AdminWords.Times[i].Name);
            _reason = UiKit.Field("Reason", on, "Reason (for the records)", string.Empty, AdminCodec.MaxReasonLength, _context.Font);
            UiKit.Place((RectTransform)_reason.transform, RightX + 75f, y2, 660f, 48f);

            ForAccount(Button(on, "Mute", RightX - 375f, y3, 210f, () => AskAbout(AdminAction.Mute, "Mute", Minutes)));
            ForAccount(Button(on, "End mute", RightX - 150f, y3, 210f, () => AskAbout(AdminAction.Mute, "End the mute of")));
            ForAccount(SureButton(on, "Ban", RightX + 75f, y3, 210f, () => AskAbout(AdminAction.Ban, "Ban", Minutes)));
            ForAccount(Button(on, "End ban", RightX + 300f, y3, 210f, () => AskAbout(AdminAction.Ban, "End the ban of")));
            for (var i = 0; i < _numbers.Length; i++)
            {
                _numbers[i] = Title(on, string.Empty, RightX - 480f, 122f - i * 28f, 19, i == _numbers.Length - 1 ? UiKit.Amber : UiKit.Quiet);
            }
        }

        private int Minutes => AdminWords.Times[_time.Index].Minutes;

        private void BuildOwn(Transform on)
        {
            const float y0 = -20f, y1 = -74f, y2 = -160f, y3 = -246f, y4 = -332f;
            Title(on, "You", RightX - 480f, y0, 22, UiKit.Quiet);
            _godText = TextOf(Button(on, "God mode", RightX - 375f, y1, 210f, () =>
                Ask("God mode", new AdminRequest { Action = AdminAction.GodMode, On = !_admin.GodMode })));
            Button(on, "Heal me", RightX - 150f, y1, 210f, () => Ask("Heal", new AdminRequest { Action = AdminAction.Heal }));

            Title(on, "Go to", RightX - 480f, y2, 22, UiKit.Quiet);
            var zones = MapInfo.Active != null ? MapInfo.Active.Zones : Array.Empty<MapZone>();
            _zone = ChoiceButton(on, RightX - 150f, y2, 340f, zones.Length, i => zones[i].Name);
            var go = Button(on, "Teleport", RightX + 150f, y2, 210f, () =>
            {
                if (_zone.Count > 0)
                {
                    var zone = zones[_zone.Index];
                    Ask("Teleport to " + zone.Name, new AdminRequest { Action = AdminAction.TeleportToPlace, X = zone.Centre.x, Z = zone.Centre.z });
                }
            });
            Enable(go, zones.Length > 0);

            Title(on, "Zombies", RightX - 480f, y3, 22, UiKit.Quiet);
            _zombie = ChoiceButton(on, RightX - 215f, y3, 210f, Zombies.Length, i => Zombies[i].DisplayName);
            var counts = new[] { 1, 3, 5, 10 };
            _count = ChoiceButton(on, RightX - 45f, y3, 110f, counts.Length, i => counts[i].ToString(CultureInfo.InvariantCulture));
            Button(on, "Spawn", RightX + 150f, y3, 210f, () => Ask("Zombies", new AdminRequest
            {
                Action = AdminAction.SpawnZombies, Kind = (byte)_zombie.Index, Count = (byte)counts[_count.Index],
            }));

            Title(on, "Crate", RightX - 480f, y4, 22, UiKit.Quiet);
            var crates = AdminCrates.Load() is { } all ? all.Crates : Array.Empty<AdminCrate>();
            _crate = ChoiceButton(on, RightX - 150f, y4, 340f, crates.Length, i => crates[i].Name);
            Button(on, "Drop", RightX + 150f, y4, 210f, () => Ask("Crate", new AdminRequest { Action = AdminAction.DropCrate, Kind = (byte)_crate.Index }));
        }

        // ------------------------------------------------------------------ what it shows

        private void Refresh()
        {
            foreach (var sure in _sures)
            {
                Set(sure.Text, _now < sure.Until ? "Sure?" : sure.Usual);
            }

            Set(_godText, _admin.GodMode ? "God mode: on" : "God mode: off");
            RefreshWeapons();
            RefreshWorld();
            RefreshServer();
            if (_admin.Version == _shownVersion)
            {
                return;
            }

            var isNew = _shownVersion < 0;
            _shownVersion = _admin.Version;
            _next.Clear();
            _next.AddRange(_admin.Players);
            _next.Sort(AdminWords.ByName);
            if (!isNew)
            {
                // Who was shown keeps the place, and new ones come below: no line moves away under the mouse.
                var at = 0;
                foreach (var shown in _players)
                {
                    var now = _next.FindIndex(one => one.Character == shown.Character);
                    if (now >= 0)
                    {
                        var same = _next[now];
                        _next.RemoveAt(now);
                        _next.Insert(at++, same);
                    }
                }
            }

            _players.Clear();
            _players.AddRange(_next);
            ShowPlayers();
        }

        private void Choose(Guid character)
        {
            _chosen = character;
            NotSure(); // "Sure?" was about somebody else
            HideBag();
            Look();
            ShowPlayers();
        }

        private void NotSure()
        {
            foreach (var sure in _sures)
            {
                sure.Until = 0f;
            }
        }

        private void Turn(int by)
        {
            _page += by;
            ShowPlayers();
        }

        private void ShowPlayers()
        {
            var pages = Mathf.Max(1, (_players.Count + RowsPerPage - 1) / RowsPerPage);
            _page = Mathf.Clamp(_page, 0, pages - 1);
            _pageText.text = $"{_page + 1} / {pages}";
            for (var i = 0; i < RowsPerPage; i++)
            {
                var row = _rows[i];
                var at = _page * RowsPerPage + i;
                row.Root.SetActive(at < _players.Count);
                if (at >= _players.Count)
                {
                    continue;
                }

                var player = _players[at];
                row.Character = player.Character;
                row.Name.text = player.Name;
                row.State.text = AdminWords.Of(player);
                row.Place.text = player.Has(AdminPlayerFlags.Alive) ? $"{player.X}, {player.Z}" : string.Empty;
                row.Mark.SetActive(player.Character == _chosen);
            }

            var chosen = TryGetChosen(out var who);
            _chosenText.text = chosen ? $"{who.Name}   ({AdminWords.Of(who)})" : "Choose a player on the left";
            var hasNumbers = chosen && _admin.NumbersOf == _chosen;
            var lines = hasNumbers ? AdminWords.Of(_admin.Numbers, who.Has(AdminPlayerFlags.Odd)) : null;
            for (var i = 0; i < _numbers.Length; i++)
            {
                Set(_numbers[i], hasNumbers ? lines[i] : string.Empty);
            }

            foreach (var button in _forChosen)
            {
                Enable(button, chosen && !who.Has(AdminPlayerFlags.Left));
            }

            foreach (var button in _forAccount)
            {
                Enable(button, chosen && !who.Has(AdminPlayerFlags.Admin));
            }
        }

        // ------------------------------------------------------------------ building blocks

        private void ForChosen(Button button) => _forChosen.Add(button);

        private void ForAccount(Button button) => _forAccount.Add(button);

        private Button Button(Transform on, string text, float x, float y, float width, Action action)
        {
            var button = UiKit.Button(text, on, UiKit.Raised, _context.Font, action);
            UiKit.Place((RectTransform)button.transform, x, y, width, 48f);
            return button;
        }

        private static void Enable(Button button, bool enabled)
        {
            button.interactable = enabled;
            TextOf(button).color = enabled ? Color.white : new Color(1f, 1f, 1f, 0.35f);
        }

        private static Text TextOf(Button button) => button.GetComponentInChildren<Text>();

        private Button SureButton(Transform on, string text, float x, float y, float width, Action action)
        {
            var sure = new Sure { Usual = text };
            var button = UiKit.Button(text, on, UiKit.Main, _context.Font, () =>
            {
                var again = _now < sure.Until;
                if (again && _now < sure.From)
                {
                    return;
                }

                (sure.From, sure.Until) = again ? (0f, 0f) : (_now + ThinkSeconds, _now + ConfirmSeconds);
                if (again)
                {
                    action();
                }
            });
            UiKit.Place((RectTransform)button.transform, x, y, width, 48f);
            sure.Text = TextOf(button);
            _sures.Add(sure);
            return button;
        }

        private Choice ChoiceButton(Transform on, float x, float y, float width, int count, Func<int, string> name)
        {
            var choice = new Choice { Count = count, Name = name };
            var button = UiKit.Button(string.Empty, on, UiKit.Plain, _context.Font, () => choice.Next());
            UiKit.Place((RectTransform)button.transform, x, y, width, 48f);
            choice.Text = TextOf(button);
            choice.Show();
            return choice;
        }

        private Text Title(Transform on, string text, float x, float y, int size, Color colour)
        {
            var label = Label("Title", on, size, TextAnchor.MiddleLeft, colour, _context.Font);
            label.rectTransform.pivot = new Vector2(0f, 0.5f);
            UiKit.Place(label.rectTransform, x, y, 100f, 36f);
            label.text = text;
            return label;
        }

        /// <summary>Longer words in a box of their own: they break into lines, and get smaller before anything is cut off.</summary>
        private Text Words(Transform on, float left, float y, float width, float height, int size, Color colour, TextAnchor anchor = TextAnchor.UpperLeft)
        {
            var label = Label("Words", on, size, anchor, colour, _context.Font);
            UiKit.Place(label.rectTransform, left + width * 0.5f, y, width, height);
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Truncate;
            (label.resizeTextForBestFit, label.resizeTextMinSize, label.resizeTextMaxSize) = (true, 10, size);
            return label;
        }

        /// <summary>A line of a list of <see cref="UiKit.Scroll"/>, counted from the top.</summary>
        private static Image Line(RectTransform list, int index, float pitch, float height)
        {
            var line = Img("Line", list, UiKit.Plain);
            var rect = line.rectTransform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 1f);
            UiKit.Place(rect, -5f, -(index + 0.5f) * pitch, list.sizeDelta.x - 14f, height); // the bar is at the right
            return line;
        }

        private static RectTransform ScrollAt(string name, Transform on, float left, float top, float width, float height, float pitch)
        {
            var list = UiKit.Scroll(name, on, width, height, pitch, hasBar: true);
            ((RectTransform)list.parent).anchoredPosition = new Vector2(left + width * 0.5f, top - height * 0.5f);
            return list;
        }

        private Text Cell(Transform row, float x, TextAnchor anchor, Color colour)
        {
            var label = Label("Cell", row, 18, anchor, colour, _context.Font);
            label.rectTransform.pivot = new Vector2(anchor == TextAnchor.MiddleRight ? 1f : 0f, 0.5f);
            UiKit.Place(label.rectTransform, x, 0f, 100f, 36f);
            return label;
        }

        private static void Set(Text text, string value)
        {
            if (!ReferenceEquals(text.text, value) && text.text != value)
            {
                text.text = value;
            }
        }
    }
}
