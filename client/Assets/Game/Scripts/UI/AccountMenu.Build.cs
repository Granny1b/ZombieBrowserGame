using System;
using System.Collections.Generic;
using Game.Account;
using Game.Contracts.Accounts;
using Game.Contracts.Items;
using Game.Core;
using Game.Inventory;
using Game.Net;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static Game.UI.HudBuilder;
using static Game.UI.UiKit;

namespace Game.UI
{
    /// <summary>
    /// The pages of the menu, built in code on a canvas of their own: the HUD's has no raycaster and must not get one.
    /// </summary>
    public sealed partial class AccountMenu
    {
        private const string NameField = "Name";
        private const string PasswordField = "Password";
        private const string NewNameField = "NewName";
        private const string InviteField = "Invite";
        private const int LongestInvite = 64;

        /// <summary>The box with the characters; what is beside it belongs to <see cref="IMenuSide"/>.</summary>
        public const float CharactersWidth = 980f;

        private const float Cell = 84f;
        private const float Gap = 6f;
        private const int CarriedColumns = 6;
        private const int StashColumns = 10;
        private const int StashRows = 8; // seen at once

        private static readonly Color Dark = new Color(0.03f, 0.04f, 0.04f, 0.94f);
        private static readonly Color Dim = new Color(0.02f, 0.03f, 0.03f, 0.62f);

        private readonly Dictionary<string, Sprite> _icons = new Dictionary<string, Sprite>();
        private readonly List<InputField> _fields = new List<InputField>();
        private Font _font;
        private GameObject _canvasRoot;
        private Image _shade;
        private RectTransform _sidePlace;
        private RectTransform _content;
        private Text _status;
        private Text _tip;
        private Text _server;
        private Text _body; // about the character that is still in the world
        private Button _change;
        private string _focused = string.Empty;
        private string _focusNext = string.Empty; // goes before the field the player is in
        private float _stashScroll = 1f;

        private void Build()
        {
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            _canvasRoot = UiKit.Canvas("Canvas", 50, transform).gameObject;
            _shade = Img("Shade", _canvasRoot.transform, Dark);
            _shade.raycastTarget = true;
            Stretch(_shade.rectTransform, 0f);
            _sidePlace = Rect("Side", _canvasRoot.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            _canvasRoot.SetActive(false);
        }

        /// <summary>The field that has the cursor, for the tests.</summary>
        internal string Focused => _focused;

        private void SetOpen(bool open)
        {
            _canvasRoot.SetActive(open);
            UiEvents.Need(this, open);
        }

        private void SetStatus(string text)
        {
            if (_status != null && _status.text != text)
            {
                _status.text = text;
            }
        }

        private void Draw()
        {
            _changed = false;
            foreach (var field in _fields)
            {
                _focused = field != null && field.isFocused ? field.name : _focused;
            }

            var selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            if (selected != null && selected.transform.IsChildOf(_sidePlace))
            {
                _focused = string.Empty; // the player types beside this page
            }

            if (_focusNext.Length > 0)
            {
                (_focused, _focusNext) = (_focusNext, string.Empty);
            }

            _sidePlace.gameObject.SetActive(_page == Page.Characters);

            _fields.Clear();
            _status = _tip = _server = _body = null;
            _change = null;
            if (_content != null)
            {
                _content.gameObject.SetActive(false); // it is there until the end of the frame
                if (Application.isPlaying)
                {
                    Destroy(_content.gameObject);
                }
                else
                {
                    DestroyImmediate(_content.gameObject);
                }

                _content = null;
            }

            if (_page == Page.None)
            {
                return;
            }

            _shade.color = _page == Page.Pause ? Dim : Dark;
            _content = Rect("Page", _canvasRoot.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            switch (_page)
            {
                case Page.Status:
                    DrawStatus();
                    break;
                case Page.Login:
                    DrawLogin();
                    break;
                case Page.Characters:
                    DrawCharacters();
                    break;
                case Page.Stash:
                    DrawStash();
                    break;
                case Page.Servers:
                    DrawServers();
                    break;
                case Page.Pause:
                    DrawPause();
                    break;
            }

            foreach (var field in _fields)
            {
                if (field.name == _focused)
                {
                    Focus(field);
                }
            }
        }

        private void DrawStatus()
        {
            Title();
            _status = Line(string.Empty, 0f, 120f, 28, Color.white);
            if (_join.Step != JoinStep.Idle)
            {
                if (_hasAccount || _account.State == AccountState.LoggedOut)
                {
                    Push("Back to the menu", 0f, -140f, 300f, Plain, Leave);
                }
            }
            else if (_why == JoinRefusal.OtherVersion)
            {
                if (Application.platform == RuntimePlatform.WebGLPlayer)
                {
                    Push("Load the page again", 0f, -140f, 340f, Main, LoginStore.ReloadPage);
                }
            }
            else if (_message.Length > 0)
            {
                Push("Play", 0f, -140f, 300f, Main, () => Play(string.Empty)); // a game without accounts
            }
        }

        private void DrawLogin()
        {
            Title();
            var low = _needsInvite ? 80f : 0f; // room for the code
            Box(0f, -10f - low * 0.5f, 560f, 440f + low);
            Field(NameField, "Name", _name, false, 0f, 130f, 480f, text => _name = text);
            Field(PasswordField, "Password", _password, true, 0f, 50f, 480f, text => _password = text);
            if (_needsInvite)
            {
                Field(InviteField, "Invite code, for a new account", _invite, false, 0f, -30f, 480f, text => _invite = text, LongestInvite);
            }

            Push("Log in", -125f, -40f - low, 230f, Main, () => Enter(false));
            Push("New account", 125f, -40f - low, 230f, Plain, () => Enter(true));
            Line(_busy ? "One moment..." : _message, -115f - low, 40f, 22, _busy ? Quiet : Amber);
            Line("Keep your password safe: a lost one cannot be replaced yet.", -180f - low, 30f, 18, Quiet);
            Push("Settings", 0f, -280f - low, 230f, Plain, SettingsScreen.Open);
        }

        private void DrawCharacters()
        {
            Title();
            Box(0f, -40f, CharactersWidth, 640f);
            At(Label("Who", _content, 26, TextAnchor.MiddleLeft, Color.white, _font), -200f, 235f, 500f, 40f).text = _account.Name;
            Push("Settings", 195f, 235f, 170f, Plain, SettingsScreen.Open);
            Push("Log out", 375f, 235f, 170f, Plain, LogOut);
            if (!_loaded)
            {
                Line(_message.Length > 0 ? _message : "One moment...", 0f, 40f, 24, Quiet);
                return;
            }

            var inWorld = _account.InWorld;
            var y = 150f;
            foreach (var character in _account.Characters)
            {
                var id = character.id;
                var isSelected = id == _account.Selected && _account.Characters.Length > 1;
                var row = Img("Row", _content, isSelected ? Raised : new Color(1f, 1f, 1f, 0.05f));
                Place(row.rectTransform, 0f, y, 920f, 70f);
                if (_side != null && _account.Characters.Length > 1)
                {
                    Clickable(row, () => Choose(id)); // the selected one goes in with the party
                }

                At(Label("Name", _content, 26, TextAnchor.MiddleLeft, Color.white, _font), -280f, y, 320f, 40f).text = character.name;
                At(Label("About", _content, 20, TextAnchor.MiddleLeft, character.inWorld ? Amber : Quiet, _font), 0f, y, 240f, 40f).text =
                    character.inWorld ? "still in the world" : character.deaths == 1 ? "1 death" : $"{character.deaths} deaths";
                Push("Stash", 210f, y, 130f, Plain, () => OpenStash(id), inWorld == null);
                Push("Play", 365f, y, 150f, Main, () => Play(id), inWorld == null || character.inWorld);
                y -= 80f;
            }

            if (_account.Characters.Length < _account.MaxCharacters)
            {
                if (_account.Characters.Length == 0)
                {
                    Line("Make your first character.", y, 40f, 24, Color.white);
                    y -= 70f;
                }

                Field(NewNameField, "Name of a new character", _newName, false, -110f, y, 560f, text => _newName = text);
                Push("Make", 300f, y, 220f, Plain, CreateCharacter);
            }

            _server = At(Label("Server", _content, 20, TextAnchor.MiddleLeft, Quiet, _font), -95f, -265f, 730f, 40f);
            _change = Push("Other servers", 360f, -265f, 200f, Plain, OpenServers);
            var says = Line(_busy ? "One moment..." : _message, -325f, 40f, 20, _busy ? Quiet : Amber);
            _body = !_busy && _message.Length == 0 && inWorld != null ? says : null;
            SetServer();
        }

        /// <summary>Only the server where the body stands takes it back.</summary>
        private string AboutBody(string name, string stands)
        {
            var leaves = $"{name} leaves the world after a few seconds.";
            if (stands.Length > 0 ? stands == _account.ServerId : !_servers.HasOthers)
            {
                return leaves + " Play takes you back at once.";
            }

            return stands.Length > 0 ? $"{leaves} It is on {_servers.NameOf(stands)}." : leaves;
        }

        /// <summary>Where Play leads. Nothing at all while the API does not say.</summary>
        private void SetServer()
        {
            if (_server == null)
            {
                return;
            }

            if (_body != null && _account.InWorld != null)
            {
                _body.text = AboutBody(_account.InWorld.name, _last.ServerOf(_account.InWorld.id));
            }

            var current = _servers.Current;
            _server.text = _servers.Servers == null ? string.Empty
                : _servers.Servers.Length == 0 ? "No game server is running right now." : MenuText.Of(current, _account.ServerId);
            _server.color = _servers.Servers != null && (current == null || MenuText.IsFull(current)) ? Amber : Quiet;
            _change.gameObject.SetActive(_servers.HasOthers && ApiAddress.IsProxied(_join.Target));
        }

        private void DrawServers()
        {
            const int most = 6; // more need a list that scrolls
            Title();
            Box(0f, -40f, CharactersWidth, 640f);
            At(Label("Where", _content, 26, TextAnchor.MiddleLeft, Color.white, _font), -200f, 235f, 500f, 40f).text = "Where do you want to play?";
            Push("Back", 375f, 235f, 170f, Plain, CloseServers);
            var servers = _servers.Servers;
            if (servers == null || servers.Length == 0)
            {
                Line(servers == null ? "One moment..." : "No game server is running right now.", 0f, 40f, 24, Quiet);
                return;
            }

            var y = 150f;
            for (var i = 0; i < Mathf.Min(most, servers.Length); i++)
            {
                var server = servers[i];
                var isCurrent = server.id == _account.ServerId;
                Place(Img("Row", _content, isCurrent ? Raised : new Color(1f, 1f, 1f, 0.05f)).rectTransform, 0f, y, 920f, 70f);
                At(Label("Name", _content, 24, TextAnchor.MiddleLeft, MenuText.IsFull(server) ? Amber : Color.white, _font), -100f, y, 680f, 40f).text =
                    MenuText.Of(server, server.id);
                Push(isCurrent ? "Chosen" : "Choose", 365f, y, 150f, isCurrent ? Plain : Main, () => ChooseServer(server.id));
                y -= 80f;
            }
        }

        private void DrawStash()
        {
            const float left = CarriedColumns * (Cell + Gap) + Gap;
            const float right = StashColumns * (Cell + Gap) + Gap;
            const float height = StashRows * (Cell + Gap) + Gap;
            const float between = 50f;
            const float leftX = -(right + between) * 0.5f;
            const float rightX = (left + between) * 0.5f;
            const float headY = height * 0.5f + 50f;
            var character = _account.Find(_stashOf);
            Box(0f, 0f, left + right + between + 80f, height + 200f);
            At(Label("Carried", _content, 24, TextAnchor.MiddleLeft, Color.white, _font), leftX, headY, left, 40f).text =
                character != null ? character.name : string.Empty;
            At(Label("Stashed", _content, 24, TextAnchor.MiddleLeft, Color.white, _font), rightX, headY, right, 40f).text =
                _stashed != null ? $"STASH  {_stashed.Count} / {_stashSlots}" : "STASH";
            Push("Back", rightX + right * 0.5f - 85f, headY, 170f, Plain, CloseStash);
            _tip = At(Label("Tip", _content, 20, TextAnchor.MiddleLeft, Quiet, _font), 0f, -headY, left + right + between, 40f);
            ShowTip(null);
            if (_carried == null || _stashed == null)
            {
                Line("One moment...", 0f, 40f, 24, Quiet);
                return;
            }

            // What is worn first, then the backpack.
            _carried.Sort((a, b) =>
            {
                var worn = (b.container == ItemContainers.Equipment).CompareTo(a.container == ItemContainers.Equipment);
                return worn != 0 ? worn : a.slot.CompareTo(b.slot);
            });
            var carried = Scroll("CarriedGrid", leftX, left, height, (_carried.Count + CarriedColumns - 1) / CarriedColumns, false);
            for (var i = 0; i < _carried.Count; i++)
            {
                AddCell(carried, i, CarriedColumns, _carried[i], true);
            }

            var bySlot = new ItemDto[StashCells(_stashSlots, _stashed)];
            foreach (var item in _stashed)
            {
                if (item.slot >= 0 && item.slot < bySlot.Length)
                {
                    bySlot[item.slot] = item;
                }
            }

            var stash = Scroll("StashGrid", rightX, right, height, (bySlot.Length + StashColumns - 1) / StashColumns, true);
            for (var i = 0; i < bySlot.Length; i++)
            {
                AddCell(stash, i, StashColumns, bySlot[i], false);
            }
        }

        private void DrawPause()
        {
            Box(0f, 0f, 460f, 480f);
            Line("PAUSED", 180f, 40f, 30, Color.white);
            Push("Resume", 0f, 110f, 340f, Main, Resume);
            Push("Settings", 0f, 40f, 340f, Plain, SettingsScreen.Open);
            Push("Report a problem", 0f, -30f, 340f, Plain, () => Report?.Open(_canvasRoot), Report != null); // the game is in the picture, not this page
            Push("Leave to the menu", 0f, -100f, 340f, Plain, Leave);
            Line("The world goes on. Your character stays\nin it for some seconds after you leave.", -180f, 60f, 18, Quiet);
        }

        // ------------------------------------------------------------------ parts

        private void Title() => Line("ZOMBIEGRANDZ", 400f, 90f, 64, Color.white).fontStyle = FontStyle.Bold;

        private void Box(float x, float y, float width, float height) => Place(Img("Box", _content, Panel).rectTransform, x, y, width, height);

        private Text Line(string text, float y, float height, int size, Color colour)
        {
            var line = At(Label("Line", _content, size, TextAnchor.MiddleCenter, colour, _font), 0f, y, 1200f, height);
            line.text = text;
            return line;
        }

        private static Text At(Text text, float x, float y, float width, float height)
        {
            Place(text.rectTransform, x, y, width, height);
            return text;
        }

        private Button Push(string text, float x, float y, float width, Color colour, Action action, bool enabled = true)
        {
            var button = UiKit.Button(text, _content, colour, _font, action, enabled);
            Place((RectTransform)button.transform, x, y, width, 54f);
            return button;
        }

        private void Field(string name, string hint, string text, bool secret, float x, float y, float width, Action<string> changed,
            int limit = 0)
        {
            var field = UiKit.Field(name, _content, hint, text,
                limit > 0 ? limit : secret ? AccountRules.PasswordMaxLength : AccountRules.NameMaxLength, _font, secret);
            Place((RectTransform)field.transform, x, y, width, 58f);
            field.onValueChanged.AddListener(value => changed(value));
            _fields.Add(field);
        }

        private static void Focus(InputField field)
        {
            field.ActivateInputField();
        }

        private void FocusNext()
        {
            if (_fields.Count > 0)
            {
                Focus(_fields[(_fields.FindIndex(f => f.isFocused) + 1) % _fields.Count]);
            }
        }

        private RectTransform Scroll(string name, float x, float width, float height, int rows, bool keepPlace)
        {
            var back = Img(name, _content, new Color(0f, 0f, 0f, 0.25f));
            back.raycastTarget = true;
            Place(back.rectTransform, x, 0f, width, height);
            back.gameObject.AddComponent<RectMask2D>();
            var grid = Rect("Grid", back.transform, new Vector2(0f, 1f), new Vector2(0f, 1f), Vector2.zero,
                new Vector2(width, Mathf.Max(height, rows * (Cell + Gap) + Gap)));
            var scroll = back.gameObject.AddComponent<ScrollRect>();
            scroll.content = grid;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.inertia = false;
            scroll.scrollSensitivity = Cell;
            if (keepPlace)
            {
                scroll.verticalNormalizedPosition = _stashScroll; // the page is built again after every move
                scroll.onValueChanged.AddListener(at => _stashScroll = at.y);
            }

            return grid;
        }

        private void AddCell(RectTransform grid, int index, int columns, ItemDto item, bool carried)
        {
            var back = Img("Cell", grid, new Color(1f, 1f, 1f, 0.07f));
            var rect = back.rectTransform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            Place(rect, Gap + index % columns * (Cell + Gap), -Gap - index / columns * (Cell + Gap), Cell, Cell);
            if (item == null)
            {
                return;
            }

            Clickable(back, () => MoveItem(item, carried), true);
            var content = ItemContent.Active;
            var known = content != null ? content.Catalog.IndexOf(item.definitionId) : -1;
            var icon = known >= 0 ? IconOf(content.Definition(known).IconId) : null;
            if (icon != null)
            {
                var image = Img("Icon", back.transform, Color.white);
                Stretch(image.rectTransform, 8f);
                image.preserveAspect = true;
                image.sprite = icon;
            }
            else
            {
                var name = Label("Name", back.transform, 14, TextAnchor.MiddleCenter, Quiet, _font);
                Stretch(name.rectTransform, 4f);
                name.horizontalOverflow = HorizontalWrapMode.Wrap;
                name.text = known >= 0 ? content.NameOf(known) : item.definitionId;
            }

            if (known >= 0)
            {
                var stripe = Img("Stripe", back.transform, LootGlow.ColourOf(content.Catalog[known].Category)).rectTransform;
                stripe.anchorMin = Vector2.zero;
                stripe.anchorMax = new Vector2(1f, 0f);
                stripe.offsetMin = Vector2.zero;
                stripe.offsetMax = new Vector2(0f, 3f);
            }

            if (item.quantity > 1)
            {
                var count = Label("Count", back.transform, 18, TextAnchor.LowerRight, Color.white, _font);
                Stretch(count.rectTransform, 6f);
                count.text = item.quantity.ToString();
            }

            var watch = back.gameObject.AddComponent<PointerWatch>();
            watch.Entered = () => ShowTip(known >= 0 ? About(content, known, item, _knowsNumbers) : item.definitionId);
            watch.Left = () => ShowTip(null);
        }

        internal static string About(ItemContent content, int known, ItemDto item, bool knowsNumbers = true)
        {
            var settings = content.Catalog[known];
            var name = content.NameOf(known);
            return settings.MagazineSize > 0 ? InventoryActions.GunLine(content, known, item.loadedRounds, item.attachments, knowsNumbers)
                : settings.MaxDurability > 0 ? $"{name}, {Mathf.CeilToInt(item.durability * 100f / settings.MaxDurability)}%"
                : item.quantity > 1 ? $"{name}, {item.quantity}" : name;
        }

        private void ShowTip(string item)
        {
            if (_tip != null)
            {
                // Why a move did not work stays, also while the mouse still rests on the item.
                _tip.text = _message.Length == 0 ? item ?? "Click an item to move it to the other side."
                    : item != null ? $"{_message}  ({item})" : _message;
                _tip.color = _message.Length > 0 ? Amber : Quiet;
            }
        }

        private Sprite IconOf(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return null;
            }

            if (!_icons.TryGetValue(id, out var sprite))
            {
                var entry = AssetRegistry.Resolve(id, null, AssetRegistry.LocalOverride);
                sprite = entry != null && entry.Prefab != null && entry.Prefab.TryGetComponent<Image>(out var image) ? image.sprite : null;
                _icons.Add(id, sprite);
            }

            return sprite;
        }

        /// <summary>Tells which item is under the mouse, and leaves the wheel to the list around it.</summary>
        private sealed class PointerWatch : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
        {
            public Action Entered;
            public Action Left;

            public void OnPointerEnter(PointerEventData eventData) => Entered();

            public void OnPointerExit(PointerEventData eventData) => Left();
        }
    }
}
