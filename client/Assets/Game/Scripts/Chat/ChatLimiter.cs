using System;

namespace Game.Chat
{
    /// <summary>
    /// One line per second with <see cref="ChatRules.Burst"/> in hand (ADR 016 C7). Holds one number: when all lines taken so
    /// far are paid for. No clock of its own and nothing to update.
    /// </summary>
    public struct ChatLimiter
    {
        private double _paid;

        /// <param name="now">Seconds of any steady clock.</param>
        /// <param name="slack">Seconds a line may come early: the server's allowance for an uneven network.</param>
        public bool TryTake(double now, double slack = 0d)
        {
            var paid = Math.Max(_paid, now);
            if (paid - now > (ChatRules.Burst - 1) * ChatRules.SecondsPerLine + slack)
            {
                return false;
            }

            _paid = paid + ChatRules.SecondsPerLine;
            return true;
        }

        /// <summary>All lines are paid for: the same as a new one.</summary>
        public bool IsFull(double now) => _paid <= now;
    }
}
