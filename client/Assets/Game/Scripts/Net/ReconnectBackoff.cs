using System;

namespace Game.Net
{
    /// <summary>
    /// When to try the next automatic reconnect: after 1, 2 and 4 seconds, then every 5 seconds until the client is
    /// connected again (ADR 001, M2: back within 5 s once the server is reachable). Times are passed in, so it is
    /// testable without Unity's clock.
    /// </summary>
    public sealed class ReconnectBackoff
    {
        private static readonly float[] Delays = { 1f, 2f, 4f, 5f };

        /// <summary>Attempts scheduled since the client was last connected.</summary>
        public int Attempt { get; private set; }

        /// <summary>When the next attempt is due, or <see cref="float.PositiveInfinity"/> when none is pending.</summary>
        public float NextAttemptTime { get; private set; } = float.PositiveInfinity;

        public bool IsPending => !float.IsPositiveInfinity(NextAttemptTime);

        /// <summary>The delay before attempt number <paramref name="attempt"/> (0-based).</summary>
        public static float DelayFor(int attempt) => Delays[Math.Min(Math.Max(attempt, 0), Delays.Length - 1)];

        /// <summary>Schedules the next attempt and returns its delay in seconds.</summary>
        /// <param name="atLeast">A longer pause than the usual one, for an answer that does not change so soon.</param>
        /// <param name="atMost">A shorter one, for a server that said it is back in a moment.</param>
        public float Schedule(float now, float atLeast = 0f, float atMost = float.PositiveInfinity)
        {
            var delay = Math.Min(Math.Max(DelayFor(Attempt), atLeast), atMost);
            Attempt++;
            NextAttemptTime = now + delay;
            return delay;
        }

        /// <summary>True once when the pending attempt is due; the caller then connects.</summary>
        public bool TryConsume(float now)
        {
            if (now < NextAttemptTime)
            {
                return false;
            }

            NextAttemptTime = float.PositiveInfinity;
            return true;
        }

        /// <summary>Drops the pending attempt but keeps counting (a connect is already under way).</summary>
        public void CancelPending() => NextAttemptTime = float.PositiveInfinity;

        /// <summary>Connected again, or the user gave up: start from the first delay next time.</summary>
        public void Reset()
        {
            Attempt = 0;
            NextAttemptTime = float.PositiveInfinity;
        }
    }
}
