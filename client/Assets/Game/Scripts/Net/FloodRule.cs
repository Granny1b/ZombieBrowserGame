using System;
using System.Collections.Generic;

namespace Game.Net
{
    /// <summary>
    /// Server: which clients send far more than a player can (ADR 036). Asked about once a second with each client's totals. A
    /// client goes after <see cref="GuardOptions.FloodSeconds"/> bad seconds in a row, so what a stalled connection sends at once
    /// when it comes back is no flood: that is one bad second. It also goes when its average over <see cref="LongSeconds"/> is
    /// above the same limits, or one good second now and then would let it send without end. No engine, no clock of its own.
    /// </summary>
    public sealed class FloodRule
    {
        /// <summary>
        /// Long enough for the worst honest burst: a connection that says nothing for 60 s is dropped, and 60 s of an honest player
        /// at once are about 2600 messages; the average allows 6000.
        /// </summary>
        public const int LongSeconds = 20;

        private sealed class Seen
        {
            public readonly Queue<(float Seconds, NetTrafficRates Rates)> Checks = new Queue<(float, NetTrafficRates)>();
            public TrafficTotals Totals;
            public int BadSeconds;
            public bool IsCut;
        }

        private readonly Dictionary<int, Seen> _clients = new Dictionary<int, Seen>();
        private readonly int _messages;
        private readonly int _bytes;
        private readonly int _seconds;
        private readonly int _longSeconds;

        public FloodRule(in GuardOptions options)
        {
            _messages = options.MessagesPerSecond;
            _bytes = options.KilobytesPerSecond * 1024;
            _seconds = Math.Max(1, options.FloodSeconds);
            _longSeconds = Math.Max(LongSeconds, _seconds);
        }

        public bool IsOn => _messages > 0 || _bytes > 0;

        /// <summary>
        /// True once, when this client has to go. <paramref name="seconds"/>: the time since the last question; a longer one (the
        /// server stood still) counts as one second with the average, never as several.
        /// <paramref name="rates"/> and <paramref name="over"/>: what it sent, and over how many seconds, for the log.
        /// </summary>
        public bool IsFlood(int clientId, in TrafficTotals totals, float seconds, out NetTrafficRates rates, out int over)
        {
            if (!_clients.TryGetValue(clientId, out var seen))
            {
                _clients[clientId] = seen = new Seen();
            }

            rates = TrafficTotals.Rate(seen.Totals, totals, seconds);
            over = _seconds;
            seen.Totals = totals;
            seen.BadSeconds = IsTooMuch(rates) ? seen.BadSeconds + 1 : 0;
            var average = Average(seen, seconds, rates);
            if (seen.IsCut)
            {
                return false;
            }

            if (seen.BadSeconds < _seconds)
            {
                if (!IsTooMuch(average))
                {
                    return false;
                }

                rates = average;
                over = _longSeconds;
            }

            seen.IsCut = true;
            return true;
        }

        private bool IsTooMuch(in NetTrafficRates rates) =>
            _messages > 0 && rates.PacketsInPerSecond > _messages || _bytes > 0 && rates.BytesInPerSecond > _bytes;

        // Over the last 20 seconds; a client that is newer than that counts as silent before.
        private NetTrafficRates Average(Seen seen, float seconds, in NetTrafficRates rates)
        {
            seen.Checks.Enqueue((seconds, rates));
            var time = 0f;
            foreach (var check in seen.Checks)
            {
                time += check.Seconds;
            }

            while (time - seen.Checks.Peek().Seconds >= _longSeconds)
            {
                time -= seen.Checks.Dequeue().Seconds;
            }

            var sum = default(NetTrafficRates);
            foreach (var check in seen.Checks)
            {
                sum.PacketsInPerSecond += check.Rates.PacketsInPerSecond * check.Seconds;
                sum.BytesInPerSecond += check.Rates.BytesInPerSecond * check.Seconds;
            }

            time = Math.Max(time, _longSeconds);
            sum.PacketsInPerSecond /= time;
            sum.BytesInPerSecond /= time;
            return sum;
        }

        /// <summary>The client has gone; its number may be somebody else's soon.</summary>
        public void Forget(int clientId) => _clients.Remove(clientId);

        public void Clear() => _clients.Clear();
    }
}
