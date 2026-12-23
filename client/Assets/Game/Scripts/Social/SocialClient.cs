using System;
using System.Collections.Generic;
using Game.Account;
using Game.Contracts.Api;
using Game.Contracts.Social;
using Game.Net;

namespace Game.Social
{
    public enum SocialState
    {
        /// <summary>Nothing to show: not logged in, or this API knows no friends.</summary>
        Off,

        /// <summary><see cref="SocialClient.Now"/> is how it stands.</summary>
        On,

        /// <summary>In the game, and the login in this browser is another account by now, or none: its friends are not shown here.</summary>
        OtherAccount,
    }

    /// <summary>Something that came while the player was in the game.</summary>
    public enum SocialNews
    {
        None,
        Invitation,
        FriendRequest,
    }

    /// <summary>
    /// The friends and the party of the player (ADR 019 G2, G3). Asks the API every few seconds and after every click, keeps its
    /// last answer, and says when the party goes into the game. Nothing here decides anything: the API does. Pure, with a clock
    /// that has to run while the page is hidden too.
    /// </summary>
    public sealed class SocialClient
    {
        /// <summary>An answer that took longer is too old to believe: a hidden page does not run, and it may have lain there.</summary>
        public const float LateSeconds = 12f;

        /// <summary>So long after the call it still goes in by itself, when something is in the way first.</summary>
        public const float CallSeconds = 30f;

        private const float TryAgainSeconds = 3f;
        private const float InviteSeconds = 300f; // as long as the API keeps one
        private const int MenuPollSeconds = 3;
        private const int GamePollSeconds = 5;
        private static readonly float[] Pauses = { 5f, 10f, 30f };

        private readonly AccountClient _account;
        private readonly ClientJoin _join;
        private readonly Func<float> _now;
        private readonly HashSet<string> _seen = new HashSet<string>(); // invitations and requests that are no news any more
        private readonly Dictionary<string, float> _invited = new Dictionary<string, float>();
        private string _of = string.Empty; // the account that all of this is about
        private int _asked; // numbers the questions
        private int _shown; // the question of the answer in Now
        private int _valid; // answers to earlier questions do not count
        private bool _asking;
        private int _failures;
        private float _next;
        private string _handled = string.Empty; // the start that was answered already
        private string _followed = string.Empty; // the start whose server was taken over already
        private float _callEnds;
        private string _callOf = string.Empty; // the party that called
        private float _nextTry;
        private bool _wentAlone;
        private JoinStep _step;

        /// <param name="now">Seconds, also while the page is hidden.</param>
        public SocialClient(AccountClient account, ClientJoin join, Func<float> now)
        {
            (_account, _join, _now) = (account, join, now);
            _join.Ended += OnEnded;
        }

        public SocialState State { get; private set; }

        /// <summary>The API's last answer; null while <see cref="State"/> is not On.</summary>
        public SocialResponse Now { get; private set; }

        /// <summary>The API does not answer at the moment: <see cref="Now"/> may be old.</summary>
        public bool IsStale => _failures > 0;

        /// <summary>A click is on its way; another one does nothing.</summary>
        public bool IsBusy { get; private set; }

        /// <summary>Why the last click did not work (an error code), else empty.</summary>
        public string Problem { get; private set; } = string.Empty;

        /// <summary>Counts every change of what is shown.</summary>
        public int Version { get; private set; }

        /// <summary>What came last while the player was in the game, and from whom.</summary>
        public SocialNews News { get; private set; }

        public string NewsFrom { get; private set; } = string.Empty;

        /// <summary>Counts the news.</summary>
        public int NewsNo { get; private set; }

        public string AccountId => _of;

        public bool IsInParty => Now != null && !string.IsNullOrEmpty(Now.party.id);

        public bool IsLeader => IsInParty && Now.party.leaderAccountId == _of;

        /// <summary>The player as a member; null without a party.</summary>
        public PartyMemberDto Me => IsInParty ? Array.Find(Now.party.members, m => m.accountId == _of) : null;

        /// <summary>The player is in the menu, and somebody of the party is in the game.</summary>
        public bool IsPartyPlaying =>
            IsInParty && _join.Step == JoinStep.Idle && Array.Exists(Now.party.members, m => m.inWorld && m.accountId != _of);

        /// <summary>The party has started and the player is to go in: call <see cref="Went"/> when it does.</summary>
        public bool IsCalled { get; private set; }

        public bool WasInvited(string accountId) => _invited.TryGetValue(accountId, out var at) && _now() - at < InviteSeconds;

        public void Close() => _join.Ended -= OnEnded;

        // ------------------------------------------------------------------ every frame

        public void Tick()
        {
            var now = _now();
            Follow();
            if (IsCalled && now >= _callEnds)
            {
                SetCalled(false); // "Go with them" is there instead
            }

            if (State == SocialState.OtherAccount || _account.State != AccountState.LoggedIn || IsBusy)
            {
                return;
            }

            if (_wentAlone)
            {
                _wentAlone = false;
                if (Me != null && Me.ready)
                {
                    SetReady(false);
                    return;
                }
            }

            if (now >= _next && !_asking)
            {
                Ask();
            }
        }

        /// <summary>Whose friends these are, and whether the player went into the game.</summary>
        private void Follow()
        {
            var step = _join.Step;
            if (_step == JoinStep.Idle && step != JoinStep.Idle)
            {
                _wentAlone = true; // or with the party, but then nobody is ready any more
                SetCalled(false);
            }
            else if (_step != JoinStep.Idle && step == JoinStep.Idle)
            {
                _wentAlone = true; // when that did not get through: nobody has pressed Ready since
            }

            _step = step;
            var account = _account.State == AccountState.LoggedIn || _account.State == AccountState.LoggedOut ? _account.AccountId : _of;
            if (step == JoinStep.Joined && _of.Length > 0)
            {
                // All tabs of a browser have one login. Another one's friends are not for this game.
                if (account != _of && State != SocialState.OtherAccount)
                {
                    _valid = _asked + 1;
                    (Now, State, IsBusy, _asking) = (null, SocialState.OtherAccount, false, false);
                    Version++;
                }
                else if (account == _of && State == SocialState.OtherAccount)
                {
                    Begin(account);
                }
            }
            else if (account != _of || State == SocialState.OtherAccount)
            {
                Begin(account);
            }
        }

        private void Begin(string account)
        {
            _of = account;
            _valid = _asked + 1;
            (Now, State, IsBusy, _asking, _failures, _next) = (null, SocialState.Off, false, false, 0, 0f);
            (Problem, IsCalled, _handled, _followed, _wentAlone) = (string.Empty, false, string.Empty, string.Empty, false);
            (_callOf, _callEnds) = (string.Empty, 0f);
            _seen.Clear();
            _invited.Clear();
            Version++;
        }

        private void SetCalled(bool isCalled)
        {
            if (IsCalled != isCalled)
            {
                IsCalled = isCalled;
                Version++;
            }
        }

        // ------------------------------------------------------------------ asking

        private void Ask()
        {
            _asking = true;
            var (number, sent) = (++_asked, _now());
            _account.Send<SocialResponse>(false, ApiRoutes.Social, null, (answer, code) =>
            {
                if (number < _valid)
                {
                    return; // a click came after it, or another account
                }

                _asking = false;
                if (_now() - sent > LateSeconds)
                {
                    _next = 0f;
                    return;
                }

                if (answer == null)
                {
                    Failed();
                    return;
                }

                Take(number, answer);
            });
        }

        private void Failed()
        {
            _next = _now() + Pauses[Math.Min(_failures, Pauses.Length - 1)];
            if (_failures++ == 0)
            {
                Version++;
            }
        }

        private void Take(int number, SocialResponse answer)
        {
            if (number < _shown)
            {
                return;
            }

            var isFirst = Now == null;
            var isPlaying = _join.Step == JoinStep.Joined;
            var changed = isFirst || _failures > 0 || !IsSame(Now, answer);
            _shown = number;
            _failures = 0;
            _next = _now() + (answer.pollSeconds > 0 ? answer.pollSeconds : isPlaying ? GamePollSeconds : MenuPollSeconds);
            Now = Whole(answer);
            foreach (var member in Now.party.members)
            {
                _invited.Remove(member.accountId); // came in: should they leave again, they are not "invited" any more
            }

            State = SocialState.On;
            if (changed)
            {
                Version++;
            }

            Notice(isPlaying);
            var party = Now.party;
            if (_callOf.Length > 0 && party.id != _callOf)
            {
                (_callOf, _callEnds) = (string.Empty, 0f); // left it, or was put out: nobody goes anywhere now
                SetCalled(false);
            }

            FollowServer(party);
            var start = party.called && party.startServerId == _account.ServerId ? party.id + "#" + party.startNo : string.Empty;
            if (start.Length > 0 && start != _handled)
            {
                _handled = start;
                BeCalled();
            }
            else if (isFirst && !party.called && !isPlaying && Me != null && Me.ready)
            {
                SetReady(false); // from before the page was loaded: nobody here has pressed it
            }
        }

        /// <summary>
        /// The leader's start takes everybody to its server. Once for each start: after that the player may choose another one.
        /// An older start moves nobody: its server is still in the answer, but the members may play elsewhere by now.
        /// </summary>
        private void FollowServer(PartyDto party)
        {
            var start = party.id + "#" + party.startNo;
            if (_join.Step == JoinStep.Idle && party.called && !string.IsNullOrEmpty(party.startServerId) && start != _followed)
            {
                _followed = start;
                _account.UseServer(party.startServerId);
            }
        }

        /// <summary>
        /// "Go with them" was pressed: to the server of the party's last start, if it still runs. The API does not say where
        /// a member really plays, so somebody who has changed the server since then is not found.
        /// </summary>
        public void GoToParty()
        {
            var server = Now?.party.startServerId;
            if (IsPartyPlaying && _join.Step == JoinStep.Idle && _account.Servers != null && Array.Exists(_account.Servers, s => s.id == server))
            {
                _account.UseServer(server);
            }
        }

        private void BeCalled()
        {
            if (_join.Step == JoinStep.Idle)
            {
                (_callOf, _callEnds, _nextTry) = (Now.party.id, _now() + CallSeconds, 0f);
                SetCalled(true);
            }
        }

        /// <summary>JSON leaves out what is empty.</summary>
        private static SocialResponse Whole(SocialResponse answer)
        {
            answer.friends ??= Array.Empty<FriendDto>();
            answer.requests ??= Array.Empty<FriendDto>();
            answer.sent ??= Array.Empty<FriendDto>();
            answer.blocked ??= Array.Empty<FriendDto>();
            answer.invites ??= Array.Empty<PartyInviteDto>();
            answer.party ??= new PartyDto();
            answer.party.id ??= string.Empty;
            answer.party.members ??= Array.Empty<PartyMemberDto>();
            return answer;
        }

        /// <summary>The player would see the same, so nothing is built again.</summary>
        private static bool IsSame(SocialResponse a, SocialResponse b) =>
            UnityEngine.JsonUtility.ToJson(a) == UnityEngine.JsonUtility.ToJson(Whole(b));

        private void Notice(bool isPlaying)
        {
            foreach (var invite in Now.invites)
            {
                Notice("i " + invite.partyId + invite.expiresAt, SocialNews.Invitation, invite.fromName, isPlaying);
            }

            foreach (var request in Now.requests)
            {
                Notice("f " + request.accountId, SocialNews.FriendRequest, request.characterName, isPlaying);
            }
        }

        private void Notice(string key, SocialNews news, string from, bool isPlaying)
        {
            if (_seen.Add(key) && isPlaying)
            {
                (News, NewsFrom) = (news, from);
                NewsNo++;
            }
        }

        // ------------------------------------------------------------------ what the buttons do

        public void AskFriend(string characterName, Action worked = null) =>
            Post(ApiRoutes.SocialFriendRequest, new SocialNameRequest { characterName = characterName }, worked);

        public void AnswerFriend(string accountId, bool accept) =>
            Post(ApiRoutes.SocialFriendAnswer, new SocialAccountRequest { accountId = accountId, accept = accept });

        /// <summary>Ends a friendship, or takes back a request.</summary>
        public void RemoveFriend(string accountId) => Post(ApiRoutes.SocialFriendRemove, new SocialAccountRequest { accountId = accountId });

        public void Block(string accountId) => Post(ApiRoutes.SocialBlock, new SocialAccountRequest { accountId = accountId });

        public void Unblock(string accountId) => Post(ApiRoutes.SocialUnblock, new SocialAccountRequest { accountId = accountId });

        public void Invite(string accountId) =>
            Post(ApiRoutes.PartyInvite, new SocialAccountRequest { accountId = accountId }, () => _invited[accountId] = _now());

        public void AnswerInvite(string partyId, bool accept) =>
            Post(ApiRoutes.PartyAnswer, new PartyAnswerRequest { partyId = partyId, accept = accept });

        public void LeaveParty() => Post(ApiRoutes.PartyLeave, null);

        public void Kick(string accountId) => Post(ApiRoutes.PartyKick, new SocialAccountRequest { accountId = accountId });

        public void MakeLeader(string accountId) => Post(ApiRoutes.PartyLeader, new SocialAccountRequest { accountId = accountId });

        public void SetReady(bool ready) => Post(ApiRoutes.PartyReady, new PartyReadyRequest { ready = ready });

        /// <summary>Calls everybody who waits in the menu, the player too.</summary>
        /// <remarks>The API does not call who still stands in the world. But who presses Start goes in, so it is not asked.</remarks>
        public void Start() => Post(ApiRoutes.PartyStart, new PartyStartRequest { serverId = _account.ServerId }, BeCalled);

        /// <summary>The player has read <see cref="Problem"/>: something else is done now.</summary>
        public void Forget()
        {
            if (Problem.Length > 0)
            {
                Problem = string.Empty;
                Version++;
            }
        }

        private void Post(string route, object body, Action worked = null)
        {
            if (IsBusy || State != SocialState.On)
            {
                return;
            }

            IsBusy = true;
            _asking = false;
            Problem = string.Empty;
            Version++;
            var (number, sent) = (++_asked, _now());
            _valid = number; // a question under way was asked before this click
            _account.Send<SocialResponse>(true, route, body, (answer, code) =>
            {
                if (number != _valid)
                {
                    return; // another account by now
                }

                IsBusy = false;
                _next = 0f;
                Problem = code;
                Version++;
                if (answer == null)
                {
                    return; // the next question tells how it stands
                }

                worked?.Invoke();
                if (_now() - sent <= LateSeconds)
                {
                    Take(number, answer);
                }
            });
        }

        // ------------------------------------------------------------------ going in together

        /// <summary>True when it is time to try: the party has started, and the last try is a moment ago.</summary>
        public bool WantsToGo => IsCalled && _now() >= _nextTry;

        /// <summary>The player is on the way in with the party.</summary>
        public void Went()
        {
            _nextTry = _now() + TryAgainSeconds;
            SetCalled(false);
        }

        private void OnEnded(JoinRefusal why)
        {
            // The character that played before is still leaving the world: that takes a few seconds.
            if (why == JoinRefusal.InWorld && _now() < _callEnds)
            {
                _step = JoinStep.Idle;
                SetCalled(true);
            }
            else
            {
                _callEnds = 0f;
            }
        }
    }
}
