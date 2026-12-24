using Game.Net;
using NUnit.Framework;

namespace Game.Tests.EditMode
{
    /// <summary>Reconnect timing (ADR 001 M2): 1, 2, 4 s, then every 5 s; reset once connected.</summary>
    public sealed class ReconnectBackoffTests
    {
        [Test]
        public void Delays_Are_1_2_4_ThenCappedAt5()
        {
            var backoff = new ReconnectBackoff();
            var delays = new float[6];
            for (var i = 0; i < delays.Length; i++)
            {
                delays[i] = backoff.Schedule(0f);
            }

            Assert.That(delays, Is.EqualTo(new[] { 1f, 2f, 4f, 5f, 5f, 5f }));
            Assert.That(backoff.Attempt, Is.EqualTo(6));
        }

        [Test]
        public void APause_CanBeLonger_OrShorter()
        {
            var backoff = new ReconnectBackoff();
            Assert.That(backoff.Schedule(0f, atLeast: 15f), Is.EqualTo(15f));
            Assert.That(backoff.Schedule(0f, 2f, 2f), Is.EqualTo(2f));
            Assert.That(backoff.Schedule(0f, 2f, 2f), Is.EqualTo(2f), "instead of 4");
            Assert.That(backoff.Schedule(0f), Is.EqualTo(5f), "they were counted");
        }

        [Test]
        public void TryConsume_FiresOnceWhenDue()
        {
            var backoff = new ReconnectBackoff();
            backoff.Schedule(10f);

            Assert.That(backoff.IsPending, Is.True);
            Assert.That(backoff.TryConsume(10.5f), Is.False);
            Assert.That(backoff.TryConsume(11f), Is.True);
            Assert.That(backoff.TryConsume(12f), Is.False);
            Assert.That(backoff.IsPending, Is.False);
        }

        [Test]
        public void CancelPending_KeepsTheAttemptCount_Reset_StartsOver()
        {
            var backoff = new ReconnectBackoff();
            backoff.Schedule(0f);
            backoff.Schedule(0f);
            backoff.CancelPending();

            Assert.That(backoff.IsPending, Is.False);
            Assert.That(backoff.Schedule(0f), Is.EqualTo(4f), "third attempt");

            backoff.Reset();
            Assert.That(backoff.Attempt, Is.Zero);
            Assert.That(backoff.IsPending, Is.False);
            Assert.That(backoff.Schedule(0f), Is.EqualTo(1f));
        }
    }
}
