using System;
using System.Text;

namespace Game.Net
{
    /// <summary>
    /// Server, per player (ADR 005 W22, round 1 instrumentation): how many of its client's inputs waited in the netcode's
    /// server input queue at each tick (a histogram over the stats interval) and how many input ticks were never simulated
    /// (dropped). FishNet 4.7.5 keeps at most 15 (+1) inputs per player, drops the oldest above that and consumes one per
    /// tick; S13 saw 12-15 waiting at 120 ms. A drop shows as a gap in the input ticks the server simulates: over
    /// WebSocket (TCP) nothing is lost in transit, so a gap is an input the queue dropped (or one so late that a newer
    /// one ran first). In the <c>server-stats</c> line as <c>inputQueue</c> per client.
    /// </summary>
    public sealed class InputQueueStats
    {
        /// <summary>FishNet's server cap (<c>PredictionManager._maximumServerReplicates</c>).</summary>
        public const int FishNetServerCap = 15;

        /// <summary>Histogram buckets: depth 0 .. <see cref="FishNetServerCap"/> + 1 (the cap check runs before the enqueue).</summary>
        public const int Buckets = FishNetServerCap + 2;

        private readonly int[] _histogram = new int[Buckets];
        private int _samples;
        private int _max;
        private bool _hasTick;
        private uint _lastInputTick;

        /// <summary>Input ticks never simulated since start (gaps between consecutive simulated input ticks).</summary>
        public long DroppedTotal { get; private set; }

        /// <summary>Input ticks never simulated in the current interval.</summary>
        public int DroppedInterval { get; private set; }

        /// <summary>Ticks sampled in the current interval.</summary>
        public int Samples => _samples;

        /// <summary>The deepest queue seen in the current interval.</summary>
        public int Max => _max;

        /// <summary>Samples of depth <paramref name="depth"/> in the current interval (the last bucket counts deeper ones too).</summary>
        public int Count(int depth) => depth < 0 ? 0 : _histogram[Math.Min(depth, Buckets - 1)];

        /// <summary>A server tick: <paramref name="depth"/> inputs of this player were waiting before the tick consumed one.</summary>
        public void RecordDepth(int depth)
        {
            if (depth < 0)
            {
                return;
            }

            _histogram[Math.Min(depth, Buckets - 1)]++;
            _samples++;
            _max = Math.Max(_max, depth);
        }

        /// <summary>The server simulated the client's input of <paramref name="inputTick"/> (the owner's tick of that input).</summary>
        public void RecordSimulated(uint inputTick)
        {
            if (_hasTick && inputTick > _lastInputTick + 1u)
            {
                var gap = inputTick - _lastInputTick - 1u;
                DroppedTotal += gap;
                DroppedInterval += (int)Math.Min(gap, int.MaxValue - DroppedInterval);
            }

            if (!_hasTick || inputTick > _lastInputTick)
            {
                _lastInputTick = inputTick;
                _hasTick = true;
            }
        }

        /// <summary>The smallest depth with at least <paramref name="fraction"/> of the interval's samples at or below it.</summary>
        public int Percentile(double fraction)
        {
            if (_samples == 0)
            {
                return 0;
            }

            var needed = (long)Math.Ceiling(fraction * _samples);
            long seen = 0;
            for (var depth = 0; depth < Buckets; depth++)
            {
                seen += _histogram[depth];
                if (seen >= needed)
                {
                    return depth;
                }
            }

            return Buckets - 1;
        }

        /// <summary>Starts a new interval (the totals since start are kept).</summary>
        public void ResetInterval()
        {
            Array.Clear(_histogram, 0, _histogram.Length);
            _samples = 0;
            _max = 0;
            DroppedInterval = 0;
        }

        /// <summary>Forgets everything (a new player, a restarted server).</summary>
        public void Reset()
        {
            ResetInterval();
            DroppedTotal = 0;
            _hasTick = false;
            _lastInputTick = 0;
        }

        /// <summary>
        /// <c>{"n":ticks,"p50":d,"p99":d,"max":d,"hist":[count per depth 0..16, trailing zeros trimmed],"dropped":n,"droppedTotal":n}</c>.
        /// </summary>
        public void AppendJson(StringBuilder json)
        {
            json.Append("{\"n\":").Append(_samples)
                .Append(",\"p50\":").Append(Percentile(0.5))
                .Append(",\"p99\":").Append(Percentile(0.99))
                .Append(",\"max\":").Append(_max)
                .Append(",\"hist\":[");
            var last = Buckets - 1;
            while (last > 0 && _histogram[last] == 0)
            {
                last--;
            }

            for (var depth = 0; depth <= last; depth++)
            {
                json.Append(depth > 0 ? "," : string.Empty).Append(_histogram[depth]);
            }

            json.Append("],\"dropped\":").Append(DroppedInterval)
                .Append(",\"droppedTotal\":").Append(DroppedTotal).Append('}');
        }
    }
}
