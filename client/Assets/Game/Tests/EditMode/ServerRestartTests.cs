using Game.Net;
using NUnit.Framework;

namespace Game.Tests.EditMode
{
    /// <summary>When a server may start again by itself, and its countdown (ADR 045).</summary>
    public sealed class ServerRestartTests
    {
        private static readonly RestartFacts Fine = new RestartFacts { IsSavingServer = true, CanSave = true, SecondsUp = 3600f };

        private ServerRestart _restart;

        [SetUp]
        public void SetUp() => _restart = new ServerRestart();

        [Test]
        public void ItCountsDown_AndEndsOnce()
        {
            Assert.That(_restart.TryStart(100f, 30f, Fine), Is.EqualTo(RestartAnswer.Planned));
            Assert.That(_restart.TryGetSecondsLeft(110f, out var left), Is.True);
            Assert.That(left, Is.EqualTo(20f));
            Assert.That(_restart.Tick(129.9f, true), Is.False);
            Assert.That(_restart.Tick(130f, true), Is.True);
            Assert.That(_restart.Tick(131f, true), Is.False, "once");
            Assert.That(_restart.IsPlanned, Is.False);
        }

        [Test]
        public void WithoutAPlan_NothingEnds()
        {
            Assert.That(_restart.Tick(1e9f, true), Is.False);
            Assert.That(_restart.TryGetSecondsLeft(5f, out var left), Is.False);
            Assert.That(left, Is.Zero);
            Assert.That(_restart.Stop(), Is.False);
        }

        /// <summary>Whoever asks second does not move the end, neither nearer nor farther.</summary>
        [Test]
        public void OneCountdownAtATime()
        {
            _restart.TryStart(100f, 30f, Fine);
            Assert.That(_restart.Ask(Fine), Is.EqualTo(RestartAnswer.AlreadyPlanned));
            Assert.That(_restart.TryStart(105f, 10f, Fine), Is.EqualTo(RestartAnswer.AlreadyPlanned));
            Assert.That(_restart.TryStart(105f, 60f, Fine), Is.EqualTo(RestartAnswer.AlreadyPlanned));
            _restart.TryGetSecondsLeft(105f, out var left);
            Assert.That(left, Is.EqualTo(25f));
        }

        [Test]
        public void AStoppedCountdown_EndsNothing_AndAnotherOneMayStart()
        {
            _restart.TryStart(100f, 10f, Fine);
            Assert.That(_restart.Stop(), Is.True);
            Assert.That(_restart.Tick(200f, true), Is.False);
            Assert.That(_restart.TryStart(200f, 10f, Fine), Is.EqualTo(RestartAnswer.Planned));
        }

        /// <summary>What is not stored would be lost, so the end waits; an admin can still stop it.</summary>
        [Test]
        public void WhenTheApiGoesAwayMeanwhile_TheEndWaits()
        {
            _restart.TryStart(100f, 10f, Fine);
            Assert.That(_restart.Tick(115f, false), Is.False);
            Assert.That(_restart.TryGetSecondsLeft(115f, out var left), Is.True);
            Assert.That(left, Is.Zero);
            Assert.That(_restart.Tick(120f, true), Is.True);
        }

        [TestCase(10f, RestartAnswer.Planned)]
        [TestCase(30f, RestartAnswer.Planned)]
        [TestCase(60f, RestartAnswer.Planned)]
        [TestCase(0f, RestartAnswer.WrongTime)]
        [TestCase(-10f, RestartAnswer.WrongTime)]
        [TestCase(11f, RestartAnswer.WrongTime)]
        [TestCase(float.NaN, RestartAnswer.WrongTime)]
        [TestCase(float.PositiveInfinity, RestartAnswer.WrongTime)]
        public void OnlyTheThreeTimes(float seconds, RestartAnswer expected)
        {
            Assert.That(_restart.TryStart(100f, seconds, Fine), Is.EqualTo(expected));
            Assert.That(_restart.IsPlanned, Is.EqualTo(expected == RestartAnswer.Planned));
        }

        [Test]
        public void EveryReasonAgainstIt_IsSaid_AndNothingStarts()
        {
            void Refused(RestartFacts facts, RestartAnswer why)
            {
                Assert.That(_restart.Ask(facts), Is.EqualTo(why));
                Assert.That(_restart.TryStart(100f, 10f, facts), Is.EqualTo(why));
                Assert.That(_restart.IsPlanned, Is.False);
            }

            var facts = Fine;
            facts.IsSavingServer = false;
            Refused(facts, RestartAnswer.NotThisServer);
            facts = Fine;
            facts.IsEnding = true;
            Refused(facts, RestartAnswer.Ending);
            facts = Fine;
            facts.CanSave = false;
            Refused(facts, RestartAnswer.NotSaving);
            facts = Fine;
            facts.SecondsUp = ServerRestart.QuietSeconds - 0.1f;
            Refused(facts, RestartAnswer.TooSoon);
            facts.SecondsUp = ServerRestart.QuietSeconds;
            Assert.That(_restart.Ask(facts), Is.EqualTo(RestartAnswer.Planned));
        }
    }
}
