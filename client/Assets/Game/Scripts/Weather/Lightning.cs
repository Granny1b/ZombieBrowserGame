using Game.Net;

namespace Game.Weather
{
    /// <summary>
    /// Flashes of lightning from the server's tick alone (ADR 048 D4), so everybody sees the same one. At most one in each span
    /// of ten seconds, and always one swell that fades: never a flicker.
    /// </summary>
    public static class Lightning
    {
        public const int SpanTicks = 10 * NetworkTimings.ServerTickRate;

        private const float RiseTicks = 2f, FadeTicks = 14f;

        /// <summary>A flash begins in the first part of its span, so that two never come close together.</summary>
        private const int LatestTicks = SpanTicks * 6 / 10;

        /// <summary>The flash of a span. False = there is none.</summary>
        /// <param name="perMinute">How many there are in a minute, about.</param>
        /// <param name="begins">Its first tick, counted from the span's.</param>
        /// <param name="metres">How far away it is: the thunder needs a while.</param>
        public static bool TryOf(uint span, float perMinute, out int begins, out float metres)
        {
            var hash = StableHash.Add(StableHash.Begin(), span);
            hash ^= hash >> 15;
            hash *= 0x2C1B3C6Du;
            hash ^= hash >> 12;
            begins = (int)((hash & 0xFF) * LatestTicks / 256);
            metres = 250f + (hash >> 8 & 0xFF) * (2400f / 255f);
            return (hash >> 16) / 65536f < perMinute * SpanTicks / (60f * NetworkTimings.ServerTickRate);
        }

        /// <summary>How bright it is at a tick, 0 to 1. Near ones are brighter.</summary>
        public static float At(double tick, float perMinute)
        {
            var whole = (uint)(long)System.Math.Floor(tick);
            if (perMinute <= 0f || !TryOf(whole / SpanTicks, perMinute, out var begins, out var metres))
            {
                return 0f;
            }

            var since = (float)(whole % SpanTicks + (tick - System.Math.Floor(tick)) - begins);
            var swell = since < 0f || since > RiseTicks + FadeTicks ? 0f : since < RiseTicks ? since / RiseTicks : 1f - (since - RiseTicks) / FadeTicks;
            return swell * swell * (1.1f - metres / 4400f);
        }
    }
}
