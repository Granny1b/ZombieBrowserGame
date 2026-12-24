using System;
using System.Collections.Generic;
using Game.Account;
using Game.Contracts.Common;
using Game.Contracts.Items;
using Game.Core;
using Game.Inventory;
using Game.Net;
using Game.Net.Combat;
using Game.Player;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Game.UI
{
    /// <summary>What a feature shows beside the characters in the menu: friends and the party (ADR 019).</summary>
    public interface IMenuSide
    {
        /// <summary>
        /// Once. The place is the middle of a page of 1920 x 1080 units or more, of which the characters take
        /// <see cref="AccountMenu.CharactersWidth"/>. The menu hides it when another page is open.
        /// </summary>
        void Build(RectTransform place, Font font, IMenuDoor door);

        /// <summary>Every frame while the player is in the menu, also on its other pages.</summary>
        void Update(bool isShown);
    }

    /// <summary>The way from the menu into the game, for a <see cref="IMenuSide"/>.</summary>
    public interface IMenuDoor
    {
        bool HasCharacter { get; }

        /// <summary>False while something has to end first: a move in the stash, or another character still in the world.</summary>
        bool IsFree { get; }

        /// <summary>In with the selected character.</summary>
        /// <param name="isCalled">The party called; the player did not press Play.</param>
        void GoIn(bool isCalled);
    }

    /// <summary>The screen that sends a bug report (ADR 041), for the button of the pause page.</summary>
    public interface IReportScreen
    {
        /// <summary>The keys and the Escape of this frame are for it, not for the page under it.</summary>
        bool IsOpen { get; }

        /// <summary>The player is logged in, and no other report is under way.</summary>
        bool CanOpen { get; }

        /// <param name="without">Is not to be in the picture; may be null.</param>
        void Open(GameObject without);
    }

    /// <summary>
    /// The menu (ADR 011 S8): log in, the characters, the stash, what happens while the game connects, and the pause menu.
    /// Only where there is an <see cref="AccountClient"/>. It is open whenever the player is not in the game, so it only ever
    /// shows what <see cref="ClientJoin"/> and the account say; a page is built anew when something it shows has changed.
    /// How the pages look is in <c>AccountMenu.Build.cs</c>.
    /// </summary>
    public sealed partial class AccountMenu : MonoBehaviour, IMenuDoor
    {
        private const float PollSeconds = 3f;
        private const float AgainSeconds = 5f;
        private const int MaxStashSlot = 9999; // a page with more cells than this is a mistake

        private enum Page
        {
            None,

            /// <summary>A line of text: connecting, or nobody answers.</summary>
            Status,
            Login,
            Characters,
            Stash,
            Servers,
            Pause,
        }

        private AccountClient _account;
        private ClientJoin _join;
        private PauseWatch _watch;
        private Transform _player;
        private bool _wasDead;
        private Page _page;
        private bool _paused;
        private bool _ended; // the way into the game ended: the player decides
        private JoinRefusal _why;
        private string _message = string.Empty;
        private bool _knowsNumbers; // a server let this page in: before, it may play with other weapon numbers (ADR 040)
        private bool _busy; // one request of the player at a time
        private bool _loaded; // the characters have been there once
        private bool _loading;
        private bool _changed;
        private float _nextLoad;
        private string _name = string.Empty;
        private string _password = string.Empty;
        private string _newName = string.Empty;
        private string _invite = string.Empty;
        private bool _needsInvite; // the API has asked for a code
        private ServerChoice _servers;
        private LastWorld _last;
        private int _serversShown;
        private bool _choosesServer;
        private bool _hasAccount; // the player came in through it; the login may end while the game goes on
        private IMenuSide _side;

        private string _of = string.Empty; // whose characters these are
        private string _stashOf = string.Empty;
        private List<ItemDto> _carried; // null = not there yet
        private List<ItemDto> _stashed;
        private int _stashSlots;

        /// <summary>Makes what stands beside the characters. Set it in <c>BeforeSceneLoad</c>; null = nothing.</summary>
        public static Func<IMenuSide> Side { get; set; }

        /// <summary>Null where nobody takes reports.</summary>
        public static IReportScreen Report { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => (Side, Report) = (null, null);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (GameInfo.IsDedicatedServer || Application.isBatchMode)
            {
                return;
            }

            var go = new GameObject(nameof(AccountMenu));
            DontDestroyOnLoad(go);
            go.AddComponent<AccountMenu>();
        }

        private void Start()
        {
            if (AccountHost.Active == null || NetServices.Join == null)
            {
                Destroy(gameObject);
                return;
            }

            Use(AccountHost.Active, NetServices.Join);
        }

        /// <param name="last">Null: the one of this browser.</param>
        internal void Use(AccountClient account, ClientJoin join, LastWorld last = null)
        {
            _last = last ?? LastWorld.Stored();
            _account = account;
            _join = join;
            _servers = new ServerChoice(account, () => Time.unscaledTime);
            _join.Ended += OnEnded;
            _join.Joined += OnJoined;
            _account.Changed += OnChanged;
            Build();
            _side = Side?.Invoke();
            _side?.Build(_sidePlace, _font, this);
            if (_join.Step == JoinStep.Idle && _join.LastRefusal != JoinRefusal.None)
            {
                OnEnded(_join.LastRefusal); // it was quicker than this
            }
        }

        private void OnDestroy()
        {
            if (_join != null)
            {
                _join.Ended -= OnEnded;
                _join.Joined -= OnJoined;
            }

            if (_account != null)
            {
                _account.Changed -= OnChanged;
            }

            PlayerInputSampler.SetScreen(this, false);
            UiEvents.Need(this, false);
        }

        private void OnEnded(JoinRefusal why)
        {
            _ended = true;
            _why = why;
            _message = why == JoinRefusal.UnknownItems ? UnknownCarried : MenuText.Of(why);
            _paused = false;
            _hasAccount = false;
            _choosesServer = false;
            _stashOf = string.Empty;
            _account.StopPlaying();
            _loaded = false;
            _nextLoad = 0f;
            _changed = true;
        }

        private void OnJoined()
        {
            _knowsNumbers = true;
            _ended = false;
            _why = JoinRefusal.None;
            _message = string.Empty;
            _watch = default;
            if (_hasAccount && _account.Playing.Length > 0)
            {
                _last.Remember(_account.Playing, _account.ServerId);
            }
        }

        private void OnChanged()
        {
            if (_account.State != AccountState.LoggedIn || _account.AccountId != _of) // also when another tab logged in anew
            {
                _of = _account.AccountId;
                _loaded = false;
                _stashOf = string.Empty;
                _choosesServer = false;
                _nextLoad = 0f;
            }

            _changed = true;
        }

        private void Say(string code)
        {
            _busy = false;
            _message = MenuText.Of(code);
            _changed = true;
        }

        // ------------------------------------------------------------------ every frame

        private Page Wanted()
        {
            if (_join.Step == JoinStep.Joined)
            {
                return _paused ? Page.Pause : Page.None;
            }

            if (_join.Step != JoinStep.Idle)
            {
                return Page.Status;
            }

            if (!_ended)
            {
                return Page.None; // the editor's host, or the connect panel
            }

            if (_why == JoinRefusal.OtherVersion)
            {
                return Page.Status;
            }

            return _account.State switch
            {
                AccountState.LoggedOut => Page.Login,
                AccountState.LoggedIn => _stashOf.Length > 0 ? Page.Stash : _choosesServer ? Page.Servers : Page.Characters,
                _ => Page.Status,
            };
        }

        private void Update() => Step();

        internal void Step()
        {
            var now = Time.unscaledTime;
            var keyboard = Keyboard.current;
            var isReporting = Report is { IsOpen: true };
            var escape = keyboard != null && keyboard.escapeKey.wasPressedThisFrame && !SettingsScreen.HasEscape && !isReporting;
            if (SettingsScreen.IsOpen || isReporting)
            {
                keyboard = null; // its keys are not for the page under it
            }

            var (player, isDead) = (NetServices.LocalPlayer, ClientCombatEvents.LocalDead);
            if (player != _player || isDead && !_wasDead)
            {
                _watch = default; // a death and a new life let go of the mouse too
            }

            (_player, _wasDead) = (player, isDead);
            if (_join.Step != JoinStep.Joined)
            {
                _paused = false;
            }
            else if (_paused)
            {
                if (escape)
                {
                    Resume();
                }
            }
            else if (_hasAccount && _watch.Step(Cursor.lockState == CursorLockMode.Locked, PlayerInputSampler.ScreenOpen,
                         escape, KeyOrButtonHeld(keyboard, Mouse.current), Time.unscaledDeltaTime))
            {
                _paused = true;
            }

            var page = Wanted();
            if (page != _page)
            {
                Show(page);
            }
            else if (_changed)
            {
                Draw();
            }

            switch (_page)
            {
                case Page.Status:
                    Status(now);
                    break;
                case Page.Login:
                    if (keyboard != null && (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame))
                    {
                        Enter(_needsInvite && _invite.Length > 0); // who has typed a code wants a new account
                    }
                    else if (keyboard != null && keyboard.tabKey.wasPressedThisFrame)
                    {
                        FocusNext();
                    }

                    break;
                case Page.Characters:
                    if (!_loading && !_busy && now >= _nextLoad)
                    {
                        Load();
                    }

                    ShowServers();
                    break;
                case Page.Servers:
                    ShowServers();
                    if (escape)
                    {
                        CloseServers();
                    }

                    break;
                case Page.Stash:
                    if (escape)
                    {
                        CloseStash();
                    }

                    break;
            }

            if (_side != null && _ended && _join.Step == JoinStep.Idle && _account.State == AccountState.LoggedIn)
            {
                _side.Update(_page == Page.Characters);
            }
        }

        /// <summary>
        /// A key or a mouse button is held. A screen that closes on button down (the map's X) leaves the button
        /// held, and the browser captures the mouse only at the next key or button event: until it comes up the
        /// free mouse is not a reason to pause.
        /// </summary>
        private static bool KeyOrButtonHeld(Keyboard keyboard, Mouse mouse)
        {
            return keyboard != null && keyboard.anyKey.isPressed ||
                   mouse != null && (mouse.leftButton.isPressed || mouse.rightButton.isPressed || mouse.middleButton.isPressed);
        }

        private void Show(Page page)
        {
            _page = page;
            var open = page != Page.None;
            if (!open)
            {
                SettingsScreen.Close(); // the party went in, or the connection came back
            }

            PlayerInputSampler.SetScreen(this, open);
            if (open)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }

            SetOpen(open);
            _focused = page == Page.Login ? NameField : string.Empty;
            Draw();
        }

        private void Status(float now)
        {
            string text;
            if (_join.Step == JoinStep.Waiting)
            {
                var pauses = NetServices.Reconnect;
                var seconds = pauses != null ? Mathf.CeilToInt(Mathf.Max(0f, pauses.NextAttemptTime - now)) : 0;
                var why = _join.LastRefusal != JoinRefusal.None ? MenuText.Of(_join.LastRefusal)
                    : _join.WasIn ? "The connection was lost." : "The game server does not answer.";
                text = $"{why}\nTrying again in {seconds} s";
            }
            else if (_join.Step != JoinStep.Idle)
            {
                // While the server starts again the same words stay: a try every 2 s would make them jump.
                text = _join.LastRefusal == JoinRefusal.Restarting ? MenuText.Of(JoinRefusal.Restarting)
                    : _join.WasIn ? "Connecting again..." : _join.IsAutomatic ? "Your party starts.\nConnecting..." : "Connecting...";
            }
            else if (_message.Length > 0)
            {
                text = _message;
            }
            else
            {
                // The game server wants a login, and the accounts do not answer.
                text = "The accounts do not answer.\nTrying again...";
                if (_account.State == AccountState.Off && now >= _nextLoad)
                {
                    _nextLoad = now + AgainSeconds;
                    _account.Check();
                }
            }

            SetStatus(text);
        }

        private void Load()
        {
            _loading = true;
            _nextLoad = float.PositiveInfinity;
            _account.LoadCharacters(code =>
            {
                _loading = false;
                if (code.Length > 0)
                {
                    _nextLoad = Time.unscaledTime + AgainSeconds;
                    if (!_loaded)
                    {
                        _message = MenuText.Of(code);
                        _changed = true;
                    }

                    return;
                }

                _changed |= !_loaded;
                _loaded = true;
                if (_account.InWorld != null)
                {
                    var stands = _last.ServerOf(_account.InWorld.id);
                    if (stands.Length > 0 && !_account.ServerIsChosen)
                    {
                        _account.UseServer(stands); // the page was loaded again while the character played there
                    }

                    _nextLoad = Time.unscaledTime + PollSeconds;
                }
                else if (_why == JoinRefusal.InWorld)
                {
                    _why = JoinRefusal.None; // it has left
                    _message = string.Empty;
                    _changed = true;
                }
            });
        }

        // ------------------------------------------------------------------ what the buttons do

        private void Enter(bool isNew)
        {
            if (_busy)
            {
                return;
            }

            _message = isNew ? MenuText.NameProblem(_name) : string.Empty;
            if (_message.Length == 0 && isNew)
            {
                _message = MenuText.PasswordProblem(_password);
            }

            _changed = true;
            if (_message.Length > 0 || _name.Length == 0 || _password.Length == 0)
            {
                return;
            }

            _busy = true;
            Action<string> done = code =>
            {
                if (code.Length == 0)
                {
                    _password = _invite = string.Empty;
                    _needsInvite = false;
                }
                else if (code == ApiErrorCodes.InviteNeeded || code == ApiErrorCodes.InviteWrong)
                {
                    _needsInvite = true;
                    _focusNext = InviteField;
                }

                Say(code);
                if (code == ApiErrorCodes.TooManyRequests)
                {
                    _message = MenuText.TooMany(_account.WaitSeconds);
                }
            };
            if (isNew)
            {
                _account.Register(_name, _password, _invite.Trim(), done);
            }
            else
            {
                _account.LogIn(_name, _password, done);
            }
        }

        private void LogOut()
        {
            _message = string.Empty;
            _why = JoinRefusal.None;
            _account.LogOut();
        }

        private void CreateCharacter()
        {
            if (_busy)
            {
                return;
            }

            _message = MenuText.NameProblem(_newName);
            _changed = true;
            if (_message.Length > 0)
            {
                return;
            }

            _busy = true;
            _account.CreateCharacter(_newName, code =>
            {
                if (code.Length == 0)
                {
                    _newName = string.Empty;
                }
                else if (code == AccountClient.NoAnswer || code == ApiErrorCodes.NameTaken)
                {
                    _nextLoad = 0f; // it may be there all the same: the answer got lost, now or at the try before
                }

                Say(code);
            });
        }

        /// <param name="character">Empty in a game without accounts.</param>
        private void Play(string character, bool isCalled = false)
        {
            if (_busy)
            {
                return;
            }

            if (character.Length > 0)
            {
                if (character != _account.Selected)
                {
                    _account.Select(character, _ => { });
                }

                _account.Play(character);
            }

            _hasAccount = character.Length > 0;

            _ended = false;
            _why = JoinRefusal.None;
            _message = string.Empty;
            _choosesServer = false;
            var target = character.Length > 0 ? ApiAddress.To(_join.Target, _account.ServerId) : _join.Target;
            if (isCalled)
            {
                _join.Follow(target);
            }
            else
            {
                _join.Play(target);
            }
        }

        // ------------------------------------------------------------------ the game servers

        private void ShowServers()
        {
            _servers.Tick();
            if (_serversShown != _servers.Version)
            {
                _serversShown = _servers.Version;
                if (_page == Page.Servers)
                {
                    _changed = true;
                }
                else
                {
                    SetServer(); // not the whole page: the player may be typing a name
                }
            }
        }

        private void OpenServers()
        {
            _choosesServer = true;
            _message = string.Empty;
        }

        private void CloseServers()
        {
            _choosesServer = false;
            _nextLoad = 0f;
        }

        private void ChooseServer(string id)
        {
            if (!_busy && _account.UseServer(id))
            {
                CloseServers();
            }
        }

        private void Choose(string character)
        {
            if (!_busy && character != _account.Selected)
            {
                _busy = true;
                _account.Select(character, Say);
            }
        }

        bool IMenuDoor.HasCharacter => _loaded && _account.Selected.Length > 0;

        bool IMenuDoor.IsFree
        {
            get
            {
                var inWorld = _account.InWorld;
                return _loaded && !_busy && _ended && _join.Step == JoinStep.Idle && _account.State == AccountState.LoggedIn &&
                       _account.Selected.Length > 0 && (inWorld == null || inWorld.id == _account.Selected);
            }
        }

        void IMenuDoor.GoIn(bool isCalled)
        {
            if (((IMenuDoor)this).IsFree)
            {
                _stashOf = string.Empty;
                Play(_account.Selected, isCalled);
            }
        }

        private void Resume()
        {
            _paused = false;
            _watch = default;
            Cursor.lockState = CursorLockMode.Locked; // a browser may refuse; then a click on the game does it
            Cursor.visible = false;
        }

        /// <summary>Out of the game, or no more tries to get in.</summary>
        private void Leave()
        {
            _join.Leave();
            NetServices.Session?.StopClient();
        }

        private void OpenStash(string character)
        {
            _stashOf = character;
            _message = string.Empty;
            _stashScroll = 1f;
            LoadStash();
        }

        private void CloseStash()
        {
            _stashOf = string.Empty;
            _message = string.Empty;
            _nextLoad = 0f;
            _changed = true;
        }

        private void LoadStash()
        {
            _carried = _stashed = null;
            var character = _stashOf;
            _account.LoadItems(character, (answer, code) => Got(answer?.items, code, items => _carried = items));
            _account.LoadStash((answer, code) =>
            {
                _stashSlots = answer?.slots ?? _stashSlots;
                Got(answer?.items, code, items => _stashed = items);
            });

            void Got(ItemDto[] items, string code, Action<List<ItemDto>> keep)
            {
                if (character != _stashOf)
                {
                    return;
                }

                if (code.Length > 0)
                {
                    CloseStash();
                    _message = MenuText.Of(code);
                    return;
                }

                keep(new List<ItemDto>(items ?? Array.Empty<ItemDto>()));
                _changed = true;
            }
        }

        private const string UnknownCarried =
            "The game does not know one of this character's items yet. Nothing is lost: put it into the stash, or try again later.";

        /// <summary>This build has the item, the rounds in it and the parts on it, so a character can come in with it.</summary>
        internal static bool Knows(ItemDto item)
        {
            var content = ItemContent.Active;
            return content == null || content.Catalog.IndexOf(item.definitionId) >= 0 &&
                (item.loadedRounds <= 0 || content.Catalog.IndexOf(item.loadedAmmoId) >= 0) &&
                InventoryActions.KnowsParts(content, item.attachments);
        }

        /// <summary>The cells of the stash: also one for an item above today's limit, or nobody could ever take it out.</summary>
        internal static int StashCells(int limit, List<ItemDto> items)
        {
            foreach (var item in items)
            {
                limit = Math.Max(limit, Math.Min(item.slot, MaxStashSlot) + 1);
            }

            return limit;
        }

        /// <summary>A click on an item: to the other side, whole.</summary>
        private void MoveItem(ItemDto item, bool deposit)
        {
            if (_busy || _carried == null || _stashed == null)
            {
                return;
            }

            if (!deposit && !Knows(item))
            {
                // With it the character could not come into the game any more.
                _message = "The game does not know this item yet. It stays in the stash until the next update.";
                _changed = true;
                return;
            }

            _busy = true;
            var character = _stashOf;
            _account.MoveItem(character, item.itemId, deposit, (answer, code) =>
            {
                _busy = false;
                if (character != _stashOf)
                {
                    return; // the player is on another page
                }

                _message = MenuText.Of(code);
                _changed = true;
                if (code == ApiErrorCodes.InWorld)
                {
                    CloseStash();
                    _message = MenuText.Of(code);
                }
                else if (code == AccountClient.NoAnswer || code == ApiErrorCodes.ItemGone || code.Length == 0 && answer.item == null)
                {
                    LoadStash(); // whether it moved is not known
                }
                else if (code.Length == 0)
                {
                    _carried.RemoveAll(i => i.itemId == item.itemId);
                    _stashed.RemoveAll(i => i.itemId == item.itemId);
                    (deposit ? _stashed : _carried).Add(answer.item);
                }
            });
        }
    }
}
