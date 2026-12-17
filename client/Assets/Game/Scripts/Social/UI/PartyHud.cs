using System.Collections.Generic;
using Game.Net;
using Game.Player;
using Game.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using static Game.UI.HudBuilder;
using static Game.UI.UiKit;

namespace Game.Social.UI
{
    /// <summary>
    /// The party while playing (ADR 019 G8, G9): the list top left and the markers, from what the game server says; the panels on
    /// P and a line for invitations, from what the API says.
    /// </summary>
    internal sealed class PartyHud : IHudPart, IGameScreen
    {
        private const float NoticeSeconds = 8f;
        private const int MaxRows = 4;
        private const int ScreenOrder = 20; // the HUD has 10, the menu 50

        private readonly PartyRow[] _rows = new PartyRow[MaxRows];
        private readonly PartyMarkers _markers = new PartyMarkers(ClientParty.Local);
        private HudContext _context;
        private Text _notice;
        private GameObject _screen;
        private SocialPanels _panels;
        private int _version = -1;
        private int _news;
        private float _noticeUntil;

        public void Build(HudContext context)
        {
            _context = context;
            for (var i = 0; i < MaxRows; i++)
            {
                _rows[i] = new PartyRow(context.Under, context.Font, i);
            }

            _notice = Label("PartyNotice", context.Over, 26, TextAnchor.MiddleCenter, Amber, context.Font);
            _notice.rectTransform.anchoredPosition = new Vector2(0f, 260f); // above the one of the missions
            _notice.gameObject.SetActive(false);
            _news = SocialHost.Client?.NewsNo ?? 0;
            HudMarkers.Add(_markers);
        }

        public void Dispose()
        {
            HudMarkers.Remove(_markers);
            GameScreens.Close(this, false);
            UiEvents.Need(this, false);
        }

        public void Update(in HudFrame frame)
        {
            ShowList(frame.Now);
            var client = SocialHost.Client;
            if (client != null)
            {
                ShowNews(client, frame.Now);
                ShowScreen(client, frame.KeysAreFree);
            }
        }

        private void ShowList(float now)
        {
            var party = ClientParty.Local;
            if (_version != party.Version)
            {
                _version = party.Version;
                for (var i = 0; i < MaxRows; i++)
                {
                    _rows[i].Show(i < party.Entries.Count, i < party.Entries.Count ? party.Entries[i] : default);
                }
            }

            var player = NetServices.LocalPlayer;
            for (var i = 0; i < MaxRows && i < party.Entries.Count; i++)
            {
                _rows[i].SetDistance(player != null ? Mathf.RoundToInt((party.PlaceOf(i, now) - player.position).magnitude) : -1);
            }
        }

        private void ShowNews(SocialClient client, float now)
        {
            if (_news != client.NewsNo)
            {
                _news = client.NewsNo;
                _notice.text = client.News == SocialNews.Invitation
                    ? SocialWords.Invitation(client.NewsFrom) : SocialWords.Request(client.NewsFrom);
                _noticeUntil = now + NoticeSeconds;
            }

            var isShown = now < _noticeUntil && !ReferenceEquals(GameScreens.Current, this);
            if (_notice.gameObject.activeSelf != isShown)
            {
                _notice.gameObject.SetActive(isShown);
            }
        }

        // ------------------------------------------------------------------ the panels on P

        private void ShowScreen(SocialClient client, bool keysAreFree)
        {
            var keyboard = Keyboard.current;
            var pressed = keyboard != null && keyboard.pKey.wasPressedThisFrame;
            if (!ReferenceEquals(GameScreens.Current, this))
            {
                if (pressed && keysAreFree && client.State != SocialState.Off)
                {
                    Open(client);
                }

                return;
            }

            _panels.Update();
            var escape = keyboard != null && keyboard.escapeKey.wasPressedThisFrame;
            if ((pressed || escape) && !PlayerInputSampler.TypedThisFrame)
            {
                GameScreens.Close(this, true);
            }
        }

        private void Open(SocialClient client)
        {
            if (_screen == null)
            {
                _screen = UiKit.Canvas("PartyScreen", ScreenOrder, _context.Over).gameObject;
                var shade = Img("Shade", _screen.transform, new Color(0f, 0f, 0f, 0.45f));
                shade.raycastTarget = true;
                Stretch(shade.rectTransform, 0f);
                var place = Rect("Place", _screen.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
                _panels = new SocialPanels(client, place, _context.Font, null, -225f, 225f, 20f);
                // No button: a browser gives the mouse back at a key, but not for a click, and then the pause menu would open.
                var hint = Label("Hint", place, 20, TextAnchor.MiddleCenter, Color.white, _context.Font);
                hint.text = "P or Esc: back to the game";
                Place(hint.rectTransform, 0f, -345f, 500f, 40f);
            }

            _screen.SetActive(true);
            _panels.Update();
            UiEvents.Need(this, true);
            GameScreens.Open(this);
        }

        public void OnClosed()
        {
            UiEvents.Need(this, false);
            if (_screen != null)
            {
                _screen.SetActive(false);
            }
        }
    }

    /// <summary>One member in the list on the HUD, or somebody who has just left.</summary>
    internal sealed class PartyRow
    {
        private static readonly Color Shade = new Color(0f, 0f, 0f, 0.6f);
        private static readonly Color Well = new Color(0.45f, 0.8f, 0.45f, 1f);
        private static readonly Color Low = new Color(0.85f, 0.3f, 0.25f, 1f);

        private readonly GameObject _root, _bar;
        private readonly Text _name, _state, _split;
        private readonly Image _fill;
        private bool _showsDistance;
        private int _metres;

        public PartyRow(Transform parent, Font font, int index)
        {
            var root = Rect("PartyRow" + index, parent, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(28f, -28f - index * 53f),
                new Vector2(340f, 49f));
            _root = root.gameObject;
            Stretch(Img("Background", root, Shade).rectTransform, 0f);
            _name = Line("Name", TextAnchor.MiddleLeft, 20, -5f, 26f);
            _state = Line("State", TextAnchor.MiddleRight, 17, -5f, 26f);
            _state.color = Quiet;
            _split = Line("Split", TextAnchor.MiddleLeft, 16, -2f, 45f);
            _split.color = Amber;
            var bar = Img("Bar", root, new Color(1f, 1f, 1f, 0.15f)).rectTransform;
            _bar = bar.gameObject;
            bar.anchorMin = bar.anchorMax = bar.pivot = new Vector2(0f, 1f);
            Place(bar, 12f, -35f, 316f, 6f);
            _fill = Img("Fill", bar, Well);
            _fill.rectTransform.anchorMin = Vector2.zero;
            _root.SetActive(false);

            Text Line(string name, TextAnchor align, int size, float y, float height)
            {
                var text = Label(name, root, size, align, Color.white, font);
                var rect = text.rectTransform;
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
                Place(rect, 12f, y, 316f, height);
                return text;
            }
        }

        public void Show(bool isShown, in PartyEntry entry)
        {
            _root.SetActive(isShown);
            if (!isShown)
            {
                return;
            }

            var isSplit = entry.Is(PartyFlags.Split);
            var isDead = entry.Is(PartyFlags.Dead);
            var isLost = entry.Is(PartyFlags.Lost);
            _split.gameObject.SetActive(isSplit);
            _name.gameObject.SetActive(!isSplit);
            _state.gameObject.SetActive(!isSplit);
            _bar.SetActive(!isSplit && !isDead);
            _showsDistance = !isSplit && !isDead && !isLost;
            if (isSplit)
            {
                _split.text = SocialWords.Split(entry.Name, entry.SecondsLeft);
                return;
            }

            _name.text = entry.Name;
            _name.color = entry.Is(PartyFlags.NotProtected) ? Amber : isDead || isLost ? Quiet : Color.white;
            _state.text = isDead ? "dead" : isLost ? "connection lost" : SocialWords.Distance(_metres);
            _fill.rectTransform.anchorMax = new Vector2(entry.Health * 0.01f, 1f);
            _fill.rectTransform.offsetMin = _fill.rectTransform.offsetMax = Vector2.zero;
            _fill.color = entry.Health <= 30 ? Low : Well;
        }

        /// <param name="metres">Below 0 = not known.</param>
        public void SetDistance(int metres)
        {
            if (_showsDistance && metres != _metres)
            {
                _metres = metres;
                _state.text = SocialWords.Distance(metres);
            }
        }
    }

    /// <summary>The members on the compass and the map (ADR 019 G8). Who has left is not shown, and has no place anyway.</summary>
    internal sealed class PartyMarkers : IMarkerSource
    {
        private static readonly Color32 Here = new Color32(110, 220, 120, 255);
        private static readonly Color32 Dead = new Color32(150, 150, 150, 255);
        private static readonly Color32 Lost = new Color32(110, 220, 120, 110);

        private readonly ClientParty _party;

        public PartyMarkers(ClientParty party) => _party = party;

        public void AddMarkers(List<HudMarker> into)
        {
            var now = Time.unscaledTime;
            for (var i = 0; i < _party.Entries.Count; i++)
            {
                var entry = _party.Entries[i];
                if (!entry.Is(PartyFlags.Split))
                {
                    into.Add(new HudMarker
                    {
                        Place = _party.PlaceOf(i, now),
                        Shape = HudMarkerShape.Person,
                        Colour = entry.Is(PartyFlags.Dead) ? Dead : entry.Is(PartyFlags.Lost) ? Lost : Here,
                        Label = entry.Name,
                        OnCompass = true,
                        OnMap = true,
                    });
                }
            }
        }
    }
}
