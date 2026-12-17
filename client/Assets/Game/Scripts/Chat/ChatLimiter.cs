using System;

namespace Game.Chat
{
    /// <summary>
    /// So many at once, then one per so many seconds (ADR 016 C7). Holds one number: when all that was taken so far is paid
    /// for. No clock of its own and nothing to update.
    /// </summary>
    public struct ChatLimiter
    {
        private double _paid;

        /// <param name="now">Seconds of any steady clock.</param>
        public bool TryTake(double now, int burst = ChatRules.Burst, double seconds = ChatRules.SecondsPerLine)
        {
            var paid = Math.Max(_paid, now);
            if (paid - now > (burst - 1) * seconds)
            {
                return false;
            }

            _paid = paid + seconds;
            return true;
        }

        /// <summary>All is paid for: the same as a new one.</summary>
        public bool IsFull(double now) => _paid <= now;
    }
}
