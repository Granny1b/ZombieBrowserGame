using System;
using System.Collections.Generic;
using Game.Net;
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
