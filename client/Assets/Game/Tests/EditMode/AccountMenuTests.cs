using System;
using System.Collections.Generic;
using System.Linq;
using Game.Account;
using Game.Contracts.Accounts;
using Game.Contracts.Api;
using Game.Contracts.Characters;
using Game.Contracts.Items;
using Game.Contracts.Stash;
using Game.Core;
using Game.Net;
using Game.UI;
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

        void IApiHttp.Get(string route, string bearer, Action<int, string> answer) => _open.Add((route, null, answer));

        void IApiHttp.Post(string route, string bearer, object body, Action<int, string> answer) => _open.Add((route, body, answer));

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
            _menu.Use(_account, _join);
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

        private void OpenStash(int slots, params ItemDto[] items)
        {
            Click("Stash");
            Answer(ApiRoutes.WithId(ApiRoutes.Character, "c1"), new CharacterDetailsResponse { items = Array.Empty<ItemDto>() });
            Answer(ApiRoutes.Stash, new StashResponse { slots = slots, items = items });
            _menu.Step();
        }
    }
}
