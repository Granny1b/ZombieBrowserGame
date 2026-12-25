using System;
using Game.Net;

namespace Game.Weather
{
    /// <summary>
    /// The weather of a server (ADR 044 W1): a mix of kinds at a tick, and the kind it goes to. How it is at any other tick
    /// follows from that, so nothing is sent while it changes, and who joins in the middle works out the same as the others.
    /// "60 % overcast" is a mix like every other: 60 % overcast and 40 % clear.
    /// </summary>
    public struct WeatherState : IEquatable<WeatherState>
    {
        /// <summary>The kind that is there without any weather. Always the first of the catalog.</summary>
        public const byte Clear = 0;

        /// <summary>Kinds in one mix. A change that an admin breaks off leaves a mix of both, the next one a mix of three.</summary>
        public const int MaxParts = 4;

        /// <summary>All shares of a mix together.</summary>
        public const int Whole = 255;

        /// <summary>Goes up with every change. 0 = nobody has said anything yet.</summary>
        public ushort Revision;

        /// <summary>The server's tick at which the change begins.</summary>
        public uint StartTick;

        /// <summary>0 = at once.</summary>
        public ushort LengthTicks;

        /// <summary>The kind it goes to, and how much of it (of <see cref="Whole"/>); the rest is clear.</summary>
        public byte To;
        public byte ToShare;

        /// <summary>An admin or the server's settings chose it: the server does not change it by itself.</summary>
        public bool Held;

        /// <summary>How many kinds the mix at the start has, 1 to <see cref="MaxParts"/>.</summary>
        public byte Parts;

        /// <summary>The plan the server chooses by, its place among the map's (ADR 048 D4). Only for the admin panel.</summary>
        public byte Plan;

        private uint _kinds, _shares; // a byte for each part

        public byte KindAt(int part) => (byte)(_kinds >> (8 * part));

        public byte ShareAt(int part) => (byte)(_shares >> (8 * part));

        public void SetPart(int part, byte kind, byte share)
        {
            var shift = 8 * part;
            _kinds = _kinds & ~(0xFFu << shift) | (uint)kind << shift;
            _shares = _shares & ~(0xFFu << shift) | (uint)share << shift;
        }

        /// <summary>Clear, and nothing else to come.</summary>
        public static WeatherState AllClear
        {
            get
            {
                var state = new WeatherState { Parts = 1, To = Clear, ToShare = Whole };
                state.SetPart(0, Clear, Whole);
                return state;
            }
        }

        /// <summary>How far the change is, 0 to 1. Slow at both ends.</summary>
        /// <param name="tick">The server's; a client draws between two of them.</param>
        public float Progress(double tick)
        {
            var passed = Since(StartTick, tick);
            return LengthTicks == 0 && passed < 0d ? 0f : (float)Ease(passed, LengthTicks);
        }

        /// <summary>Ticks since another one, also over the end of the tick numbers: right as long as the difference fits into an int.</summary>
        internal static double Since(uint start, double tick)
        {
            var whole = Math.Floor(tick);
            return unchecked((int)((uint)(long)whole - start)) + (tick - whole);
        }

        /// <summary>0 to 1, slow at both ends. No length: 1 at once.</summary>
        internal static double Ease(double passed, double length)
        {
            if (passed >= length)
            {
                return 1d;
            }

            var t = Math.Max(0d, passed / length);
            return t * t * (3d - 2d * t);
        }

        public bool IsChanging(double tick) => Progress(tick) < 1f;

        /// <summary>The share of every kind at a tick, by its number in the catalog; together 1. A kind this build does not know is clear.</summary>
        public void Mix(double tick, float[] shares)
        {
            Array.Clear(shares, 0, shares.Length);
            var there = Progress(tick);
            for (var i = 0; i < Parts; i++)
            {
                Add(shares, KindAt(i), (1f - there) * ShareAt(i) / Whole);
            }

            Add(shares, To, there * ToShare / Whole);
            Add(shares, Clear, there * (Whole - ToShare) / Whole);
        }

        private static void Add(float[] shares, byte kind, float share) => shares[kind < shares.Length ? kind : Clear] += share;

        /// <summary>A change that begins with the mix as it is at this tick: nothing jumps.</summary>
        /// <param name="scratch">One place for each kind of the catalog.</param>
        public WeatherState Next(uint tick, byte to, byte toShare, ushort lengthTicks, bool held, float[] scratch)
        {
            Mix(tick, scratch);
            var next = new WeatherState
            {
                Revision = Revision == ushort.MaxValue ? (ushort)1 : (ushort)(Revision + 1),
                StartTick = tick, LengthTicks = lengthTicks, To = to, ToShare = toShare, Held = held, Plan = Plan,
            };
            next.SetStart(scratch);
            return next;
        }

        /// <summary>Whole numbers that add up exactly. With more kinds than fit, the smallest ones join the largest.</summary>
        private void SetStart(float[] shares)
        {
            var left = Whole;
            Parts = 0;
            for (var part = 0; part < MaxParts; part++)
            {
                var best = -1;
                for (var kind = 0; kind < shares.Length; kind++)
                {
                    if (shares[kind] * Whole >= 0.5f && (best < 0 || shares[kind] > shares[best]))
                    {
                        best = kind;
                    }
                }

                if (best < 0)
                {
                    break;
                }

                var share = Math.Min(left, (int)Math.Round(shares[best] * Whole));
                shares[best] = 0f;
                if (share == 0)
                {
                    break;
                }

                SetPart(part, (byte)best, (byte)share);
                Parts++;
                left -= share;
            }

            if (Parts == 0)
            {
                SetPart(0, Clear, 0);
                Parts = 1;
            }

            SetPart(0, KindAt(0), (byte)(ShareAt(0) + left)); // the largest takes what rounding left over
        }

        public bool Equals(WeatherState o) =>
            Revision == o.Revision && StartTick == o.StartTick && LengthTicks == o.LengthTicks && To == o.To && ToShare == o.ToShare &&
            Held == o.Held && Parts == o.Parts && Plan == o.Plan && _kinds == o._kinds && _shares == o._shares;

        public override bool Equals(object obj) => obj is WeatherState other && Equals(other);

        public override int GetHashCode() => unchecked(Revision * 397 ^ (int)StartTick);

        /// <summary>Seconds to ticks, for the length of a change.</summary>
        public static ushort Ticks(float seconds) =>
            (ushort)Math.Max(0, Math.Min(ushort.MaxValue, Math.Round(seconds * NetworkTimings.ServerTickRate)));
    }
}
