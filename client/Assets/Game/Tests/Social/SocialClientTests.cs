using System;
using Game.Account;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.Servers;
using Game.Contracts.Social;
using Game.Net;
using Game.Social;
using NUnit.Framework;
using UnityEngine;
using static Game.Tests.Social.SocialWorld;

namespace Game.Tests.Social
{
    /// <summary>The page's side of the lobby (ADR 019 G2, G3): asking, late and old answers, and the common start.</summary>
    public sealed class SocialClientTests
    {
        private SocialWorld _world;

        private SocialClient Social => _world.Social;

        [SetUp]
        public void SetUp() => _world = new SocialWorld();

        // ------------------------------------------------------------------ asking

        [Test]
        public void ItAsksAtOnce_ThenAsOftenAsTheApiSays_AndOnlyOneAtATime()
        {
            Assert.That(Social.State, Is.EqualTo(SocialState.Off));
            _world.Poll(Alone(Friend(Kalle)), 0f);
            Assert.That(Social.State, Is.EqualTo(SocialState.On));
            _world.Tick(2.9f);
            Assert.That(_world.Open, Is.Empty);
            _world.Tick(0.2f);
            _world.Tick(3f);
            Assert.That(_world.Open, Has.Count.EqualTo(1));
            var version = Social.Version;
            _world.Answer(ApiRoutes.Social, Alone(Friend(Kalle)));
            Assert.That(Social.Version, Is.EqualTo(version), "the same again builds nothing");
            _world.Poll(Alone(Friend(Kalle, online: false)));
            Assert.That(Social.Version, Is.GreaterThan(version));
        }

        [Test]
        public void WhatJsonLeavesOut_IsEmpty_NotNull()
        {
            _world.Tick();
            _world.Take(ApiRoutes.Social).Answer(200, "{}");
            var now = Social.Now;
            Assert.That(now.friends.Length + now.requests.Length + now.sent.Length + now.blocked.Length + now.invites.Length, Is.Zero);
            Assert.That(now.party.members, Is.Empty);
            Assert.That(Social.IsInParty, Is.False);
            Assert.That(Social.Me, Is.Null);
        }

        [Test]
        public void WithoutAnAnswer_ItWaitsLonger_AndKeepsWhatItShows()
        {
            _world.Poll(Alone(Friend(Kalle)), 0f);
            foreach (var pause in new[] { 3.1f, 5.1f, 10.1f, 30.1f, 30.1f })
            {
                _world.Tick(pause - 0.2f);
                Assert.That(_world.Open, Is.Empty, pause.ToString());
                _world.Tick(0.2f);
                _world.Take(ApiRoutes.Social).Answer(0, string.Empty);
                Assert.That(Social.IsStale, Is.True);
                Assert.That(Social.Now.friends, Has.Length.EqualTo(1));
            }

            _world.Poll(Alone(), 31f);
            Assert.That(Social.IsStale, Is.False);
        }

        [Test]
        public void AnApiWithoutFriends_ShowsNothing()
        {
            _world.Tick();
            _world.Take(ApiRoutes.Social).Answer(404, string.Empty);
            Assert.That(Social.State, Is.EqualTo(SocialState.Off));
        }

        [Test]
        public void WithoutALogin_NobodyIsAsked()
        {
            _world = new SocialWorld(loggedIn: false);
            _world.Tick(10f);
            Assert.That(_world.Open, Is.Empty);
        }

        [Test]
        public void AnAnswerThatLayThere_IsNotBelieved()
        {
            _world.Poll(Alone(), 0f);
            _world.Tick(5f);
            _world.Now += 3600f; // the tab was hidden
            _world.Answer(ApiRoutes.Social, Called(1, Member(Kalle), Member(Me)));
            Assert.That(Social.IsInParty, Is.False);
            Assert.That(Social.IsCalled, Is.False);
            _world.Tick();
            Assert.That(_world.Has(ApiRoutes.Social), Is.True, "it asks again at once");
        }

        // ------------------------------------------------------------------ clicks

        [Test]
        public void AClick_IsNotUndoneByAnOlderAnswer()
        {
            _world.Poll(Party(Member(Kalle), Member(Me)), 0f);
            _world.Tick(5f);
            var old = _world.Take(ApiRoutes.Social);
            Social.SetReady(true);
            _world.Tick(5f);
            Assert.That(_world.Has(ApiRoutes.Social), Is.False, "nothing is asked while a click is on its way");
            Social.LeaveParty();
            Assert.That(_world.Has(ApiRoutes.PartyLeave), Is.False, "one click at a time");
            _world.Answer(ApiRoutes.PartyReady, Party(Member(Kalle), Member(Me, ready: true)));
            old.Answer(200, UnityEngine.JsonUtility.ToJson(Party(Member(Kalle), Member(Me))));
            Assert.That(Social.Me.ready, Is.True);
        }

        [Test]
        public void AClickThatDidNotWork_SaysWhy_AndAsksHowItStands()
        {
            _world.Poll(Alone(Friend(Kalle)), 0f);
            Social.Invite(Kalle);
            Assert.That(Social.IsBusy, Is.True);
            _world.Refuse(ApiRoutes.PartyInvite, ApiErrorCodes.Blocked);
            Assert.That(Social.Problem, Is.EqualTo(ApiErrorCodes.Blocked));
            Assert.That(Social.IsBusy, Is.False);
            Assert.That(Social.WasInvited(Kalle), Is.False);
            _world.Tick();
            _world.Answer(ApiRoutes.Social, Alone());
            Assert.That(Social.Problem, Is.Not.Empty, "until the next click");
            Social.Invite(Kalle);
            Assert.That(Social.Problem, Is.Empty);
            _world.Answer(ApiRoutes.PartyInvite, Party(Member(Me)));
            Assert.That(Social.WasInvited(Kalle), Is.True);
            Assert.That(Social.IsLeader, Is.True);
            _world.Now += 301f;
            Assert.That(Social.WasInvited(Kalle), Is.False);
        }

        [Test]
        public void SomebodyWhoCameAndLeft_IsNotInvitedAnyMore()
        {
            _world.Poll(Party(Member(Me)), 0f);
            Social.Invite(Kalle);
            _world.Answer(ApiRoutes.PartyInvite, Party(Member(Me)));
            Assert.That(Social.WasInvited(Kalle), Is.True);
            _world.Poll(Party(Member(Me), Member(Kalle)));
            _world.Poll(Party(Member(Me)));
            Assert.That(Social.WasInvited(Kalle), Is.False);
        }

        [Test]
        public void EveryButton_SendsWhatItSays()
        {
            _world.Poll(Party(Member(Me), Member(Kalle)), 0f);

            void Sends(System.Action click, string route, System.Action<object> check)
            {
                click();
                var call = _world.Take(route);
                check(call.Body);
                call.Answer(200, UnityEngine.JsonUtility.ToJson(Party(Member(Me), Member(Kalle))));
            }

            void Sends2(System.Action click, string route, bool accept = false) => Sends(click, route, body =>
            {
                Assert.That(((SocialAccountRequest)body).accountId, Is.EqualTo(Kalle));
                Assert.That(((SocialAccountRequest)body).accept, Is.EqualTo(accept));
            });

            Sends2(() => Social.AnswerFriend(Kalle, true), ApiRoutes.SocialFriendAnswer, true);
            Sends2(() => Social.AnswerFriend(Kalle, false), ApiRoutes.SocialFriendAnswer);
            Sends2(() => Social.RemoveFriend(Kalle), ApiRoutes.SocialFriendRemove);
            Sends2(() => Social.Block(Kalle), ApiRoutes.SocialBlock);
            Sends2(() => Social.Unblock(Kalle), ApiRoutes.SocialUnblock);
            Sends2(() => Social.Invite(Kalle), ApiRoutes.PartyInvite);
            Sends2(() => Social.Kick(Kalle), ApiRoutes.PartyKick);
            Sends2(() => Social.MakeLeader(Kalle), ApiRoutes.PartyLeader);
            Sends(Social.LeaveParty, ApiRoutes.PartyLeave, body => Assert.That(body, Is.Null));
            Sends(Social.Start, ApiRoutes.PartyStart, body => Assert.That(((PartyStartRequest)body).serverId, Is.EqualTo("1")));
            Sends(() => Social.AskFriend("Doc"), ApiRoutes.SocialFriendRequest,
                body => Assert.That(((SocialNameRequest)body).characterName, Is.EqualTo("Doc")));
            Sends(() => Social.AnswerInvite("p2", true), ApiRoutes.PartyAnswer, body =>
            {
                Assert.That(((PartyAnswerRequest)body).partyId, Is.EqualTo("p2"));
                Assert.That(((PartyAnswerRequest)body).accept, Is.True);
            });
        }

        // ------------------------------------------------------------------ another account in the same browser

        [Test]
        public void InTheMenu_AnotherAccount_StartsAnew()
        {
            _world.Poll(Party(Member(Me), Member(Kalle)), 0f);
            _world.Tick(5f);
            var old = _world.Take(ApiRoutes.Social);
            _world.LogIn(Lisa);
            _world.Tick();
            Assert.That(Social.State, Is.EqualTo(SocialState.Off));
            old.Answer(200, UnityEngine.JsonUtility.ToJson(Party(Member(Me), Member(Kalle))));
            Assert.That(Social.Now, Is.Null, "that was about somebody else");
            _world.Answer(ApiRoutes.Social, Alone());
            Assert.That(Social.State, Is.EqualTo(SocialState.On));
            Assert.That(Social.AccountId, Is.EqualTo(Lisa));
        }

        [Test]
        public void InTheGame_AnotherAccount_SwitchesItOff_UntilTheMenu()
        {
            _world.Poll(Party(Member(Me), Member(Kalle)), 0f);
            _world.Join.Play(default);
            _world.Tick();
            _world.Join.OnAccepted();
            _world.LogIn(Lisa);
            _world.Tick(10f);
            Assert.That(Social.State, Is.EqualTo(SocialState.OtherAccount));
            Assert.That(_world.Open, Is.Empty);
            Social.LeaveParty();
            Assert.That(_world.Open, Is.Empty, "it would be Lisa who leaves");
            _world.Join.Leave();
            _world.Tick();
            _world.Answer(ApiRoutes.Social, Alone());
            Assert.That(Social.State, Is.EqualTo(SocialState.On));
        }

        // ------------------------------------------------------------------ the common start

        [Test]
        public void TheCall_IsHandledOnce_AndLeavingAgainStaysInTheMenu()
        {
            _world.Poll(Party(Member(Kalle), Member(Me, ready: true)), 0f);
            Answered(ApiRoutes.PartyReady, Party(Member(Kalle), Member(Me)));
            Assert.That(Social.WantsToGo, Is.False);
            _world.Poll(Called(1, Member(Kalle), Member(Me)));
            Assert.That(Social.WantsToGo, Is.True);
            GoIn();
            _world.Poll(Called(1, Member(Kalle), Member(Me)));
            _world.Join.Leave();
            _world.Poll(Called(1, Member(Kalle, inWorld: true), Member(Me)));
            Assert.That(Social.WantsToGo, Is.False);
            Assert.That(Social.IsPartyPlaying, Is.True, "there is the button instead");
            _world.Poll(Called(2, Member(Kalle), Member(Me)));
            Assert.That(Social.WantsToGo, Is.True, "the next start");
        }

        [Test]
        public void TheLeader_GoesInToo_AlsoWhileTheCharacterStillStandsThere()
        {
            _world.Poll(Party(Member(Me, inWorld: true), Member(Kalle, ready: true)), 0f);
            Social.Start();
            Assert.That(Social.WantsToGo, Is.False, "not before the API said yes");
            _world.Answer(ApiRoutes.PartyStart, Party(Member(Me, inWorld: true), Member(Kalle)));
            Assert.That(Social.WantsToGo, Is.True);
            GoIn();
            _world.Poll(Party(Member(Me, inWorld: true), Member(Kalle)));
            Assert.That(Social.IsCalled, Is.False);
        }

        [Test]
        public void AStartThatWasRefused_CallsNobody()
        {
            _world.Poll(Party(Member(Me), Member(Kalle, ready: true)), 0f);
            Social.Start();
            _world.Refuse(ApiRoutes.PartyStart, ApiErrorCodes.Blocked);
            Assert.That(Social.IsCalled, Is.False);
        }

        [Test]
        public void LeavingTheParty_EndsTheCall()
        {
            _world.Poll(Called(1, Member(Kalle), Member(Me)), 0f);
            Assert.That(Social.IsCalled, Is.True);
            Social.LeaveParty();
            _world.Answer(ApiRoutes.PartyLeave, Alone());
            Assert.That(Social.IsCalled, Is.False);

            _world = new SocialWorld();
            _world.Poll(Called(1, Member(Kalle), Member(Me)), 0f);
            GoIn();
            _world.Poll(Alone()); // put out while the server still says "in a moment"
            Refused(JoinRefusal.InWorld);
            Assert.That(Social.IsCalled, Is.False);
        }

        [Test]
        public void ACallToAnotherServer_TakesThePlayerThere()
        {
            var answer = Called(1, Member(Kalle), Member(Me));
            answer.party.startServerId = "2";
            _world.Poll(answer, 0f);
            Assert.That(_world.Account.ServerId, Is.EqualTo("2"));
            Assert.That(Social.IsCalled, Is.True);

            _world = new SocialWorld();
            answer.party.startServerId = "../x"; // it becomes part of an address
            _world.Poll(answer, 0f);
            Assert.That(_world.Account.ServerId, Is.EqualTo("1"));
            Assert.That(Social.IsCalled, Is.False);
        }

        [Test]
        public void AnOldStart_WithAMemberInTheWorld_MovesNobody_UntilTheyPressGoWithThem()
        {
            var answer = Party(Member(Kalle, inWorld: true), Member(Me));
            (answer.party.startNo, answer.party.startServerId) = (4, "2");
            _world.Account.UseServer("3");
            _world.Poll(answer, 0f);
            Assert.That(_world.Account.ServerId, Is.EqualTo("3"), "the player's own choice stays");
            Assert.That(Social.IsCalled, Is.False);
            Social.GoToParty();
            Assert.That(_world.Account.ServerId, Is.EqualTo("3"), "nobody knows which servers run");
            Running("1", "3");
            Social.GoToParty();
            Assert.That(_world.Account.ServerId, Is.EqualTo("3"), "that one is gone");
            Running("1", "2", "3");
            Social.GoToParty();
            Assert.That(_world.Account.ServerId, Is.EqualTo("2"));
            _world.Account.UseServer("3");
            _world.Poll(answer);
            Assert.That(_world.Account.ServerId, Is.EqualTo("3"));
        }

        /// <summary>The menu has asked, and these answered.</summary>
        private void Running(params string[] ids)
        {
            new ServerChoice(_world.Account, () => 0f).Tick();
            var list = new ServerListResponse { servers = Array.ConvertAll(ids, id => new ServerDto { id = id }) };
            _world.Take(ApiRoutes.Servers).Answer(200, JsonUtility.ToJson(list));
        }

        [Test]
        public void ACall_TakesThePlayerThereOnce()
        {
            _world.Account.UseServer("3");
            var answer = Called(1, Member(Kalle), Member(Me));
            answer.party.startServerId = "2";
            _world.Poll(answer, 0f);
            Assert.That(_world.Account.ServerId, Is.EqualTo("2"));
            _world.Account.UseServer("3");
            _world.Poll(answer);
            Assert.That(_world.Account.ServerId, Is.EqualTo("3"), "once for each start");
            answer = Called(2, Member(Kalle), Member(Me));
            answer.party.startServerId = "2";
            _world.Poll(answer);
            Assert.That(_world.Account.ServerId, Is.EqualTo("2"));
        }

        [Test]
        public void AnOldStart_OfAPartyThatIsNotPlaying_ChangesNothing()
        {
            var answer = Party(Member(Kalle), Member(Me));
            (answer.party.startNo, answer.party.startServerId) = (4, "2");
            _world.Poll(answer, 0f);
            Social.GoToParty();
            Assert.That(_world.Account.ServerId, Is.EqualTo("1"));
        }

        [Test]
        public void ReadyFromBeforeThePageWasLoaded_IsTakenBack_ButNotWhenItIsCalled()
        {
            _world.Poll(Party(Member(Kalle), Member(Me, ready: true)), 0f);
            Assert.That(((PartyReadyRequest)_world.Take(ApiRoutes.PartyReady).Body).ready, Is.False);

            _world = new SocialWorld();
            _world.Poll(Called(3, Member(Kalle), Member(Me)), 0f);
            Assert.That(_world.Has(ApiRoutes.PartyReady), Is.False, "that would end the call");
            Assert.That(Social.WantsToGo, Is.True);
        }

        [Test]
        public void TheCall_WaitsThirtySeconds_ForWhatIsInTheWay()
        {
            _world.Poll(Called(1, Member(Kalle), Member(Me)), 0f);
            _world.Tick(29f);
            Assert.That(Social.WantsToGo, Is.True);
            _world.Tick(1.1f);
            Assert.That(Social.IsCalled, Is.False);
        }

        [Test]
        public void ARefusal_BecauseAnotherCharacterIsStillInTheWorld_IsTriedAgain()
        {
            _world.Poll(Called(1, Member(Kalle), Member(Me)), 0f);
            GoIn();
            Refused(JoinRefusal.InWorld);
            Assert.That(Social.IsCalled, Is.True);
            Assert.That(Social.WantsToGo, Is.False, "not in every frame");
            _world.Tick(3.1f);
            Assert.That(Social.WantsToGo, Is.True);
            GoIn();
            Refused(JoinRefusal.TakenOver);
            Assert.That(Social.IsCalled, Is.False, "another window plays it: no tug of war");
        }

        [Test]
        public void ARefusal_LongAfterTheCall_IsNotTriedAgain()
        {
            _world.Poll(Called(1, Member(Kalle), Member(Me)), 0f);
            GoIn();
            _world.Now += 31f;
            Refused(JoinRefusal.InWorld);
            Assert.That(Social.IsCalled, Is.False);
        }

        [Test]
        public void PlayAlone_TellsTheOthers_ThatNobodyIsReadyHereAnyMore()
        {
            _world.Poll(Party(Member(Kalle), Member(Me)), 0f);
            Social.SetReady(true);
            _world.Answer(ApiRoutes.PartyReady, Party(Member(Kalle), Member(Me, ready: true)));
            GoIn();
            _world.Tick();
            var call = _world.Take(ApiRoutes.PartyReady);
            Assert.That(((PartyReadyRequest)call.Body).ready, Is.False);

            call.Answer(0, string.Empty); // it never got there: said again back in the menu
            _world.Poll(Party(Member(Kalle), Member(Me, ready: true)), 0f);
            _world.Join.Leave();
            _world.Tick();
            Assert.That(((PartyReadyRequest)_world.Take(ApiRoutes.PartyReady).Body).ready, Is.False);
        }

        // ------------------------------------------------------------------ news in the game

        [Test]
        public void NewInvitations_AreNews_OnlyInTheGame_AndOnlyOnce()
        {
            SocialResponse With(params string[] from)
            {
                var answer = Alone();
                answer.invites = System.Array.ConvertAll(from, f => new PartyInviteDto { partyId = f, fromName = NameOf(f), expiresAt = "x" });
                return answer;
            }

            _world.Poll(With(Kalle), 0f);
            _world.Join.Play(default);
            _world.Join.OnAccepted();
            _world.Poll(With(Kalle), 6f);
            Assert.That(Social.NewsNo, Is.Zero, "it was in the menu already");
            _world.Poll(With(Kalle, Lisa), 6f);
            _world.Poll(With(Kalle, Lisa), 6f);
            Assert.That(Social.NewsNo, Is.EqualTo(1));
            Assert.That(Social.News, Is.EqualTo(SocialNews.Invitation));
            Assert.That(Social.NewsFrom, Is.EqualTo(NameOf(Lisa)));
            var asked = With(Kalle, Lisa);
            asked.requests = new[] { Friend("olle") };
            _world.Poll(asked, 6f);
            Assert.That(Social.News, Is.EqualTo(SocialNews.FriendRequest));
        }

        private void Answered(string route, SocialResponse answer) => _world.Answer(route, answer);

        private void GoIn()
        {
            Social.Went();
            _world.Join.Follow(default);
            _world.Tick();
            Assert.That(Social.IsCalled, Is.False);
        }

        private void Refused(JoinRefusal why)
        {
            _world.Join.OnRefused(why);
            _world.Join.OnStopped();
            Assert.That(_world.Join.Step, Is.EqualTo(JoinStep.Idle));
        }
    }
}
