using System;
using System.Collections.Generic;
using System.Globalization;

namespace Game.Survival
{
    /// <summary>
    /// The survival rules in the owner's words (ADR 023 S9): minutes, seconds, HP and percent. <c>SurvivalDefinition</c>
    /// holds them and the tool edits them; <see cref="Bake"/> turns them into <see cref="SurvivalSettings"/> and
    /// <see cref="Validate"/> says in plain words what is wrong. The defaults are the ADR's (D2 to D6).
    /// </summary>
    [Serializable]
    public sealed class SurvivalNumbers
    {
        public const float MaxMinutes = 24f * 60f;
        public const float MinSeconds = 0.1f;
        public const float MaxSeconds = 600f;
        public const float MaxHp = 100f;
        public const float MaxHitHp = 1000f;

        public float FoodLastsMinutes = 90f;
        public float WaterLastsMinutes = 60f;
        public float HungerDamageHp = 1f;
        public float HungerEverySeconds = 10f;
        public float RegenHp = 1f;
        public float RegenEverySeconds = 10f;
        public int RegenAbovePercent = 50;
        public float BleedDamageHp = 1f;
        public float BleedEverySeconds = 2f;
        public float BleedFromHitHp = 10f;
        public int ZombieBleedPercent = 33;

        public static SurvivalNumbers Default => new SurvivalNumbers();

        /// <summary>
        /// The rules' numbers. Values out of range are put inside it (the server must never run on nonsense); check
        /// <see cref="Validate"/> before saving.
        /// </summary>
        /// <param name="timeScale">Food and water run out this many times faster (<c>-survivalTimeScale</c>).</param>
        public SurvivalSettings Bake(int timeScale = 1)
        {
            const int rate = SurvivalSettings.TicksPerSecond;
            var settings = new SurvivalSettings
            {
                FoodLastsTicks = Ticks(Clamp(FoodLastsMinutes, 1f / 60f, MaxMinutes) * 60f),
                WaterLastsTicks = Ticks(Clamp(WaterLastsMinutes, 1f / 60f, MaxMinutes) * 60f),
                StarveCentiHp = CentiHp(Clamp(HungerDamageHp, 0f, MaxHp)),
                StarveIntervalTicks = Ticks(Clamp(HungerEverySeconds, MinSeconds, MaxSeconds)),
                RegenCentiHp = CentiHp(Clamp(RegenHp, 0f, MaxHp)),
                RegenIntervalTicks = Ticks(Clamp(RegenEverySeconds, MinSeconds, MaxSeconds)),
                RegenAbovePermille = Math.Max(0, Math.Min(99, RegenAbovePercent)) * 10,
                BleedCentiHp = CentiHp(Clamp(BleedDamageHp, 0f, MaxHp)),
                BleedIntervalTicks = Ticks(Clamp(BleedEverySeconds, MinSeconds, MaxSeconds)),
                BleedStartCentiHp = Math.Max(1, CentiHp(Clamp(BleedFromHitHp, 0.01f, MaxHitHp))),
                ZombieBleedPermille = Math.Max(0, Math.Min(100, ZombieBleedPercent)) * 10,
            };
            return settings.WithTimeScale(timeScale);

            static int Ticks(float seconds) => Math.Max(1, (int)Math.Round(seconds * rate, MidpointRounding.AwayFromZero));
        }

        /// <summary>Every problem in plain words; empty = fine.</summary>
        public List<string> Validate()
        {
            var problems = new List<string>();
            Range(problems, "Full food must last", FoodLastsMinutes, 1f, MaxMinutes, "minutes");
            Range(problems, "Full water must last", WaterLastsMinutes, 1f, MaxMinutes, "minutes");
            Range(problems, "Hunger and thirst may take", HungerDamageHp, 0f, MaxHp, "HP each time");
            Range(problems, "Hunger and thirst must hurt every", HungerEverySeconds, MinSeconds, MaxSeconds, "seconds");
            Range(problems, "Health that comes back may be", RegenHp, 0f, MaxHp, "HP each time");
            Range(problems, "Health must come back every", RegenEverySeconds, MinSeconds, MaxSeconds, "seconds");
            Range(problems, "Food and water must be above", RegenAbovePercent, 0f, 99f, "% for health to come back");
            Range(problems, "Bleeding may take", BleedDamageHp, 0f, MaxHp, "HP each time");
            Range(problems, "Bleeding must hurt every", BleedEverySeconds, MinSeconds, MaxSeconds, "seconds");
            Range(problems, "A hit that starts bleeding must take", BleedFromHitHp, 0.01f, MaxHitHp, "HP");
            Range(problems, "The share of zombie hits that start bleeding must be", ZombieBleedPercent, 0f, 100f, "%");
            return problems;
        }

        private static void Range(List<string> problems, string what, float value, float min, float max, string unit)
        {
            // Written so that a value that is not a number fails too.
            if (!(value >= min && value <= max))
            {
                problems.Add(string.Format(CultureInfo.InvariantCulture, "{0} {1} to {2} {3}, not {4}.", what, min, max, unit,
                    value));
            }
        }

        private static float Clamp(float value, float min, float max) => value >= min ? value <= max ? value : max : min;

        private static int CentiHp(float hp) => (int)Math.Round(hp * 100f, MidpointRounding.AwayFromZero);
    }
}
