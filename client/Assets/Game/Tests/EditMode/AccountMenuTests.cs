using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Game.Account;
using Game.Contracts.Accounts;
using Game.Contracts.Api;
using Game.Contracts.Characters;
using Game.Contracts.Common;
using Game.Contracts.Items;
using Game.Contracts.Servers;
using Game.Contracts.Stash;
using Game.Core;
using Game.DevTools.Editor;
using Game.Net;
using Game.UI;
using Game.Weapons;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Game.Tests.EditMode
{
    /// <summary>The menu's pages: what stands beside the characters, going in with the party, and the stash (ADR 019, 020).</summary>
    public sealed class AccountMenuTests : IApiHttp, ILoginStore, IMenuSide
    {
        private readonly List<(string Route, object Body, Action<int, string> Answer)> _open =
            new List<(string, object, Action<int, string>)>();

        private AccountMenu _menu;
        private AccountClient _account;
        private ClientJoin _join;
        private IMenuDoor _door;
        private RectTransform _place;
        private int _shown, _hidden;
        private string _token = string.Empty;
        private string _lastWorld = string.Empty;

        void IApiHttp.Get(string route, string bearer, Action<int, string> answer) => _open.Add((route, null, answer));

        void IApiHttp.Post(string route, string bearer, object body, Action<int, string> answer, float seconds) => _open.Add((route, body, answer));

        string ILoginStore.Read() => _token;

        void ILoginStore.Write(string refreshToken) => _token = refreshToken;

        void IMenuSide.Build(RectTransform place, Font font, IMenuDoor door) => (_place, _door) = (place, door);

        void IMenuSide.Update(bool isShown) => _ = isShown ? _shown++ : _hidden++;

        [SetUp]
        public void SetUp()
        {
            _open.Clear();
            (_shown, _hidden) = (0, 0);
            AccountMenu.Side = () => this;
            _account = new AccountClient(this, this, "1");
            _join = new ClientJoin(new ReconnectBackoff(), _ => true, () => 0f, 1ul) { Tickets = _account };
            _account.LogIn("Sam", "a long password", _ => { });
            Answer(ApiRoutes.AuthLogin, new AuthResponse { accountId = "a1", name = "Sam", accessToken = "x", refreshToken = "y" });
            _menu = new GameObject("Menu").AddComponent<AccountMenu>();
            _lastWorld = string.Empty;
            _menu.Use(_account, _join, new LastWorld(() => _lastWorld, text => _lastWorld = text));
            _join.Play(default); // the page's own first try: nobody has chosen a character
            _menu.Step();
        }

        [TearDown]
        public void TearDown()
        {
            AccountMenu.Side = null;
            Object.DestroyImmediate(_menu.gameObject);
            foreach (var events in Resources.FindObjectsOfTypeAll<EventSystem>())
            {
                Object.DestroyImmediate(events.gameObject); // the next test may count them
            }

            foreach (var screen in Resources.FindObjectsOfTypeAll<SettingsScreen>()) Object.DestroyImmediate(screen.gameObject);
            UiEvents.Clear();
            Game.Player.PlayerInputSampler.CloseScreens();
        }

        private void Answer(string route, object answer)
        {
            var at = _open.FindIndex(c => c.Route == route);
            Assert.That(at, Is.GreaterThanOrEqualTo(0), $"no call to {route}, but: {string.Join(", ", _open.Select(c => c.Route))}");
            var call = _open[at];
            _open.RemoveAt(at);
            call.Answer(200, JsonUtility.ToJson(answer));
        }

        private void Characters(string selected, string inWorld = null, params string[] ids)
        {
            Answer(ApiRoutes.Characters, List(selected, inWorld, ids));
            _menu.Step();
        }

        private static CharacterListResponse List(string selected, string inWorld, params string[] ids) => new CharacterListResponse
        {
            characters = ids.Select(id => new CharacterDto { id = id, name = "Name" + id, inWorld = id == inWorld }).ToArray(),
            selectedCharacterId = selected, maxCharacters = 3,
        };

        private void Click(string name, int index = 0)
        {
            _menu.GetComponentsInChildren<Button>().Where(b => b.name == name).ElementAt(index).onClick.Invoke();
            _menu.Step();
        }

        private bool Says(string text) => _menu.GetComponentsInChildren<Text>().Any(t => t.text.Contains(text));

        [Test]
        public void TheSide_IsShownOnlyBesideTheCharacters()
        {
            Assert.That(_door.HasCharacter || _door.IsFree, Is.False, "the characters are not there yet");
            Characters("c1", null, "c1");
            Assert.That(_place.gameObject.activeInHierarchy, Is.True);
            Assert.That(_shown, Is.GreaterThan(0));
            Assert.That(_door.HasCharacter && _door.IsFree, Is.True);
            Click("Stash");
            Assert.That(_place.gameObject.activeInHierarchy, Is.False);
            Assert.That(_hidden, Is.GreaterThan(0), "a call has to come through here too");
        }

        private sealed class Numbers : IJoinContent
        {
            public void Prepare(long version, Action<JoinRefusal> ready) => ready(JoinRefusal.None);

            public void Cancel()
            {
            }
        }

        /// <summary>ADR 040: the server plays with published numbers, and the API starts again just when the page opens.</summary>
        [TestCase("")]
        [TestCase("stored")]
        public void APageOpenedWhileTheAccountsAreAway_IsNotStuck(string login)
        {
            _account.LogOut();
            _menu.Step();
            while (_open.Count > 0)
            {
                Refuse(_open[0].Route, 0, string.Empty); // the menu waits for each of its calls
            }

            _token = login;
            var route = login.Length > 0 ? ApiRoutes.AuthRefresh : ApiRoutes.Characters;
            _account.Check();
            _join.Content = new Numbers();
            _join.Play(default);
            Refuse(route, 503, string.Empty);
            Assert.That(_join.Step, Is.EqualTo(JoinStep.Connecting), "a server that saves nothing lets everybody in");
            _join.OnRefused(JoinRefusal.OtherVersion);
            _join.OnStopped();
            _menu.Step();
            Assert.That(Says("The accounts do not answer."), Is.True);
            Assert.That(Says("There is a new version"), Is.False);

            if (login.Length > 0)
            {
                Answer(route, new AuthResponse { accountId = "a1", name = "Sam", accessToken = "x", refreshToken = "z" });
                _menu.Step();
                Characters("c1", null, "c1");
                Assert.That(Says("Namec1"), Is.True, "in again, without loading the page");
                return;
            }

            Refuse(route, 401, string.Empty);
            Assert.That(Says("The accounts do not answer."), Is.False);
            Assert.That(_menu.GetComponentsInChildren<InputField>(), Is.Not.Empty, "the login");
        }

        [Test]
        public void ARow_SelectsWhoGoesInWithTheParty()
        {
            Characters("c1", null, "c1", "c2");
            Click("Row", 1);
            Assert.That(_door.IsFree, Is.False, "until the API knows it");
            Answer(ApiRoutes.WithId(ApiRoutes.CharacterSelect, "c2"), List("c2", null, "c1", "c2"));
            _menu.Step();
            Assert.That(_door.IsFree, Is.True);
            _door.GoIn(true);
            Assert.That(_account.Playing, Is.EqualTo("c2"));
            Assert.That(_join.IsAutomatic, Is.True, "nobody pressed Play: it takes no character from another window");
            _menu.Step();
            Assert.That(Says("Your party starts."), Is.True);
            Assert.That(_door.IsFree, Is.False);
        }

        [Test]
        public void AnotherTabLoggedInAsSomebodyElse_ThenTheirCharactersAreLoaded()
        {
            Characters("c1", null, "c1");
            _account.LogIn("Kim", "a long password", _ => { });
            Answer(ApiRoutes.AuthLogin, new AuthResponse { accountId = "a2", name = "Kim", accessToken = "x", refreshToken = "y" });
            _menu.Step();
            _menu.Step();
            Assert.That(Says("Make your first character"), Is.False);
            Characters("k1", null, "k1");
            Assert.That(Says("Namek1"), Is.True);
        }

        [Test]
        public void GoWithThem_IsAnOrdinaryPlay()
        {
            Characters("c1", null, "c1");
            _door.GoIn(false);
            Assert.That(_join.IsAutomatic, Is.False);
            Assert.That(_join.Step, Is.EqualTo(JoinStep.Ticket));
        }

        [Test]
        public void AnotherCharacterInTheWorld_HoldsItUp_TheSelectedOneDoesNot()
        {
            Characters("c1", "c2", "c1", "c2");
            Assert.That(_door.HasCharacter, Is.True);
            Assert.That(_door.IsFree, Is.False);
            _door.GoIn(true);
            Assert.That(_join.Step, Is.EqualTo(JoinStep.Idle));
        }

        [Test]
        public void TheSelectedCharacterInTheWorld_GoesBackIn()
        {
            Characters("c1", "c1", "c1", "c2");
            Assert.That(_door.IsFree, Is.True);
        }

        [Test]
        public void ACallInTheStash_GoesIn_ButNotDuringAMove()
        {
            Characters("c1", null, "c1");
            OpenStash(5, new ItemDto { itemId = "i1", definitionId = "x", slot = 0, quantity = 1 });
            Click("Cell");
            Assert.That(_door.IsFree, Is.False);
            Answer(ApiRoutes.StashWithdraw, new StashMoveResponse { item = new ItemDto { itemId = "i1", definitionId = "x", quantity = 1 } });
            Assert.That(_door.IsFree, Is.True);
            _door.GoIn(true);
            _menu.Step();
            Assert.That(Says("Your party starts."), Is.True);
        }

        [Test]
        public void AnItemAboveTheLimit_HasACell()
        {
            Characters("c1", null, "c1");
            OpenStash(5, new ItemDto { itemId = "i1", definitionId = "x", slot = 12, quantity = 1 });
            Assert.That(_menu.GetComponentsInChildren<Image>().Count(i => i.name == "Cell"), Is.EqualTo(13));
            Assert.That(AccountMenu.StashCells(5, new List<ItemDto>()), Is.EqualTo(5));
            Assert.That(AccountMenu.StashCells(5, new List<ItemDto> { new ItemDto { slot = int.MaxValue } }), Is.EqualTo(10000));
        }

        /// <summary>ADR 040: until a server let the page in, nobody knows how many rounds its magazines hold.</summary>
        [Test]
        public void TheSizeOfAMagazine_IsSaidOnlyAfterTheFirstJoin()
        {
            var before = WeaponCatalog.Active;
            WeaponCatalog.SetActive(UnityEditor.AssetDatabase.LoadAssetAtPath<WeaponCatalog>(StarterWeaponsGenerator.CatalogPath));
            try
            {
                var gun = new ItemDto { itemId = "i1", definitionId = "weapon.ar_carbine", slot = 0, quantity = 1, loadedRounds = 7 };
                Characters("c1", null, "c1");
                OpenStash(5, gun);
                PointAtTheGun();
                Assert.That(Says(", 7 rounds"), Is.True);

                _door.GoIn(false);
                Answer(ApiRoutes.WithId(ApiRoutes.CharacterJoin, "c1"), new JoinTicketResponse { ticket = "t" });
                _join.OnAccepted();
                _join.Leave();
                _menu.Step();
                Characters("c1", null, "c1");
                OpenStash(5, gun);
                PointAtTheGun();
                Assert.That(Says(", 7 / "), Is.True);
            }
            finally
            {
                WeaponCatalog.SetActive(before);
            }
        }

        private void PointAtTheGun() => _menu.GetComponentsInChildren<IPointerEnterHandler>()
            .First(h => h is MonoBehaviour m && m.name == "Cell" && !(h is Selectable)).OnPointerEnter(new PointerEventData(EventSystem.current));

        private void Refuse(string route, int status, string body)
        {
            var at = _open.FindIndex(c => c.Route == route);
            Assert.That(at, Is.GreaterThanOrEqualTo(0), $"no call to {route}");
            var call = _open[at];
            _open.RemoveAt(at);
            call.Answer(status, body);
            _menu.Step();
        }

        private static ServerDto Server(string id, string name, int players, int places) =>
            new ServerDto { id = id, name = name, mapId = "aldervale", players = players, places = places };

        private void OnAPageWithAProxy()
        {
            NetEndpoint.TryParse("wss://game.example/play/1", out var page, out _);
            _join.Play(page); // no character yet, so the menu stays
            _menu.Step();
        }

        private void Servers(params ServerDto[] servers)
        {
            Answer(ApiRoutes.Servers, new ServerListResponse { servers = servers });
            _menu.Step();
            _menu.Step();
        }

        private bool Has(string button) => _menu.GetComponentsInChildren<Button>().Any(b => b.name == button);

        [Test]
        public void OneServer_IsALine_AndNoList()
        {
            OnAPageWithAProxy();
            Characters("c1", null, "c1");
            Servers(Server("1", "Alder Vale", 3, 24));
            Assert.That(Says("Alder Vale   3 / 24 players"), Is.True);
            Assert.That(Has("Other servers"), Is.False);
        }

        [Test]
        public void AnOlderApi_ShowsNothing_AndOnePlaysAsBefore()
        {
            OnAPageWithAProxy();
            Characters("c1", null, "c1");
            Refuse(ApiRoutes.Servers, 404, string.Empty);
            Assert.That(Says("players") || Says("Server 1") || Has("Other servers"), Is.False);
            Click("Play");
            Assert.That(_join.Target.Url, Is.EqualTo("wss://game.example:443/play/1"));
            Assert.That(((JoinTicketRequest)_open.Single(c => c.Route == ApiRoutes.WithId(ApiRoutes.CharacterJoin, "c1")).Body).serverId, Is.EqualTo("1"));
        }

        [Test]
        public void AnotherServer_ChangesTheTicketAndTheAddress()
        {
            OnAPageWithAProxy();
            Characters("c1", null, "c1");
            Servers(Server("1", "First", 24, 24), Server("2", "Second", 0, 0));
            Assert.That(Says("First   24 / 24 players   full"), Is.True);
            Click("Other servers");
            _menu.Step();
            Assert.That(_place.gameObject.activeInHierarchy, Is.False);
            Assert.That(Says("Second   0 players"), Is.True);
            Click("Choose");
            _menu.Step();
            Assert.That(Says("Second"), Is.True);
            Assert.That(Says("First"), Is.False, "back on the characters");
            Click("Play");
            Assert.That(_join.Target.Url, Is.EqualTo("wss://game.example:443/play/2"));
            Assert.That(((JoinTicketRequest)_open.Single(c => c.Route == ApiRoutes.WithId(ApiRoutes.CharacterJoin, "c1")).Body).serverId, Is.EqualTo("2"));
        }

        [Test]
        public void TheOwnServerIsGone_SaysSo()
        {
            OnAPageWithAProxy();
            Characters("c1", null, "c1");
            Servers(Server("2", "Second", 1, 24));
            Assert.That(Says("Server 1 is not there right now."), Is.True);
            Assert.That(Has("Other servers"), Is.True);
        }

        [Test]
        public void TheCodeField_ComesWhenTheApiAsksForIt()
        {
            _account.LogOut();
            _menu.Step();
            Field("Name").text = "Kim";
            Field("Password").text = "a long password";
            Assert.That(_menu.GetComponentsInChildren<InputField>().Any(f => f.name == "Invite"), Is.False);
            Click("New account");
            Type(Field("Password")); // the player's cursor is still there
            Refuse(ApiRoutes.Accounts, 403, JsonUtility.ToJson(new ApiErrorResponse { code = ApiErrorCodes.InviteNeeded, error = "x" }));
            Assert.That(_menu.Focused, Is.EqualTo("Invite"));
            Assert.That(Says("needs an invite code"), Is.True);
            Assert.That(Field("Name").text, Is.EqualTo("Kim"));
            Field("Invite").text = " first ";
            Click("New account");
            Assert.That(((CredentialsRequest)_open.Single(c => c.Route == ApiRoutes.Accounts).Body).invite, Is.EqualTo("first"));
            Refuse(ApiRoutes.Accounts, 403, JsonUtility.ToJson(new ApiErrorResponse { code = ApiErrorCodes.InviteWrong, error = "x" }));
            Assert.That(Says("not right"), Is.True);
            Click("New account");
            Answer(ApiRoutes.Accounts, new AuthResponse { accountId = "a3", name = "Kim", accessToken = "x", refreshToken = "y" });
            _account.LogOut();
            _menu.Step();
            Assert.That(_menu.GetComponentsInChildren<InputField>().Any(f => f.name == "Invite"), Is.False);
        }

        [Test]
        public void TooManyNewAccounts_SaysHowLongToWait()
        {
            _account.LogOut();
            _menu.Step();
            Field("Name").text = "Kim";
            Field("Password").text = "a long password";
            Click("New account");
            Refuse(ApiRoutes.Accounts, 429, JsonUtility.ToJson(new ApiErrorResponse
            {
                code = ApiErrorCodes.TooManyRequests, error = "x", retryAfterSeconds = 2400,
            }));
            Assert.That(Says("Wait 40 minutes."), Is.True);
        }

        /// <summary>The API had made the character and only its answer got lost; the next try says that the name is taken.</summary>
        [TestCase(0, "", "No answer.")]
        [TestCase(409, ApiErrorCodes.NameTaken, "That name is taken.")]
        public void ACharacterMadeWithoutAnAnswer_IsShown(int status, string code, string said)
        {
            Characters("c1", null, "c1"); // the page's own first try
            Characters("c1", null, "c1"); // the menu's
            _menu.Step();
            Assert.That(_open.Any(c => c.Route == ApiRoutes.Characters), Is.False, "nobody asks again by itself");
            Field("NewName").text = "Hero";
            Click("Make");
            Refuse(ApiRoutes.Characters, status, code.Length > 0 ? JsonUtility.ToJson(new ApiErrorResponse { code = code, error = "x" }) : string.Empty);
            Assert.That(Says(said), Is.True);
            Characters("c1", null, "c1", "c2"); // the list, asked for again
            Assert.That(Says("Namec2"), Is.True);
        }

        /// <summary>As if the cursor were in it: outside play mode a field never gets that far by itself.</summary>
        private static void Type(InputField field)
        {
            typeof(InputField).GetField("m_AllowInput", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(field, true);
            Assert.That(field.isFocused, Is.True);
        }

        [Test]
        public void AfterALoadedPage_PlayLeadsWhereTheBodyStands()
        {
            _lastWorld = "c1 2";
            OnAPageWithAProxy();
            Characters("c1", "c1", "c1");
            Servers(Server("1", "First", 1, 24), Server("2", "Second", 1, 24));
            Assert.That(_account.ServerId, Is.EqualTo("2"));
            Assert.That(Says("Play takes you back at once."), Is.True);
            Click("Other servers");
            Click("Choose"); // the first one
            Characters("c1", "c1", "c1");
            Assert.That(_account.ServerId, Is.EqualTo("1"), "what the player chose stays");
            Assert.That(Says("takes you back"), Is.False);
            Assert.That(Says("It is on Second."), Is.True);
        }

        [Test]
        public void ABodyFromAnotherComputer_PromisesNothing_WhenThereAreMoreServers()
        {
            _lastWorld = "c9 2";
            OnAPageWithAProxy();
            Characters("c1", "c1", "c1");
            Assert.That(_account.ServerId, Is.EqualTo("1"));
            Assert.That(Says("Play takes you back at once."), Is.True, "there is only one server");
            Servers(Server("1", "First", 1, 24), Server("2", "Second", 1, 24));
            Assert.That(Says("leaves the world after a few seconds."), Is.True);
            Assert.That(Says("takes you back"), Is.False);
        }

        [Test]
        public void WhereACharacterPlays_IsRemembered_ButACharacterThatHasLeftStartsOnThePagesServer()
        {
            OnAPageWithAProxy();
            Characters("c1", null, "c1");
            _account.UseServer("2");
            Click("Play");
            Answer(ApiRoutes.WithId(ApiRoutes.CharacterJoin, "c1"), new JoinTicketResponse { ticket = "t", serverId = "2" });
            _join.OnAccepted();
            Assert.That(_lastWorld, Is.EqualTo("c1 2"));

            var next = new AccountClient(this, this, "1");
            Assert.That(next.ServerIsChosen, Is.False);
            Assert.That(new LastWorld(() => _lastWorld, _ => { }).ServerOf("c1"), Is.EqualTo("2"));
            foreach (var broken in new[] { null, "", "c1", "c1 ", "c1 ../x", "c1 2 3" })
            {
                Assert.That(new LastWorld(() => broken, _ => { }).ServerOf("c1"), Is.Empty);
            }

            Assert.That(new LastWorld(() => " 2", _ => { }).ServerOf(string.Empty), Is.Empty);
        }

        private InputField Field(string name) => _menu.GetComponentsInChildren<InputField>().Single(f => f.name == name);

        [Test]
        public void TheSettings_CloseWhenThePartyGoesIn()
        {
            Characters("c1", null, "c1");
            Click("Settings");
            Assert.That(SettingsScreen.IsOpen, Is.True);
            _door.GoIn(true);
            _join.Tickets = null;
            _join.Play(default);
            _join.OnAccepted();
            _menu.Step();
            Assert.That(SettingsScreen.IsOpen, Is.False);
        }

        private void OpenStash(int slots, params ItemDto[] items)
        {
            Click("Stash");
            Answer(ApiRoutes.WithId(ApiRoutes.Character, "c1"), new CharacterDetailsResponse { items = Array.Empty<ItemDto>() });
            Answer(ApiRoutes.Stash, new StashResponse { slots = slots, items = items });
            _menu.Step();
        }
    }
}
