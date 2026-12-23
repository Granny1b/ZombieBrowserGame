using System;
using System.Collections.Generic;

namespace Game.Net
{
    /// <summary>
    /// Server: which clients send far more than a player can (ADR 036). Asked about once a second with each client's totals. A
    /// client goes after <see cref="GuardOptions.FloodSeconds"/> bad seconds in a row, so what a stalled connection sends at once
    /// when it comes back is no flood: that is one bad second. No engine, no clock of its own.
    /// </summary>
    public sealed class FloodRule
    {
        private struct Seen
        {
            public TrafficTotals Totals;
            public int BadSeconds;
            public bool IsCut;
        }

        private readonly Dictionary<int, Seen> _clients = new Dictionary<int, Seen>();
        private readonly int _messages;
        private readonly int _bytes;
        private readonly int _seconds;

        public FloodRule(in GuardOptions options)
        {
            _messages = options.MessagesPerSecond;
            _bytes = options.KilobytesPerSecond * 1024;
            _seconds = Math.Max(1, options.FloodSeconds);
        }

        public bool IsOn => _messages > 0 || _bytes > 0;

        /// <summary>
        /// True once, when this client has to go. <paramref name="seconds"/>: the time since the last question; a longer one (the
        /// server stood still) counts as one second with the average, never as several.
        /// </summary>
        public bool IsFlood(int clientId, in TrafficTotals totals, float seconds, out NetTrafficRates rates)
        {
            _clients.TryGetValue(clientId, out var seen);
            rates = TrafficTotals.Rate(seen.Totals, totals, seconds);
            var isBad = _messages > 0 && rates.PacketsInPerSecond > _messages || _bytes > 0 && rates.BytesInPerSecond > _bytes;
            seen.Totals = totals;
            seen.BadSeconds = isBad ? seen.BadSeconds + 1 : 0;
            var goes = !seen.IsCut && seen.BadSeconds >= _seconds;
            seen.IsCut |= goes;
            _clients[clientId] = seen;
            return goes;
        }

        /// <summary>The client has gone; its number may be somebody else's soon.</summary>
        public void Forget(int clientId) => _clients.Remove(clientId);

        public void Clear() => _clients.Clear();
    }
}
