using System;
using System.Collections.Generic;
using System.Linq;
using Game.Account;
using Game.Contracts.Accounts;
using Game.Contracts.Api;
using Game.Contracts.Characters;
using Game.Contracts.Common;
using Game.Core;
using Game.Net;
using Game.UI;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>The login, the renewing of its tokens and the tickets (ADR 011 S8), against an API that answers when told.</summary>
    public sealed class AccountClientTests
    {
        private sealed class Call
        {
            public string Route;
            public string Bearer;
            public object Body;
            public Action<int, string> Answer;
        }

        private sealed class FakeHttp : IApiHttp
        {
            public readonly List<Call> Open = new List<Call>();

            public void Get(string route, string bearer, Action<int, string> answer) => Post(route, bearer, null, answer);

            public void Post(string route, string bearer, object body, Action<int, string> answer, float seconds = 0f) =>
                Open.Add(new Call { Route = route, Bearer = bearer, Body = body, Answer = answer });

            public Call Take(string route)
            {
                var call = Open.FirstOrDefault(c => c.Route == route);
                Assert.That(call, Is.Not.Null, $"no call to {route}, but: {string.Join(", ", Open.Select(c => c.Route))}");
                Open.Remove(call);
                return call;
            }

            public void Refuse(string route, int status, string code) =>
                Take(route).Answer(status, JsonUtility.ToJson(new ApiErrorResponse { code = code, error = "x" }));
        }

        private sealed class FakeStore : ILoginStore
        {
            public string Token = string.Empty;

            public string Read() => Token;

            public void Write(string refreshToken) => Token = refreshToken;
        }

        private const string JoinRoute = "/api/characters/c1/join";

        private FakeHttp _http;
        private FakeStore _store;
        private AccountClient _account;

        [SetUp]
        public void SetUp()
        {
            _http = new FakeHttp();
            _store = new FakeStore();
            _account = new AccountClient(_http, _store, "1");
        }

        private static string Auth(string access, string refresh, string account = "a1") => JsonUtility.ToJson(new AuthResponse
        {
            accountId = account, name = "Sam", accessToken = access, refreshToken = refresh,
        });

        private static string List(params CharacterDto[] characters) => JsonUtility.ToJson(new CharacterListResponse
        {
            characters = characters, selectedCharacterId = characters.Length > 0 ? characters[0].id : string.Empty, maxCharacters = 3,
        });

        private void LogIn()
        {
            string code = null;
            _account.LogIn("Sam", "a long password", c => code = c);
            _http.Take(ApiRoutes.AuthLogin).Answer(200, Auth("access1", "refresh1"));
            Assert.That(code, Is.Empty);
        }

        private Func<TicketAnswer?> Ask()
        {
            TicketAnswer? got = null;
            _account.Get(answer => got = answer);
            return () => got;
        }

        [TestCase(401, AccountState.LoggedOut)]
        [TestCase(503, AccountState.Off)]
        [TestCase(404, AccountState.Off)]
        [TestCase(0, AccountState.Off)]
        public void WithoutALogin_TheApiTellsWhetherThereAreAccounts(int status, AccountState expected)
        {
            _account.Check();
            var ticket = Ask();
            Assert.That(ticket(), Is.Null, "waits for the check");
            _http.Take(ApiRoutes.Characters).Answer(status, string.Empty);
            Assert.That(_account.State, Is.EqualTo(expected));
            Assert.That(ticket().Value.Why, Is.EqualTo(JoinRefusal.None), "a server that does not save lets everybody in");
            Assert.That(ticket().Value.Ticket, Is.Empty);
            Assert.That(ticket().Value.HasNoLogin, Is.True, "so \"another version\" is not believed yet");
        }

        [Test]
        public void AStoredLogin_IsRenewed_AndTheNewTokenKept()
        {
            _store.Token = "refresh0";
            _account.Check();
            var call = _http.Take(ApiRoutes.AuthRefresh);
            Assert.That(((RefreshRequest)call.Body).refreshToken, Is.EqualTo("refresh0"));
            call.Answer(200, Auth("access1", "refresh1"));
            Assert.That(_account.State, Is.EqualTo(AccountState.LoggedIn));
            Assert.That(_store.Token, Is.EqualTo("refresh1"));
            Assert.That(Ask()().Value.Why, Is.EqualTo(JoinRefusal.LoginNeeded), "no character chosen yet: the menu opens");
        }

        [Test]
        public void AStoredLogin_ThatEnded_IsForgotten_ButNotWhenNobodyAnswers()
        {
            _store.Token = "refresh0";
            _account.Check();
            _http.Take(ApiRoutes.AuthRefresh).Answer(0, string.Empty);
            Assert.That(_account.State, Is.EqualTo(AccountState.Off));
            Assert.That(_store.Token, Is.EqualTo("refresh0"));

            _account.Check();
            _http.Refuse(ApiRoutes.AuthRefresh, 401, ApiErrorCodes.Unauthorized);
            Assert.That(_account.State, Is.EqualTo(AccountState.LoggedOut));
            Assert.That(_store.Token, Is.Empty);
        }

        [Test]
        public void ABannedAccount_IsLoggedOut_AndTheCheckEnds()
        {
            _store.Token = "refresh0";
            _account.Check();
            _http.Refuse(ApiRoutes.AuthRefresh, 403, ApiErrorCodes.Banned);
            Assert.That(_account.State, Is.EqualTo(AccountState.LoggedOut));
        }

        [Test]
        public void AnotherTabThatRenewedFirst_KeepsItsNewerToken()
        {
            _store.Token = "refresh0";
            _account.Check();
            _store.Token = "refresh2"; // the other tab
            _http.Take(ApiRoutes.AuthRefresh).Answer(200, Auth("access1", "refresh1"));
            Assert.That(_store.Token, Is.EqualTo("refresh2"));
            Assert.That(_account.State, Is.EqualTo(AccountState.LoggedIn));
        }

        [Test]
        public void ATokenRefusedBecauseAnotherTabUsedIt_IsTriedAgainWithTheNewOne()
        {
            _store.Token = "refresh0";
            _account.Check();
            _store.Token = "refresh2";
            _http.Refuse(ApiRoutes.AuthRefresh, 401, ApiErrorCodes.Unauthorized);
            var again = _http.Take(ApiRoutes.AuthRefresh);
            Assert.That(((RefreshRequest)again.Body).refreshToken, Is.EqualTo("refresh2"));
            again.Answer(200, Auth("access3", "refresh3"));
            Assert.That(_store.Token, Is.EqualTo("refresh3"));
        }

        [Test]
        public void AnOldAccessToken_IsRenewedOnce_ForAllCallsTogether()
        {
            LogIn();
            var codes = new List<string>();
            _account.LoadCharacters(codes.Add);
            _account.LoadStash((_, code) => codes.Add(code));
            _http.Take(ApiRoutes.Characters).Answer(401, string.Empty);
            _http.Take(ApiRoutes.Stash).Answer(401, string.Empty);
            _http.Take(ApiRoutes.AuthRefresh).Answer(200, Auth("access2", "refresh2"));
            Assert.That(_http.Open.Count(c => c.Route == ApiRoutes.AuthRefresh), Is.Zero);
            var list = _http.Take(ApiRoutes.Characters);
            Assert.That(list.Bearer, Is.EqualTo("access2"));
            list.Answer(200, List(new CharacterDto { id = "c1", name = "Ann" }));
            _http.Take(ApiRoutes.Stash).Answer(401, string.Empty); // and not a third time
            Assert.That(codes, Has.Count.EqualTo(2));
            Assert.That(_http.Open, Is.Empty);
            Assert.That(_account.Characters.Single().name, Is.EqualTo("Ann"));
        }

        [Test]
        public void LoggingOut_IsNotUndoneByARenewUnderWay()
        {
            LogIn();
            _account.LoadCharacters(_ => { });
            _http.Take(ApiRoutes.Characters).Answer(401, string.Empty);
            var renew = _http.Take(ApiRoutes.AuthRefresh);
            _account.LogOut();
            renew.Answer(200, Auth("access2", "refresh2"));
            Assert.That(_account.State, Is.EqualTo(AccountState.LoggedOut));
            Assert.That(_store.Token, Is.Empty);
            Assert.That(_http.Open.Select(c => c.Bearer), Is.EqualTo(new[] { "access1", "access2" }), "both ended on the API");
        }

        [Test]
        public void LoggingOut_WithAnOldAccessToken_EndsTheLoginOnTheApi()
        {
            LogIn();
            _account.LogOut();
            Assert.That(_account.State, Is.EqualTo(AccountState.LoggedOut));
            _http.Take(ApiRoutes.AuthLogout).Answer(401, string.Empty);
            var renew = _http.Take(ApiRoutes.AuthRefresh);
            Assert.That(((RefreshRequest)renew.Body).refreshToken, Is.EqualTo("refresh1"));
            renew.Answer(200, Auth("access2", "refresh2"));
            var again = _http.Take(ApiRoutes.AuthLogout);
            Assert.That(again.Bearer, Is.EqualTo("access2"));
            again.Answer(401, string.Empty);
            Assert.That(_http.Open, Is.Empty);
            Assert.That(_store.Token, Is.Empty);
            Assert.That(_account.State, Is.EqualTo(AccountState.LoggedOut));
        }

        [Test]
        public void TheSameCharactersAgain_AreNoChange()
        {
            LogIn();
            var changes = 0;
            _account.Changed += () => changes++;
            void Load(bool inWorld)
            {
                _account.LoadCharacters(_ => { });
                _http.Take(ApiRoutes.Characters).Answer(200, List(new CharacterDto { id = "c1", name = "Ann", inWorld = inWorld }));
            }

            Load(true);
            Load(true);
            Assert.That(changes, Is.EqualTo(1));
            Load(false);
            Assert.That(changes, Is.EqualTo(2));
            Assert.That(_account.InWorld, Is.Null);
        }

        [Test]
        public void AWrongPassword_ChangesNothing()
        {
            _account.Check();
            _http.Take(ApiRoutes.Characters).Answer(401, string.Empty);
            string code = null;
            _account.LogIn("Sam", "wrong password", c => code = c);
            _http.Refuse(ApiRoutes.AuthLogin, 401, ApiErrorCodes.WrongLogin);
            Assert.That(code, Is.EqualTo(ApiErrorCodes.WrongLogin));
            Assert.That(_account.State, Is.EqualTo(AccountState.LoggedOut));
            Assert.That(_store.Token, Is.Empty);
        }

        [TestCase(409, ApiErrorCodes.ServerOffline, JoinRefusal.None, true)]
        [TestCase(503, ApiErrorCodes.Disabled, JoinRefusal.None, true)]
        [TestCase(409, ApiErrorCodes.InWorld, JoinRefusal.InWorld, false)]
        [TestCase(403, ApiErrorCodes.Banned, JoinRefusal.Banned, false)]
        [TestCase(404, ApiErrorCodes.UnknownCharacter, JoinRefusal.LoginNeeded, false)]
        [TestCase(429, ApiErrorCodes.TooManyRequests, JoinRefusal.NotReady, false)]
        [TestCase(502, "", JoinRefusal.NotReady, false)]
        public void WithoutATicket_TheReasonDecides(int status, string code, JoinRefusal why, bool isProbe)
        {
            LogIn();
            _account.Play("c1");
            var ticket = Ask();
            _http.Refuse(JoinRoute, status, code);
            Assert.That(ticket().Value.Why, Is.EqualTo(why));
            Assert.That(ticket().Value.IsProbe, Is.EqualTo(isProbe));
        }

        [Test]
        public void ATicket_IsForTheChosenCharacter_AndAskedForAnewEachTime()
        {
            LogIn();
            _account.Play("c1");
            var ticket = Ask();
            var call = _http.Take(JoinRoute);
            Assert.That(((JoinTicketRequest)call.Body).serverId, Is.EqualTo("1"));
            call.Answer(200, JsonUtility.ToJson(new JoinTicketResponse { ticket = "t1" }));
            Assert.That(ticket().Value.Ticket, Is.EqualTo("t1"));
            ticket = Ask();
            _http.Take(JoinRoute).Answer(200, JsonUtility.ToJson(new JoinTicketResponse { ticket = "t2" }));
            Assert.That(ticket().Value.Ticket, Is.EqualTo("t2"));
        }

        [Test]
        public void ALoginOfSomebodyElse_InAnotherTab_EndsTheGameOfThisOne()
        {
            LogIn();
            _account.Play("c1");
            var ticket = Ask();
            _store.Token = "refresh-of-b";
            _http.Take(JoinRoute).Answer(401, string.Empty);
            _http.Take(ApiRoutes.AuthRefresh).Answer(200, Auth("access-b", "refresh-b2", "b1"));
            foreach (var call in _http.Open.ToArray())
            {
                call.Answer(200, JsonUtility.ToJson(new JoinTicketResponse { ticket = "t" }));
            }

            Assert.That(ticket().Value.Why, Is.EqualTo(JoinRefusal.LoginNeeded));
            Assert.That(_account.Playing, Is.Empty);
            Assert.That(_account.AccountId, Is.EqualTo("b1"));
        }

        [Test]
        public void AClick_IsNotRepeatedAsSomebodyElse()
        {
            LogIn();
            string code = null;
            _account.Send<CharacterListResponse>(true, "/api/click", null, (_, c) => code = c);
            _http.Take("/api/click").Answer(401, string.Empty);
            _http.Take(ApiRoutes.AuthRefresh).Answer(200, Auth("access2", "refresh2", "b1"));
            Assert.That(code, Is.EqualTo(ApiErrorCodes.Unauthorized));
            Assert.That(_http.Open, Is.Empty);
        }

        [Test]
        public void ABot_MakesItsAccountAndCharacter_AndGetsATicket()
        {
            var bot = new BotAccount(_account, "Bot-1", "a long password");
            TicketAnswer? got = null;
            bot.Get(answer => got = answer);
            _http.Refuse(ApiRoutes.AuthLogin, 401, ApiErrorCodes.WrongLogin);
            _http.Take(ApiRoutes.Accounts).Answer(201, Auth("access1", "refresh1"));
            _http.Take(ApiRoutes.Characters).Answer(200, List());
            var make = _http.Take(ApiRoutes.Characters);
            Assert.That(((CreateCharacterRequest)make.Body).name, Is.EqualTo("Bot-1"));
            make.Answer(201, List(new CharacterDto { id = "c1", name = "Bot-1" }));
            _http.Take(JoinRoute).Answer(200, JsonUtility.ToJson(new JoinTicketResponse { ticket = "t1" }));
            Assert.That(got.Value.Ticket, Is.EqualTo("t1"));
        }

        [TestCase(null, "wss://game.example/play/1", "https://game.example", "1")]
        [TestCase(null, "ws://localhost:8000/play/2", "http://localhost:8000", "2")]
        [TestCase(null, "ws://127.0.0.1:7770", null, "1")]
        [TestCase(null, "udp://127.0.0.1:7771", null, "1")]
        [TestCase("http://localhost:8080/", "ws://127.0.0.1:7770", "http://localhost:8080", "1")]
        [TestCase("ftp://x", "ws://127.0.0.1:7770", null, "1")]
        public void TheApi_IsOnTheHostOfTheProxy(string api, string server, string origin, string serverId)
        {
            Assert.That(ApiAddress.Of(api, server, out var id), Is.EqualTo(origin));
            Assert.That(id, Is.EqualTo(serverId));
        }

        [TestCase("wss://game.example/play/1", "2", "wss://game.example:443/play/2")]
        [TestCase("wss://game.example/play/1", "../admin", "wss://game.example:443/play/1")]
        [TestCase("ws://127.0.0.1:7770", "2", "ws://127.0.0.1:7770/")]
        [TestCase("udp://127.0.0.1:7771", "2", "udp://127.0.0.1:7771")]
        public void AnotherServer_IsAnotherPathOfTheProxy(string address, string server, string expected)
        {
            Assert.That(NetEndpoint.TryParse(address, out var target, out _), Is.True);
            Assert.That(ApiAddress.To(target, server).Url, Is.EqualTo(expected));
            Assert.That(ApiAddress.To(default, server).Path, Is.Null.Or.Empty);
        }

        [Test]
        public void TheServer_ChangesOnlyInTheMenu_AndTheTicketsGoWithIt()
        {
            LogIn();
            Assert.That(_account.UseServer("Not an id"), Is.False);
            Assert.That(_account.UseServer("2") && _account.ServerId == "2", Is.True);
            _account.Play("c1");
            Assert.That(_account.UseServer("1"), Is.False, "the character has to come back to where it is");
            Assert.That(_account.ServerId, Is.EqualTo("2"));
        }

        // ------------------------------------------------------------------ the menu's rules

        [TestCase("Sam", true)]
        [TestCase("a_b-9", true)]
        [TestCase("ab", false)]
        [TestCase("9ab", false)]
        [TestCase("a b", false)]
        [TestCase("åke", false)]
        [TestCase("abcdefghijklmnopqrstu", false)]
        public void Names_AreCheckedBeforeSending(string name, bool isGood) =>
            Assert.That(MenuText.NameProblem(name).Length == 0, Is.EqualTo(isGood));

        [Test]
        public void EveryErrorAPlayerCanGet_HasWords()
        {
            foreach (JoinRefusal why in Enum.GetValues(typeof(JoinRefusal)))
            {
                Assert.That(MenuText.Of(why).Length == 0, Is.EqualTo(why == JoinRefusal.None || why == JoinRefusal.LoginNeeded), why.ToString());
            }

            Assert.That(MenuText.Of("something new"), Is.Not.Empty);
        }

        [TestCase(0, "Too many tries. Wait a minute.")]
        [TestCase(5, "Too many tries. Wait a few seconds.")]
        [TestCase(60, "Too many tries. Wait a minute.")]
        [TestCase(61, "Too many tries. Wait 2 minutes.")]
        [TestCase(3600, "Too many tries. Wait 60 minutes.")]
        public void TheWait_IsToldInWords(int seconds, string expected) => Assert.That(MenuText.TooMany(seconds), Is.EqualTo(expected));

        [Test]
        public void TheWaitOfARefusedAccount_IsKept_UntilTheNextTry()
        {
            _account.Register("Sam", "a long password", string.Empty, _ => { });
            _http.Take(ApiRoutes.Accounts).Answer(429, JsonUtility.ToJson(new ApiErrorResponse
            {
                code = ApiErrorCodes.TooManyRequests, error = "x", retryAfterSeconds = 2400,
            }));
            Assert.That(_account.WaitSeconds, Is.EqualTo(2400));

            _account.LogIn("Sam", "a long password", _ => { });
            _http.Take(ApiRoutes.AuthLogin).Answer(429, "{\"code\":\"too_many_requests\",\"error\":\"x\"}"); // an API from before
            Assert.That(_account.WaitSeconds, Is.Zero);
        }

        [Test]
        public void ThePauseMenu_OpensWhenTheMouseIsFree_ButNotForAnotherScreenOrARefusedCapture()
        {
            const float frame = 0.1f;
            bool Run(ref PauseWatch watch, bool locked, bool screen, int frames)
            {
                var open = false;
                for (var i = 0; i < frames; i++)
                {
                    open |= watch.Step(locked, screen, false, false, frame);
                }

                return open;
            }

            var w = default(PauseWatch);
            Assert.That(Run(ref w, false, false, 50), Is.False, "never caught: just joined");
            Assert.That(Run(ref w, true, false, 10), Is.False);
            Assert.That(Run(ref w, false, true, 50), Is.False, "the inventory");
            Assert.That(Run(ref w, true, false, 10), Is.False);
            Assert.That(Run(ref w, false, false, 2), Is.False);
            Assert.That(Run(ref w, false, false, 2), Is.True);
            Assert.That(Run(ref w, false, false, 50), Is.False, "once");
            Assert.That(Run(ref w, true, false, 2), Is.False);
            Assert.That(Run(ref w, false, false, 50), Is.False, "the browser refused");
            Assert.That(w.Step(false, false, true, false, frame), Is.True, "Escape with a free mouse");

            Assert.That(Run(ref w, true, false, 10), Is.False);
            Assert.That(Run(ref w, false, true, 5), Is.False, "the chat");
            for (var i = 0; i < 20; i++)
            {
                Assert.That(w.Step(false, false, false, true, frame), Is.False, "the key that closed it is still down");
            }

            Assert.That(Run(ref w, false, false, 2), Is.False, "it came up: the browser gives the mouse back now");
            Assert.That(Run(ref w, false, false, 2), Is.True, "or it does not");
        }

        [Test]
        public void ThePauseMenu_StaysShut_WhileTheButtonThatClosedTheMapIsHeld()
        {
            const float frame = 0.1f;
            var w = default(PauseWatch);
            for (var i = 0; i < 10; i++)
            {
                Assert.That(w.Step(true, false, false, false, frame), Is.False);
            }

            Assert.That(w.Step(false, true, false, true, frame), Is.False, "the map is open; its X goes down");
            for (var i = 0; i < 10; i++)
            {
                Assert.That(w.Step(false, false, false, true, frame), Is.False, "the map closed on button down; the button is held");
            }

            Assert.That(w.Step(true, false, false, false, frame), Is.False, "it came up and the browser caught the mouse");
            Assert.That(w.Step(false, false, false, false, frame), Is.False);
        }
    }
}
