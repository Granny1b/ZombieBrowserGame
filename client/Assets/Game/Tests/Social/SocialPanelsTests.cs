using System.Collections.Generic;
using System.Linq;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.Social;
using Game.Social;
using Game.Social.UI;
using Game.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using static Game.Tests.Social.SocialWorld;

namespace Game.Tests.Social
{
    /// <summary>The lobby's panels: which buttons there are, what they do and what is said (ADR 019 G2, G3, G9).</summary>
    public sealed class SocialPanelsTests : IMenuDoor
    {
        private SocialWorld _world;
        private GameObject _canvas;
        private LobbySide _lobby;
        private bool _hasCharacter, _isFree;
        private readonly List<bool> _wentIn = new List<bool>();

        bool IMenuDoor.HasCharacter => _hasCharacter;

        bool IMenuDoor.IsFree => _isFree;

        void IMenuDoor.GoIn(bool isCalled)
        {
            _wentIn.Add(isCalled);
            _world.Join.Follow(default);
        }

        [SetUp]
        public void SetUp()
        {
            _world = new SocialWorld();
            (_hasCharacter, _isFree) = (true, true);
            _wentIn.Clear();
            _canvas = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            _lobby = new LobbySide(_world.Social);
            _lobby.Build((RectTransform)_canvas.transform, Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"), this);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_canvas);

        private void Show(SocialResponse answer)
        {
            _world.Poll(answer, 31f);
            _lobby.Update(true);
        }

        private Button Find(string text) => _canvas.GetComponentsInChildren<Button>().FirstOrDefault(b => b.GetComponentInChildren<Text>().text == text);

        private void Click(string text)
        {
            var button = Find(text);
            Assert.That(button, Is.Not.Null, $"no button '{text}' among: {string.Join(", ", _canvas.GetComponentsInChildren<Button>().Select(b => b.name))}");
            Assert.That(button.interactable, Is.True, text);
            button.onClick.Invoke();
            _lobby.Update(true);
        }

        private bool Says(string text) => _canvas.GetComponentsInChildren<Text>().Any(t => t.text.Contains(text));

        [Test]
        public void BeforeTheFirstAnswer_NothingIsShown()
        {
            _lobby.Update(true);
            Assert.That(_canvas.GetComponentsInChildren<Image>(), Is.Empty);
            Show(Alone());
            Assert.That(Says("FRIENDS"), Is.True);
            Assert.That(Says("No friends yet"), Is.True);
            Assert.That(Find("Leave the party"), Is.Null);
        }

        [Test]
        public void AFriend_IsAskedByName_AndTheNameGoesOnlyWhenItWorked()
        {
            Show(Alone());
            var field = _canvas.GetComponentInChildren<UiTextField>();
            field.text = "K!";
            Click("Add");
            Assert.That(_world.Has(ApiRoutes.SocialFriendRequest), Is.False);
            Assert.That(Says("A name has"), Is.True);
            field.text = "Nobody";
            Click("Add");
            _world.Refuse(ApiRoutes.SocialFriendRequest, ApiErrorCodes.UnknownPlayer, 404);
            _lobby.Update(true);
            Assert.That(Says("There is nobody with that name."), Is.True);
            Assert.That(field.text, Is.EqualTo("Nobody"));
            field.text = "Kalleman";
            Click("Add");
            var answer = Alone();
            answer.sent = new[] { Friend(Kalle) };
            _world.Answer(ApiRoutes.SocialFriendRequest, answer);
            _lobby.Update(true);
            Assert.That(field.text, Is.Empty);
            Assert.That(Says("You have asked Kalleman."), Is.True);
            Assert.That(Find("Take back"), Is.Not.Null);
            Show(Alone(Friend(Kalle)));
            Assert.That(Says("Kalleman is your friend now."), Is.True);
        }

        [Test]
        public void EndingAFriendship_AndBlocking_AskOnceMore()
        {
            Show(Alone(Friend(Kalle)));
            Assert.That(Find("Block"), Is.Null);
            Click("...");
            Click("Block");
            Assert.That(Says("Block Kalleman?"), Is.True);
            Click("No");
            Assert.That(Find("Block"), Is.Null);
            Click("...");
            Click("End friendship");
            Assert.That(_world.Open, Is.Empty);
            Click("Yes");
            Assert.That(((SocialAccountRequest)_world.Take(ApiRoutes.SocialFriendRemove).Body).accountId, Is.EqualTo(Kalle));
        }

        [Test]
        public void TheLeader_Invites_AndStartsWhenNobodyHoldsItUp()
        {
            var answer = Party(Member(Me), Member(Kalle), Member(Lisa, online: false));
            answer.friends = new[] { Friend(Kalle), Friend("olle") };
            Show(answer);
            Assert.That(_canvas.GetComponentsInChildren<Button>().Count(b => b.name == "Invite"), Is.EqualTo(1), "not who is in the party already");
            Assert.That(Find("Start together").interactable, Is.False);
            Assert.That(Says("Waiting for Kalleman to be ready."), Is.True);
            Assert.That(Find("Ready"), Is.Null);

            Show(Party(Member(Me), Member(Kalle, ready: true), Member(Lisa, online: false)));
            Assert.That(Says("Lisaman is offline. You can start without them."), Is.True);
            Click("Start together");
            _world.Refuse(ApiRoutes.PartyStart, ApiErrorCodes.NotReady);
            _lobby.Update(true);
            Assert.That(Says("Somebody is not ready yet."), Is.True);
            Click("...");
            Assert.That(Find("Put out"), Is.Not.Null);
            Assert.That(Find("Make leader"), Is.Not.Null);
        }

        [Test]
        public void AMember_SaysReady_AndGoesInOnce_WhenThePartyStarts()
        {
            Show(Party(Member(Kalle), Member(Me)));
            Assert.That(Find("Start together"), Is.Null);
            Assert.That(Find("Invite"), Is.Null);
            Click("Ready");
            _world.Answer(ApiRoutes.PartyReady, Party(Member(Kalle), Member(Me, ready: true)));
            _lobby.Update(true);
            Assert.That(Find("Not ready"), Is.Not.Null);
            Assert.That(Says("Waiting for Kalleman to start."), Is.True);
            _world.Poll(Called(1, Member(Kalle), Member(Me)));
            _lobby.Update(false); // also from the page with the stash
            _world.Tick();
            _lobby.Update(false);
            Assert.That(_wentIn, Is.EqualTo(new[] { true }));
        }

        [Test]
        public void TheCall_WaitsForTheStash()
        {
            _isFree = false;
            Show(Called(1, Member(Kalle), Member(Me)));
            Assert.That(_wentIn, Is.Empty);
            Assert.That(Says("Your party starts"), Is.True);
            _isFree = true;
            _lobby.Update(true);
            Assert.That(_wentIn, Is.EqualTo(new[] { true }));
        }

        [Test]
        public void WhenThePartyPlaysAlready_ThereIsAButtonToJoinIt()
        {
            Show(Party(Member(Kalle, inWorld: true), Member(Me)));
            Assert.That(Says("Your party is playing."), Is.True);
            Click("Go with them");
            Assert.That(_wentIn, Is.EqualTo(new[] { false }), "a click, so it counts like Play");
        }

        [Test]
        public void WithoutACharacter_NobodyIsReady()
        {
            _hasCharacter = _isFree = false;
            Show(Party(Member(Kalle), Member(Me)));
            Assert.That(Find("Ready").interactable, Is.False);
            Assert.That(Says("Make a character first."), Is.True);
        }

        [Test]
        public void AnInvitation_SaysWhatItCosts_AndCanBeRefused()
        {
            var answer = Party(Member(Me), Member(Lisa));
            answer.invites = new[] { new PartyInviteDto { partyId = "p2", fromName = "Kalleman", expiresAt = "x" } };
            Show(answer);
            Assert.That(Says("you leave your party"), Is.True);
            Click("Join");
            _world.Refuse(ApiRoutes.PartyAnswer, ApiErrorCodes.NotAllowed, 403);
            _lobby.Update(true);
            Assert.That(Says("That invitation is over."), Is.True);
            Click("No");
            Assert.That(((PartyAnswerRequest)_world.Take(ApiRoutes.PartyAnswer).Body).accept, Is.False);
        }

        [Test]
        public void Leaving_AsksOnceMore()
        {
            Show(Party(Member(Kalle), Member(Me)));
            Click("Leave the party");
            Click("Stay");
            Click("Leave the party");
            Assert.That(_world.Open, Is.Empty);
            Click("Yes, leave");
            _world.Take(ApiRoutes.PartyLeave);
        }

        [Test]
        public void ATypedName_StaysWhenTheListsChange()
        {
            Show(Alone());
            var field = _canvas.GetComponentInChildren<UiTextField>();
            field.text = "Kal";
            Show(Alone(Friend(Lisa)));
            Assert.That(field != null && field.text == "Kal", Is.True);
        }

        [Test]
        public void SomebodyElseLogsIn_AndReadsNothingOfTheOneBefore()
        {
            Show(Alone());
            _canvas.GetComponentInChildren<UiTextField>().text = "Kalleman";
            Click("Add");
            _world.Answer(ApiRoutes.SocialFriendRequest, Alone());
            _lobby.Update(true);
            Assert.That(Says("You have asked Kalleman."), Is.True);
            _canvas.GetComponentInChildren<UiTextField>().text = "Li";
            _world.LogIn(Lisa);
            _world.Tick();
            _world.Answer(ApiRoutes.Social, Alone());
            _lobby.Update(true);
            Assert.That(Says("You have asked"), Is.False);
            Assert.That(_canvas.GetComponentInChildren<UiTextField>().text, Is.Empty);
        }

        [Test]
        public void InTheGame_ThereIsNoReadyAndNoStart()
        {
            var panels = new SocialPanels(_world.Social, (RectTransform)_canvas.transform, null, null, 0f, 0f, 0f);
            _world.Poll(Party(Member(Me, inWorld: true), Member(Kalle)), 0f);
            panels.Update();
            Assert.That(Find("Start together"), Is.Null);
            Assert.That(Find("Ready"), Is.Null);
            Assert.That(Find("Leave the party"), Is.Not.Null);
        }

        [Test]
        public void TheWordsOfTheStart_NameWhoItIs()
        {
            string Words(params PartyMemberDto[] members) => SocialWords.Start(Party(members).party, Me);
            Assert.That(Words(Member(Me), Member(Kalle), Member(Lisa), Member("olle")),
                Is.EqualTo("Waiting for Kalleman, Lisaman and Olleman to be ready."));
            Assert.That(Words(Member(Me), Member(Kalle, inWorld: true)), Is.EqualTo("You can start."));
            Assert.That(Words(Member(Kalle), Member(Me)), Does.StartWith("Press Ready"));
            Assert.That(SocialWords.Split("Bo", 1), Does.Contain("In 1 second "));
        }

        // ------------------------------------------------------------------ the HUD

        [Test]
        public void TheMarkers_ShowMembers_AndNeverWhoHasLeft()
        {
            var party = new ClientParty();
            party.Apply(new List<PartyEntry>
            {
                new PartyEntry { Name = "Ann", Health = 50, Place = Vector3.one },
                new PartyEntry { Name = "Bo", Flags = PartyFlags.Dead },
                new PartyEntry { Name = "Cy", Flags = PartyFlags.Split, SecondsLeft = 4 },
            }, 0f);
            var markers = new List<HudMarker>();
            new PartyMarkers(party).AddMarkers(markers);
            Assert.That(markers.Select(m => m.Label), Is.EqualTo(new[] { "Ann", "Bo" }));
            Assert.That(markers.All(m => m.Shape == HudMarkerShape.Person && m.OnCompass && m.OnMap), Is.True);
            Assert.That(markers[0].Colour, Is.Not.EqualTo(markers[1].Colour));
        }

        [Test]
        public void ARow_SaysHowAMemberIs()
        {
            var row = new PartyRow(_canvas.transform, null, 0);
            row.Show(true, new PartyEntry { Name = "Ann", Health = 40 });
            row.SetDistance(123);
            Assert.That(Says("Ann") && Says("123 m"), Is.True);
            row.Show(true, new PartyEntry { Name = "Ann", Flags = PartyFlags.Lost, Health = 40 });
            row.SetDistance(50);
            Assert.That(Says("connection lost"), Is.True);
            row.Show(true, new PartyEntry { Name = "Ann", Flags = PartyFlags.Split, SecondsLeft = 7 });
            Assert.That(Says("In 7 seconds you can hurt each other."), Is.True);
            Assert.That(Says("connection lost"), Is.False);
            row.Show(false, default);
            Assert.That(Says("Ann"), Is.False);
        }
    }
}
