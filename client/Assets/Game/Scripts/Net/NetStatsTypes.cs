using System;
using System.Collections.Generic;

namespace Game.Net
{
    /// <summary>Cumulative transport payload counters (bytes and messages handed to / received from the transport).</summary>
    public struct TrafficTotals
    {
        public long BytesIn;
        public long BytesOut;
        public long PacketsIn;
        public long PacketsOut;

        public void AddIn(int bytes)
        {
            BytesIn += bytes;
            PacketsIn++;
        }

        public void AddOut(int bytes)
        {
            BytesOut += bytes;
            PacketsOut++;
        }

        /// <summary>Per-second rates between two snapshots taken <paramref name="seconds"/> apart.</summary>
        public static NetTrafficRates Rate(in TrafficTotals from, in TrafficTotals to, float seconds)
        {
            if (seconds <= 0f)
            {
                return default;
            }

            return new NetTrafficRates
            {
                BytesInPerSecond = (to.BytesIn - from.BytesIn) / seconds,
                BytesOutPerSecond = (to.BytesOut - from.BytesOut) / seconds,
                PacketsInPerSecond = (to.PacketsIn - from.PacketsIn) / seconds,
                PacketsOutPerSecond = (to.PacketsOut - from.PacketsOut) / seconds,
            };
        }
    }

    public struct NetTrafficRates
    {
        public float BytesInPerSecond;
        public float BytesOutPerSecond;

        /// <summary>Transport messages per second; on a client roughly the snapshot rate it receives.</summary>
        public float PacketsInPerSecond;

        public float PacketsOutPerSecond;
    }

    /// <summary>Turns cumulative <see cref="TrafficTotals"/> into rates over fixed windows (1 s by default).</summary>
    public sealed class TrafficRateMeter
    {
        private TrafficTotals _windowStartTotals;
        private float _windowStartTime = -1f;

        /// <summary>Rates of the last completed window.</summary>
        public NetTrafficRates Rates { get; private set; }

        /// <param name="now">Seconds, any monotonic clock.</param>
        public void Update(in TrafficTotals totals, float now, float windowSeconds = 1f)
        {
            if (_windowStartTime < 0f)
            {
                Restart(totals, now);
                return;
            }

            var elapsed = now - _windowStartTime;
            if (elapsed >= windowSeconds)
            {
                Rates = TrafficTotals.Rate(_windowStartTotals, totals, elapsed);
                _windowStartTotals = totals;
                _windowStartTime = now;
            }
        }

        public void Restart(in TrafficTotals totals, float now)
        {
            _windowStartTotals = totals;
            _windowStartTime = now;
            Rates = default;
        }
    }

    /// <summary>
    /// How far the owner's predicted position jumped when the server state arrived (reconcile + replay), metres.
    /// Most reconciles agree to within millimetres; a <em>correction</em> is one above <see cref="CorrectionThreshold"/>.
    /// </summary>
    public sealed class PredictionErrorStats
    {
        public const float CorrectionThreshold = 0.01f;

        private double _sum;
        private double _correctionSum;

        public int Reconciles { get; private set; }
        public int Corrections { get; private set; }

        /// <summary>Error of the latest reconcile.</summary>
        public float Last { get; private set; }

        public float Max { get; private set; }

        /// <summary>Mean over all reconciles.</summary>
        public float Mean => Reconciles > 0 ? (float)(_sum / Reconciles) : 0f;

        /// <summary>Mean over corrections only (how big a visible snap is).</summary>
        public float MeanCorrection => Corrections > 0 ? (float)(_correctionSum / Corrections) : 0f;

        public void Report(float error)
        {
            Reconciles++;
            Last = error;
            _sum += error;
            Max = Math.Max(Max, error);
            if (error > CorrectionThreshold)
            {
                Corrections++;
                _correctionSum += error;
            }
        }

        public void Reset()
        {
            _sum = 0d;
            _correctionSum = 0d;
            Reconciles = 0;
            Corrections = 0;
            Last = 0f;
            Max = 0f;
        }
    }

    public struct DurationSummary
    {
        public int Count;
        public float P50;
        public float P99;
        public float Max;
        public float Mean;
    }

    /// <summary>Collects durations (e.g. server tick cost in ms) and summarises them with nearest-rank percentiles.</summary>
    public sealed class DurationSamples
    {
        private readonly List<float> _values = new List<float>(256);
        private float[] _sorted = new float[256];

        public int Count => _values.Count;

        public void Add(float value) => _values.Add(value);

        public void Clear() => _values.Clear();

        public DurationSummary Summarize()
        {
            var count = _values.Count;
            if (count == 0)
            {
                return default;
            }

            if (_sorted.Length < count)
            {
                _sorted = new float[Math.Max(count, _sorted.Length * 2)];
            }

            _values.CopyTo(_sorted);
            Array.Sort(_sorted, 0, count);
            var sum = 0d;
            for (var i = 0; i < count; i++)
            {
                sum += _sorted[i];
            }

            return new DurationSummary
            {
                Count = count,
                P50 = _sorted[Rank(0.50, count)],
                P99 = _sorted[Rank(0.99, count)],
                Max = _sorted[count - 1],
                Mean = (float)(sum / count),
            };
        }

        /// <summary>Nearest-rank index: the smallest value with at least <paramref name="p"/> of the samples at or below it.</summary>
        private static int Rank(double p, int count) => Math.Min(count - 1, Math.Max(0, (int)Math.Ceiling(p * count) - 1));
    }
}
