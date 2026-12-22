using System;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace Game.Net
{
    /// <summary>
    /// Mean, 99th percentile and maximum of the newest samples, for the server stats line. Never allocates after it was made:
    /// what does not fit replaces the oldest sample (the maximum counts them all).
    /// </summary>
    public sealed class RecentTimes
    {
        private readonly float[] _values;
        private readonly float[] _sorted;
        private long _count;
        private double _sum;
        private float _max;

        public RecentTimes(int capacity = 512)
        {
            _values = new float[capacity];
            _sorted = new float[capacity];
        }

        public long Count => _count;
        public double Mean => _count > 0 ? _sum / _count : 0d;
        public float Max => _max;

        public void Add(double value)
        {
            _values[_count++ % _values.Length] = (float)value;
            _sum += value;
            _max = Math.Max(_max, (float)value);
        }

        /// <summary>Nearest rank, like <see cref="DurationSamples"/>.</summary>
        public float Percentile(double p)
        {
            var count = (int)Math.Min(_count, _values.Length);
            if (count == 0)
            {
                return 0f;
            }

            Array.Copy(_values, _sorted, count);
            Array.Sort(_sorted, 0, count);
            return _sorted[Math.Min(count - 1, Math.Max(0, (int)Math.Ceiling(p * count) - 1))];
        }

        public void Clear()
        {
            _count = 0;
            _sum = 0d;
            _max = 0f;
        }

        /// <summary><c>{"mean":0.1,"p99":0.2,"max":0.3,"n":150}</c>, and starts over.</summary>
        public void TakeJson(StringBuilder json, string format = "0.000")
        {
            var c = CultureInfo.InvariantCulture;
            json.Append("{\"mean\":").Append(Mean.ToString(format, c)).Append(",\"p99\":").Append(Percentile(0.99).ToString(format, c))
                .Append(",\"max\":").Append(_max.ToString(format, c)).Append(",\"n\":").Append(_count).Append('}');
            Clear();
        }
    }

    /// <summary>
    /// What the shot validation costs, microseconds since the last stats line. Kept beside <c>FireStats</c>, which only knows
    /// the mean and the maximum since the start.
    /// </summary>
    public static class ShotTimes
    {
        /// <summary>One shot: the rewind and all its rays.</summary>
        public static readonly RecentTimes Rewind = new RecentTimes(4096);

        /// <summary>A shot that has to wait for its input: collecting whom it may hit.</summary>
        public static readonly RecentTimes Arrival = new RecentTimes(4096);

        /// <summary>One tick of one projectile.</summary>
        public static readonly RecentTimes Chord = new RecentTimes(4096);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Rewind.Clear();
            Arrival.Clear();
            Chord.Clear();
        }
    }
}
