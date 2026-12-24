using System;
using System.Collections.Generic;
using Game.Net;
using Game.UI;
using NUnit.Framework;

namespace Game.Tests.EditMode
{
    /// <summary>The way into a game (ADR 011 S8): ticket, connection, the server's answer, and what follows when one fails.</summary>
    public sealed class ClientJoinTests : IJoinTickets
    {
        private readonly List<Action<TicketAnswer>> _asked = new List<Action<TicketAnswer>>();
        private readonly List<JoinRefusal> _ended = new List<JoinRefusal>();
        private NetEndpoint _server;
        private ClientJoin _join;
        private float _now;
        private int _connects;
        private bool _canConnect;

        void IJoinTickets.Get(Action<TicketAnswer> answer) => _asked.Add(answer);

        [SetUp]
        public void SetUp()
        {
            Assert.That(NetEndpoint.TryParse("ws://localhost:7770", out _server, out _));
            (_now, _connects, _canConnect) = (0f, 0, true);
            _asked.Clear();
            _ended.Clear();
            _join = new ClientJoin(new ReconnectBackoff(), to =>
            {
                Assert.That(to.Url, Is.EqualTo(_server.Url));
                _connects++;
                return _canConnect;
            }, () => _now, 7ul) { Tickets = this };
            _join.Ended += _ended.Add;
        }

        private void Ticket(string ticket = "t", bool probe = false) => _asked[_asked.Count - 1](new TicketAnswer { Ticket = ticket, IsProbe = probe });

        private void Wait(float seconds)
        {
            _now += seconds;
            _join.Tick();
        }

        private void GetIn()
        {
            _join.Play(_server);
            Ticket();
            _join.OnAccepted();
            Assert.That(_join.Step, Is.EqualTo(JoinStep.Joined));
        }

        [Test]
        public void EveryTry_HasItsOwnTicket_AndThePausesGrowUntilTheServerLetsUsIn()
        {
            _join.Play(_server);
            Assert.That(_join.IsAutomatic, Is.False);
            var pauses = new[] { 1f, 2f, 4f, 5f, 5f };
            for (var i = 0; i < pauses.Length; i++)
            {
                Ticket("t" + i);
                Assert.That((_join.Step, _join.Ticket, _connects), Is.EqualTo((JoinStep.Connecting, "t" + i, i + 1)));
                _join.OnRefused(JoinRefusal.NotReady);
                _join.OnStopped();
                Assert.That((_join.Step, _join.Ticket, _join.LastRefusal), Is.EqualTo((JoinStep.Waiting, "", JoinRefusal.NotReady)));
                Wait(pauses[i] - 0.1f);
                Assert.That(_asked, Has.Count.EqualTo(i + 1));
                Wait(0.2f);
                Assert.That(_asked, Has.Count.EqualTo(i + 2));
            }

            Ticket();
            _join.OnAccepted();
            Assert.That(_join.IsAutomatic);
            _join.OnStopped(); // the connection is lost
            Wait(1.1f);
            Assert.That(_join.Step, Is.EqualTo(JoinStep.Ticket), "from the first pause again");
            Assert.That(_ended, Is.Empty);
        }

        [Test]
        public void AFullServer_IsAskedAgainOnlyEvery15Seconds_AndOtherReasonsKeepTheirPauses()
        {
            _join.Play(_server);
            for (var i = 1; i <= 3; i++)
            {
                Ticket();
                _join.OnRefused(JoinRefusal.ServerFull);
                _join.OnStopped();
                Assert.That((_join.Step, _join.LastRefusal), Is.EqualTo((JoinStep.Waiting, JoinRefusal.ServerFull)));
                Wait(14.9f);
                Assert.That(_asked, Has.Count.EqualTo(i));
                Wait(0.2f);
                Assert.That(_asked, Has.Count.EqualTo(i + 1));
            }

            Ticket();
            _join.OnRefused(JoinRefusal.NotReady);
            _join.OnStopped();
            Wait(5.1f);
            Assert.That(_asked, Has.Count.EqualTo(5));
        }

        [TestCase(JoinRefusal.TakenOver)]
        [TestCase(JoinRefusal.Kicked)]
        [TestCase(JoinRefusal.OtherVersion)]
        [TestCase(JoinRefusal.Banned)]
        [TestCase(JoinRefusal.UnknownItems)]
        [TestCase(JoinRefusal.LoginNeeded)]
        [TestCase(JoinRefusal.InWorld)]
        public void WhatTryingAgainCannotChange_EndsIt(JoinRefusal why)
        {
            GetIn();
            _join.OnRefused(why);
            _join.OnStopped();
            Assert.That(_ended, Is.EqualTo(new[] { why }));
            Wait(100f);
            Assert.That((_join.Step, _asked.Count), Is.EqualTo((JoinStep.Idle, 1)));

            _join.Play(_server);
            Assert.That(_join.IsAutomatic, Is.False, "the player pressed Play: this one may take over");
        }

        [Test]
        public void FollowingTheParty_TakesNoCharacterFromAnotherWindow_AlsoNotWhenItTriesAgain()
        {
            _join.Follow(_server);
            for (var i = 0; i < 2; i++)
            {
                Ticket();
                Assert.That((_join.Step, _join.IsAutomatic), Is.EqualTo((JoinStep.Connecting, true)));
                Assert.That(_join.WasIn, Is.False, "nothing was lost: it has not been in yet");
                _join.OnRefused(JoinRefusal.NotReady);
                _join.OnStopped();
                Wait(2.1f);
            }

            Ticket();
            _join.OnRefused(JoinRefusal.TakenOver);
            _join.OnStopped();
            Assert.That(_ended, Is.EqualTo(new[] { JoinRefusal.TakenOver }));
            Assert.That(_join.Step, Is.EqualTo(JoinStep.Idle));

            _join.Play(_server);
            Assert.That(_join.IsAutomatic, Is.False, "the player pressed Play");
        }

        [Test]
        public void NoTicket_SaysWhy_OrTriesLater()
        {
            _join.Play(_server);
            _asked[0](new TicketAnswer { Why = JoinRefusal.NotReady });
            Assert.That(_join.Step, Is.EqualTo(JoinStep.Waiting));
            Wait(1.1f);
            _asked[1](new TicketAnswer { Why = JoinRefusal.InWorld });
            Assert.That(_ended, Is.EqualTo(new[] { JoinRefusal.InWorld }));
            Assert.That(_connects, Is.Zero);
        }

        [Test]
        public void ATicketThatComesTooLate_DoesNothing()
        {
            _join.Play(_server);
            var late = _asked[0];
            _join.Leave();
            late(new TicketAnswer { Ticket = "t" });
            Assert.That((_join.Step, _connects), Is.EqualTo((JoinStep.Idle, 0)));

            _join.Play(_server);
            late(new TicketAnswer { Ticket = "t" });
            Assert.That((_join.Step, _connects), Is.EqualTo((JoinStep.Ticket, 0)));
            Assert.That(_ended, Is.EqualTo(new[] { JoinRefusal.None }));
        }

        [Test]
        public void AServerTheApiDoesNotKnow_IsTriedWithoutATicket()
        {
            _join.Play(_server);
            Ticket("", probe: true);
            _join.OnRefused(JoinRefusal.LoginNeeded); // it saves after all, and has only just started
            _join.OnStopped();
            Assert.That(_join.Step, Is.EqualTo(JoinStep.Waiting));
            Wait(1.1f);
            Ticket("", probe: true);
            _join.OnAccepted();
            Assert.That(_join.Step, Is.EqualTo(JoinStep.Joined));
        }

        [Test]
        public void WithoutAccounts_ItConnectsAtOnce_AndAMistypedAddressIsTriedOnce()
        {
            _join.Tickets = null;
            _join.KeepsTrying = false;
            _canConnect = false;
            _join.Play(_server);
            Assert.That((_join.Step, _connects), Is.EqualTo((JoinStep.Idle, 1)));

            _canConnect = true;
            _join.Play(_server);
            _join.OnAccepted();
            _join.OnStopped();
            Assert.That(_join.Step, Is.EqualTo(JoinStep.Waiting), "it was in, so it comes back");
        }

        // ------------------------------------------------------------------ the numbers of the server (ADR 040)

        private sealed class Numbers : IJoinContent
        {
            public readonly List<long> Asked = new List<long>();
            public Action<JoinRefusal> Answer;

            public void Prepare(long version, Action<JoinRefusal> ready)
            {
                Asked.Add(version);
                Answer = ready;
            }

            public void Cancel() => Answer = null;
        }

        private Numbers WithNumbers()
        {
            var numbers = new Numbers();
            _join.Content = numbers;
            return numbers;
        }

        private void Refuse(JoinRefusal why)
        {
            _join.OnRefused(why);
            _join.OnStopped();
        }

        private void Tell(TicketAnswer answer) => _asked[_asked.Count - 1](answer);

        [Test]
        public void ItConnectsOnlyWithTheNumbersTheTicketNames()
        {
            var numbers = WithNumbers();
            _join.Play(_server);
            Tell(new TicketAnswer { Ticket = "t", ContentVersion = 7 });
            Assert.That((_join.Step, _connects), Is.EqualTo((JoinStep.Ticket, 0)));
            Assert.That(numbers.Asked, Is.EqualTo(new[] { 7L }));
            numbers.Answer(JoinRefusal.None);
            Assert.That((_join.Step, _join.Ticket, _connects), Is.EqualTo((JoinStep.Connecting, "t", 1)));

            // The server came back with the build's numbers: the next ticket says so.
            _join.OnAccepted();
            _join.OnStopped();
            Wait(1.1f);
            Tell(new TicketAnswer { Ticket = "u" });
            Assert.That(numbers.Asked, Is.EqualTo(new[] { 7L, 0L }));
        }

        [Test]
        public void WithoutTheNumbers_ItNeverConnects()
        {
            var numbers = WithNumbers();
            _join.Play(_server);
            Tell(new TicketAnswer { Ticket = "t", ContentVersion = 7 });
            numbers.Answer(JoinRefusal.NotReady); // the API does not answer
            Assert.That((_join.Step, _join.LastRefusal), Is.EqualTo((JoinStep.Waiting, JoinRefusal.NotReady)));

            Wait(1.1f);
            Tell(new TicketAnswer { Ticket = "t", ContentVersion = 7 });
            numbers.Answer(JoinRefusal.OtherVersion); // this page cannot play that version
            Assert.That(_ended, Is.EqualTo(new[] { JoinRefusal.OtherVersion }));
            Assert.That(_connects, Is.Zero);
        }

        [Test]
        public void NumbersThatComeAfterThePlayerLeft_AreNotWanted()
        {
            var numbers = WithNumbers();
            _join.Play(_server);
            Tell(new TicketAnswer { Ticket = "t", ContentVersion = 7 });
            var late = numbers.Answer;
            _join.Leave();
            Assert.That(numbers.Answer, Is.Null, "the loader is told, so it does not put them in use");
            late(JoinRefusal.None);
            Assert.That((_join.Step, _connects), Is.EqualTo((JoinStep.Idle, 0)));
        }

        [Test]
        public void OtherNumbersOnTheServer_AreANewTicketFirst_AndThenANewPage()
        {
            var numbers = WithNumbers();
            _join.Play(_server);
            for (var i = 1; i <= ClientJoin.TicketsOfAnotherVersion; i++)
            {
                Tell(new TicketAnswer { Ticket = "t", ContentVersion = i });
                numbers.Answer(JoinRefusal.None);
                Refuse(JoinRefusal.OtherVersion);
                if (i < ClientJoin.TicketsOfAnotherVersion)
                {
                    Assert.That((_join.Step, _join.LastRefusal), Is.EqualTo((JoinStep.Waiting, JoinRefusal.NotReady)));
                    Wait(5.1f);
                }
            }

            Assert.That(_ended, Is.EqualTo(new[] { JoinRefusal.OtherVersion }));
        }

        [Test]
        public void WithoutALogin_TheMenuComesFirst_AndOnlyATicketTellsThatThePageIsOld()
        {
            var numbers = WithNumbers();
            _join.Play(_server);
            Tell(new TicketAnswer { Ticket = "", HasNoLogin = true }); // logged out, or the accounts do not answer
            Refuse(JoinRefusal.OtherVersion);
            Assert.That(_ended, Is.EqualTo(new[] { JoinRefusal.LoginNeeded }));

            _join.Play(_server);
            for (var i = 1; i <= ClientJoin.TicketsOfAnotherVersion; i++)
            {
                Tell(new TicketAnswer { Ticket = "t", ContentVersion = 7 });
                numbers.Answer(JoinRefusal.None);
                Refuse(JoinRefusal.OtherVersion);
                Wait(5.1f);
            }

            Assert.That(_ended, Is.EqualTo(new[] { JoinRefusal.LoginNeeded, JoinRefusal.OtherVersion }), "really old: refused");
        }

        [Test]
        public void WhileTheServerStarts_AnotherVersionIsNotBelieved_ButNotForEver()
        {
            var numbers = WithNumbers();
            _join.Play(_server);
            for (var i = 1; i <= ClientJoin.ProbesOfAnotherVersion; i++)
            {
                Assert.That(_ended, Is.Empty);
                Tell(new TicketAnswer { Ticket = "", IsProbe = true });
                Refuse(JoinRefusal.OtherVersion);
                Wait(5.1f);
            }

            Assert.That(_ended, Is.EqualTo(new[] { JoinRefusal.OtherVersion }));
            Assert.That(numbers.Asked, Is.Empty, "nobody knew the version, so the numbers in use stay");
        }

        // ------------------------------------------------------------------ the server starts again (ADR 045)

        /// <summary>In the game with version 1, and then the server says goodbye.</summary>
        private Numbers InAServerThatStartsAgain()
        {
            var numbers = WithNumbers();
            _join.Play(_server);
            Try(numbers, 1);
            _join.OnAccepted();
            Refuse(JoinRefusal.Restarting);
            Assert.That((_join.Step, _join.LastRefusal), Is.EqualTo((JoinStep.Waiting, JoinRefusal.Restarting)));
            return numbers;
        }

        /// <summary>One try up to the connection, with a ticket that names this version.</summary>
        private void Try(Numbers numbers, long version)
        {
            Tell(new TicketAnswer { Ticket = "t", ContentVersion = version });
            numbers.Answer(JoinRefusal.None);
            Assert.That(_join.Step, Is.EqualTo(JoinStep.Connecting));
        }

        [Test]
        public void AfterARestart_ItTriesEveryTwoSeconds_AndTheReasonStays()
        {
            var numbers = InAServerThatStartsAgain();
            for (var i = 2; i <= 6; i++)
            {
                Wait(ClientJoin.RestartPauseSeconds - 0.1f);
                Assert.That(_asked, Has.Count.EqualTo(i - 1));
                Wait(0.2f);
                Assert.That(_asked, Has.Count.EqualTo(i));
                Try(numbers, 1);
                switch (i % 3)
                {
                    case 0: _join.OnStopped(); break; // nobody is listening yet
                    case 1: Refuse(JoinRefusal.NotReady); break;
                    default: Refuse(JoinRefusal.TicketRefused); break; // it was for the run before
                }

                Assert.That((_join.Step, _join.LastRefusal), Is.EqualTo((JoinStep.Waiting, JoinRefusal.Restarting)));
            }

            Wait(2.1f);
            Try(numbers, 2);
            _join.OnAccepted();
            Assert.That((_join.Step, _join.LastRefusal), Is.EqualTo((JoinStep.Joined, JoinRefusal.None)));

            _join.OnStopped();
            Assert.That(_join.LastRefusal, Is.EqualTo(JoinRefusal.None), "that was long ago: this time the connection was lost");
            Wait(1.1f);
            Assert.That(_join.Step, Is.EqualTo(JoinStep.Ticket), "the usual first pause");
        }

        [Test]
        public void AServerThatDoesNotComeBack_IsAskedLessOftenAfterAMinute()
        {
            var numbers = InAServerThatStartsAgain();
            for (var end = _now + ClientJoin.RestartSeconds; _now < end;)
            {
                Wait(2.1f);
                Try(numbers, 1);
                _join.OnStopped();
            }

            var asked = _asked.Count;
            Wait(4.9f);
            Assert.That(_asked, Has.Count.EqualTo(asked));
            Wait(0.2f);
            Assert.That(_asked, Has.Count.EqualTo(asked + 1));
            Assert.That(_join.LastRefusal, Is.EqualTo(JoinRefusal.Restarting));
        }

        /// <summary>The port is open before the API knows the new run: these tickets still name the version from before.</summary>
        [Test]
        public void TicketsFromBeforeTheRestart_DoNotMeanANewPage()
        {
            var numbers = InAServerThatStartsAgain();
            for (var i = 0; i < 3 * ClientJoin.TicketsOfAnotherVersion; i++)
            {
                Wait(2.1f);
                Try(numbers, 1);
                Refuse(JoinRefusal.OtherVersion);
                Assert.That((_join.Step, _join.LastRefusal), Is.EqualTo((JoinStep.Waiting, JoinRefusal.Restarting)));
            }

            Wait(2.1f);
            Try(numbers, 2);
            _join.OnAccepted();
            Assert.That(_join.Step, Is.EqualTo(JoinStep.Joined));
            Assert.That(_ended, Is.Empty);
        }

        [Test]
        public void AfterARestart_APageThatIsReallyOld_StillLearnsIt()
        {
            var numbers = InAServerThatStartsAgain();
            for (var i = 0; i < ClientJoin.TicketsOfAnotherVersion; i++)
            {
                Assert.That(_ended, Is.Empty);
                Wait(5.1f);
                Try(numbers, 2); // the numbers of the new run, and it is refused all the same
                Refuse(JoinRefusal.OtherVersion);
            }

            Assert.That(_ended, Is.EqualTo(new[] { JoinRefusal.OtherVersion }));

            // Also when the restart brought no other numbers but another build.
            _ended.Clear();
            numbers = InAServerThatStartsAgain();
            for (var i = 0; i < 100 && _ended.Count == 0; i++)
            {
                Wait(5.1f);
                Try(numbers, 1);
                Refuse(JoinRefusal.OtherVersion);
            }

            Assert.That(_ended, Is.EqualTo(new[] { JoinRefusal.OtherVersion }), "not for ever");
        }

        [Test]
        public void AfterARestart_OtherReasonsAreStillSaid()
        {
            var numbers = InAServerThatStartsAgain();
            Wait(2.1f);
            Try(numbers, 1);
            Refuse(JoinRefusal.ServerFull);
            Assert.That(_join.LastRefusal, Is.EqualTo(JoinRefusal.ServerFull));
            Wait(14.9f);
            Assert.That(_join.Step, Is.EqualTo(JoinStep.Waiting));
            Wait(0.2f);
            Try(numbers, 1);
            Refuse(JoinRefusal.Banned);
            Assert.That(_ended, Is.EqualTo(new[] { JoinRefusal.Banned }));

            _join.Play(_server);
            _join.OnStopped();
            Try(numbers, 1);
            _join.OnStopped();
            Assert.That(_join.LastRefusal, Is.EqualTo(JoinRefusal.None), "a new start knows nothing of it");
        }

        [Test]
        public void AnAddressTypedInByHand_IsTriedAgainAfterARestart()
        {
            _join.Tickets = null;
            _join.KeepsTrying = false;
            _join.Play(_server);
            Refuse(JoinRefusal.Restarting); // before it was in
            Wait(2.1f);
            _join.OnStopped();
            Assert.That(_join.Step, Is.EqualTo(JoinStep.Waiting), "the server said that it comes back");
        }

        [Test]
        public void TheRestart_HasItsOwnNumberAndWords()
        {
            Assert.That((byte)JoinRefusal.Restarting, Is.EqualTo(11), "it is on the wire");
            Assert.That(JoinRefusal.Restarting.TryAgain());
            Assert.That(MenuText.Of(JoinRefusal.Restarting), Is.EqualTo("The server starts again. You come back by yourself."));
        }

        [Test]
        public void SharedContent_ChangesWithEveryPart()
        {
            SharedContent.Set("test", 1u);
            var one = SharedContent.Hash;
            SharedContent.Set("test", 2u);
            Assert.That(SharedContent.Hash, Is.Not.EqualTo(one));
            SharedContent.Set("test", 1u);
            Assert.That(SharedContent.Hash, Is.EqualTo(one));
        }
    }
}
