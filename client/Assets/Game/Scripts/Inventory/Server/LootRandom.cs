using System;

namespace Game.Inventory.Server
{
    /// <summary>
    /// SplitMix64: a small generator whose results are the same on every platform and runtime, which
    /// <see cref="Random"/> does not promise.
    /// </summary>
    public struct LootRandom
    {
        private ulong _state;

        public LootRandom(ulong seed) => _state = seed;

        public ulong Next()
        {
            unchecked
            {
                _state += 0x9E3779B97F4A7C15UL;
                return LootSeed.Scramble(_state);
            }
        }

        /// <summary>0 .. <paramref name="bound"/> - 1, every value equally likely.</summary>
        public long Below(long bound)
        {
            if (bound < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(bound), bound, "At least 1.");
            }

            // Skip the first 2^64 mod bound values: without it the low results would be slightly more likely.
            var n = (ulong)bound;
            var skip = unchecked(0UL - n) % n;
            ulong value;
            do
            {
                value = Next();
            }
            while (value < skip);

            return (long)(value % n);
        }

        /// <summary><paramref name="min"/> .. <paramref name="max"/>, both included.</summary>
        public int Range(int min, int max) => (int)(min + Below((long)max - min + 1));
    }

    /// <summary>
    /// The seed of one refill of one loot spot (ADR 007 I7): repeatable from the server's log, not predictable for a player
    /// who does not know the secret.
    /// </summary>
    public static class LootSeed
    {
        /// <param name="serverSecret">Random per server start, never sent to clients.</param>
        public static ulong Of(ulong serverSecret, int lootSpot, int refill)
        {
            unchecked
            {
                var place = (ulong)(uint)lootSpot << 32 | (uint)refill;
                return Scramble(Scramble(serverSecret + 0x9E3779B97F4A7C15UL) ^ place);
            }
        }

        internal static ulong Scramble(ulong z)
        {
            unchecked
            {
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }
    }
}
