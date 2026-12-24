using System;
using System.Collections.Generic;
using Game.Contracts.Accounts;
using Game.Contracts.Api;
using Game.Contracts.Characters;
using Game.Contracts.Common;
using Game.Contracts.Servers;
using Game.Contracts.Stash;
using Game.Core;
using Game.Net;

namespace Game.Account
{
    public enum AccountState
    {
        /// <summary>Asking the API whether there are accounts, and for a new token of the stored login.</summary>
        Checking,

        /// <summary>No accounts here, or the API does not answer.</summary>
        Off,
        LoggedOut,
        LoggedIn,
    }

    /// <summary>
    /// The player's account in this client (ADR 011 S8): the login, the characters, the stash, and a ticket for every connect.
    /// The refresh token changes with every use and all tabs of a browser share it, so it is read again right before it is
    /// used. The access token is only here and the password nowhere. Nothing of it is ever logged.
    /// </summary>
    public sealed class AccountClient : IJoinTickets
    {
        /// <summary>Beside the codes of <see cref="ApiErrorCodes"/>: no answer, or one that makes no sense.</summary>
        public const string NoAnswer = "no_answer";

        private readonly IApiHttp _http;
        private readonly ILoginStore _store;
        private readonly List<Action<string>> _renewing = new List<Action<string>>();
        private string _access = string.Empty;
        private int _login; // counts the player's own logging in and out, so a late answer does not undo it
        private Action<TicketAnswer> _waiting; // for the end of the check

        /// <param name="serverId">The game server to get tickets for, as in <c>/play/1</c>.</param>
        public AccountClient(IApiHttp http, ILoginStore store, string serverId)
        {
            _http = http;
            _store = store;
            ServerId = serverId;
        }

        /// <summary>The game server that the tickets are for.</summary>
        public string ServerId { get; private set; }

        /// <summary>The game servers that run, as the menu last heard (<see cref="ServerChoice"/>); null = not known.</summary>
        public ServerDto[] Servers { get; internal set; }

        /// <summary>The player or the party has said which one; before that it is the page's.</summary>
        public bool ServerIsChosen { get; private set; }

        /// <summary>
        /// Another game server from now on; the caller connects to it (<see cref="ApiAddress.To"/>). Not while a character is
        /// playing: it has to come back to where it is.
        /// </summary>
        /// <returns>The tickets are for this server now.</returns>
        public bool UseServer(string serverId)
        {
            if (Playing.Length == 0 && ApiAddress.IsServerId(serverId))
            {
                ServerIsChosen = true;
                if (serverId != ServerId)
                {
                    ServerId = serverId;
                    Changed?.Invoke();
                }
            }

            return serverId == ServerId;
        }

        public AccountState State { get; private set; }

        public string AccountId { get; private set; } = string.Empty;

        public string Name { get; private set; } = string.Empty;

        public CharacterDto[] Characters { get; private set; } = Array.Empty<CharacterDto>();

        public int MaxCharacters { get; private set; }

        public string Selected { get; private set; } = string.Empty;

        /// <summary>The character the player pressed Play for; empty = the player is in the menu.</summary>
        public string Playing { get; private set; } = string.Empty;

        /// <summary>The state, the account or its characters are not the same any more.</summary>
        public event Action Changed;

        public CharacterDto Find(string id) => Array.Find(Characters, c => c.id == id);

        /// <summary>One of the characters is in a world, so the others cannot play and the stash is closed.</summary>
        public CharacterDto InWorld => Array.Find(Characters, c => c.inWorld);

        // ------------------------------------------------------------------ log in and out

        /// <summary>Finds out whether there are accounts, and logs in with what is stored.</summary>
        public void Check()
        {
            State = AccountState.Checking;
            if (_store.Read().Length > 0)
            {
                Renew(code =>
                {
                    if (State == AccountState.Checking)
                    {
                        Set(AccountState.Off);
                    }
                });
                return;
            }

            _http.Get(ApiRoutes.Characters, null, (status, _) =>
            {
                if (State == AccountState.Checking)
                {
                    Set(status == 401 ? AccountState.LoggedOut : AccountState.Off);
                }
            });
        }

        /// <summary>
        /// How long the last log in or new account has to wait, when it got <see cref="ApiErrorCodes.TooManyRequests"/>;
        /// 0 = the API has not said.
        /// </summary>
        public int WaitSeconds { get; private set; }

        /// <param name="done">Gets an <see cref="ApiErrorCodes"/> value, <see cref="NoAnswer"/>, or empty when it worked.</param>
        public void LogIn(string name, string password, Action<string> done) => Enter(ApiRoutes.AuthLogin, name, password, string.Empty, done);

        /// <param name="invite">The invite code; empty until the API asks for one (<see cref="ApiErrorCodes.InviteNeeded"/>).</param>
        public void Register(string name, string password, string invite, Action<string> done) =>
            Enter(ApiRoutes.Accounts, name, password, invite, done);

        private void Enter(string route, string name, string password, string invite, Action<string> done) =>
            _http.Post(route, null, new CredentialsRequest { name = name, password = password, invite = invite }, (status, body) =>
            {
                if (TryRead<AuthResponse>(status, body, out var answer, out var code))
                {
                    _login++;
                    _store.Write(answer.refreshToken);
                    Accept(answer);
                }

                WaitSeconds = code == ApiErrorCodes.TooManyRequests ? ApiHttp.Read<ApiErrorResponse>(body).retryAfterSeconds : 0;
                done(code);
            });

        public void LogOut()
        {
            var (access, refresh) = (_access, _store.Read());
            _login++;
            _store.Write(string.Empty);
            Forget();
            if (access.Length > 0)
            {
                EndLogin(access, refresh);
            }
        }

        /// <summary>The login ends on the API too, also when the access token has run out meanwhile.</summary>
        private void EndLogin(string access, string refresh) =>
            _http.Post(ApiRoutes.AuthLogout, access, null, (status, _) =>
            {
                if (status == 401 && refresh.Length > 0)
                {
                    _http.Post(ApiRoutes.AuthRefresh, null, new RefreshRequest { refreshToken = refresh }, (again, body) =>
                    {
                        if (TryRead<AuthResponse>(again, body, out var answer, out var _))
                        {
                            EndLogin(answer.accessToken, string.Empty);
                        }
                    });
                }
            });

        private void Forget()
        {
            _access = string.Empty;
            SetAccount(string.Empty, string.Empty);
            Set(AccountState.LoggedOut);
        }

        private void SetAccount(string id, string name)
        {
            if (AccountId != id)
            {
                (Characters, Selected, Playing) = (Array.Empty<CharacterDto>(), string.Empty, string.Empty);
            }

            (AccountId, Name) = (id, name);
        }

        private void Accept(AuthResponse answer)
        {
            _access = answer.accessToken;
            SetAccount(answer.accountId, answer.name);
            Set(AccountState.LoggedIn);
        }

        private void Set(AccountState state)
        {
            State = state;
            Changed?.Invoke();
            if (state != AccountState.Checking && _waiting != null)
            {
                var waiting = _waiting;
                _waiting = null;
                Get(waiting);
            }
        }

        /// <summary>New tokens for the stored one. One request at a time for everybody who asks.</summary>
        private void Renew(Action<string> done)
        {
            _renewing.Add(done);
            if (_renewing.Count == 1)
            {
                Renew(tries: 3);
            }
        }

        private void Renew(int tries)
        {
            var token = _store.Read();
            if (token.Length == 0)
            {
                Forget();
                Renewed(ApiErrorCodes.Unauthorized);
                return;
            }

            var login = _login;
            _http.Post(ApiRoutes.AuthRefresh, null, new RefreshRequest { refreshToken = token }, (status, body) =>
            {
                var ok = TryRead<AuthResponse>(status, body, out var answer, out var code);
                var isCurrent = _store.Read() == token;
                if (ok && (login != _login || _store.Read().Length == 0))
                {
                    EndLogin(answer.accessToken, string.Empty); // logged out meanwhile, here or in another tab
                    if (login == _login)
                    {
                        Forget();
                    }

                    Renewed(ApiErrorCodes.Unauthorized);
                    return;
                }

                if (ok)
                {
                    if (isCurrent)
                    {
                        _store.Write(answer.refreshToken); // else another tab went on already, and its token is newer
                    }

                    Accept(answer);
                }
                else if (status == 401 && !isCurrent && tries > 1)
                {
                    Renew(tries - 1);
                    return;
                }
                else if (status == 401)
                {
                    _store.Write(string.Empty);
                    Forget();
                }
                else if (code == ApiErrorCodes.Banned)
                {
                    Forget(); // the stored login is good again when the ban ends
                }

                Renewed(code);
            });
        }

        private void Renewed(string code)
        {
            var all = _renewing.ToArray();
            _renewing.Clear();
            foreach (var done in all)
            {
                done(code);
            }
        }

        // ------------------------------------------------------------------ calls with the login

        /// <summary>Any other request with this login: a feature's own routes.</summary>
        /// <param name="done">The answer (null when it did not work) and the code of what went wrong, empty when nothing did.</param>
        /// <param name="seconds">How long a POST may take; only something large needs more than usual.</param>
        public void Send<T>(bool isPost, string route, object body, Action<T, string> done, float seconds = ApiHttp.TimeoutSeconds)
            where T : class => Call(isPost, route, body, done, seconds: seconds);

        private void Call<T>(
            bool isPost, string route, object body, Action<T, string> done, bool again = false, float seconds = ApiHttp.TimeoutSeconds)
            where T : class
        {
            var account = AccountId;
            if (_access.Length == 0)
            {
                RenewThen();
                return;
            }

            Action<int, string> answered = (status, text) =>
            {
                if (status == 401 && !again)
                {
                    again = true;
                    RenewThen(); // it is valid for 15 minutes
                    return;
                }

                TryRead<T>(status, text, out var answer, out var code);
                done(answer, code);
            };
            if (isPost)
            {
                _http.Post(route, _access, body, answered, seconds);
            }
            else
            {
                _http.Get(route, _access, answered);
            }

            void RenewThen() => Renew(code =>
            {
                if (code.Length == 0 && isPost && account.Length > 0 && account != AccountId)
                {
                    done(null, ApiErrorCodes.Unauthorized); // another tab logged in as somebody else, who has not clicked this
                }
                else if (code.Length == 0)
                {
                    Call(isPost, route, body, done, true, seconds);
                }
                else
                {
                    done(null, code);
                }
            });
        }

        /// <param name="code">Empty when it worked.</param>
        private static bool TryRead<T>(int status, string body, out T answer, out string code)
            where T : class
        {
            answer = status >= 200 && status < 300 ? ApiHttp.Read<T>(body) : null;
            code = answer != null ? string.Empty : status >= 200 && status < 300 ? NoAnswer : ApiHttp.CodeOf(body);
            if (answer == null && string.IsNullOrEmpty(code))
            {
                code = NoAnswer;
            }

            return answer != null;
        }

        // ------------------------------------------------------------------ characters and stash

        public void LoadCharacters(Action<string> done) =>
            Call<CharacterListResponse>(false, ApiRoutes.Characters, null, (answer, code) => OnCharacters(answer, code, done));

        public void CreateCharacter(string name, Action<string> done) =>
            Call<CharacterListResponse>(true, ApiRoutes.Characters, new CreateCharacterRequest { name = name },
                (answer, code) => OnCharacters(answer, code, done));

        public void Select(string id, Action<string> done) =>
            Call<CharacterListResponse>(true, ApiRoutes.WithId(ApiRoutes.CharacterSelect, id), null,
                (answer, code) => OnCharacters(answer, code, done));

        private void OnCharacters(CharacterListResponse answer, string code, Action<string> done)
        {
            if (answer != null && !IsShown(answer))
            {
                Characters = answer.characters ?? Array.Empty<CharacterDto>();
                MaxCharacters = answer.maxCharacters;
                Selected = Find(answer.selectedCharacterId) != null ? answer.selectedCharacterId
                    : Characters.Length > 0 ? Characters[0].id : string.Empty;
                Changed?.Invoke();
            }

            done(code);
        }

        /// <summary>The menu asks every few seconds: nothing has changed as long as the player would see the same.</summary>
        private bool IsShown(CharacterListResponse answer)
        {
            var characters = answer.characters ?? Array.Empty<CharacterDto>();
            if (answer.maxCharacters != MaxCharacters || characters.Length != Characters.Length ||
                characters.Length > 0 && answer.selectedCharacterId != Selected)
            {
                return false;
            }

            for (var i = 0; i < characters.Length; i++)
            {
                var (a, b) = (characters[i], Characters[i]);
                if (a.id != b.id || a.name != b.name || a.deaths != b.deaths || a.inWorld != b.inWorld)
                {
                    return false;
                }
            }

            return true;
        }

        public void LoadItems(string character, Action<CharacterDetailsResponse, string> done) =>
            Call(false, ApiRoutes.WithId(ApiRoutes.Character, character), null, done);

        public void LoadStash(Action<StashResponse, string> done) => Call(false, ApiRoutes.Stash, null, done);

        /// <summary>Moves a whole item into the stash, or out of it.</summary>
        public void MoveItem(string character, string item, bool deposit, Action<StashMoveResponse, string> done) =>
            Call(true, deposit ? ApiRoutes.StashDeposit : ApiRoutes.StashWithdraw,
                new StashMoveRequest { characterId = character, itemId = item }, done);

        // ------------------------------------------------------------------ playing

        public void Play(string character) => Playing = character;

        public void StopPlaying() => Playing = string.Empty;

        /// <inheritdoc/>
        public void Get(Action<TicketAnswer> answer)
        {
            switch (State)
            {
                case AccountState.Checking:
                    _waiting = answer;
                    return;
                case AccountState.Off:
                case AccountState.LoggedOut:
                    answer(new TicketAnswer { Ticket = string.Empty, HasNoLogin = true }); // a server that saves says LoginNeeded, then the menu opens
                    return;
            }

            if (Playing.Length == 0)
            {
                answer(new TicketAnswer { Why = JoinRefusal.LoginNeeded });
                return;
            }

            var character = Playing;
            Call<JoinTicketResponse>(true, ApiRoutes.WithId(ApiRoutes.CharacterJoin, character), new JoinTicketRequest { serverId = ServerId },
                (ticket, code) => answer(character == Playing || ticket == null
                    ? AnswerOf(ticket, code)
                    : new TicketAnswer { Why = JoinRefusal.LoginNeeded }));
        }

        private static TicketAnswer AnswerOf(JoinTicketResponse ticket, string code)
        {
            switch (code)
            {
                case "":
                    return new TicketAnswer { Ticket = ticket.ticket, ContentVersion = ticket.contentVersion };
                case ApiErrorCodes.ServerOffline:
                case ApiErrorCodes.Disabled:
                    return new TicketAnswer { Ticket = string.Empty, IsProbe = true };
                case ApiErrorCodes.InWorld:
                    return new TicketAnswer { Why = JoinRefusal.InWorld };
                case ApiErrorCodes.Banned:
                    return new TicketAnswer { Why = JoinRefusal.Banned };
                case ApiErrorCodes.TooManyRequests:
                case NoAnswer:
                    return new TicketAnswer { Why = JoinRefusal.NotReady };
                default:
                    return new TicketAnswer { Why = JoinRefusal.LoginNeeded }; // logged out, or not this account's character
            }
        }
    }
}
