namespace Game.Survival
{
    /// <summary>
    /// The numbers of the survival rules (ADR 023 D2 to D6), baked from <c>SurvivalDefinition</c>: integers, ticks at
    /// <see cref="TicksPerSecond"/>, centi-HP (1 HP = 100) and per mille. Server only: the client shows what the server
    /// sends, so they are not in the join hash. Do not change one after it was handed to the rules.
    /// </summary>
    public sealed class SurvivalSettings
    {
        /// <summary>The server's tick rate (<c>NetworkTimings.ServerTickRate</c>); this assembly does not see the netcode.</summary>
        public const int TicksPerSecond = 30;

        /// <summary>Full food or water, per mille.</summary>
        public const int Full = 1000;

        /// <summary>The largest <see cref="TimeScale"/>: a whole bar in 108 ticks at the ADR's 90 minutes.</summary>
        public const int MaxTimeScale = 1500;

        /// <summary>Ticks a full food bar lasts (D2: 90 minutes).</summary>
        public int FoodLastsTicks = 90 * 60 * TicksPerSecond;

        /// <summary>Ticks a full water bar lasts (D2: 60 minutes).</summary>
        public int WaterLastsTicks = 60 * 60 * TicksPerSecond;

        /// <summary>Health lost for empty food, and again for empty water, every <see cref="StarveIntervalTicks"/> (D3).</summary>
        public int StarveCentiHp = 100;

        public int StarveIntervalTicks = 10 * TicksPerSecond;

        /// <summary>Health back every <see cref="RegenIntervalTicks"/> when fed and not bleeding (D4).</summary>
        public int RegenCentiHp = 100;

        public int RegenIntervalTicks = 10 * TicksPerSecond;

        /// <summary>Food and water must both be above this for health to come back (D4).</summary>
        public int RegenAbovePermille = 500;

        /// <summary>Health lost every <see cref="BleedIntervalTicks"/> while bleeding (D5).</summary>
        public int BleedCentiHp = 100;

        public int BleedIntervalTicks = 2 * TicksPerSecond;

        /// <summary>A single hit from a player's weapon this hard (after armor) starts bleeding (D6).</summary>
        public int BleedStartCentiHp = 1000;

        /// <summary>The share of zombie hits that start bleeding (D6).</summary>
        public int ZombieBleedPermille = 330;

        /// <summary>
        /// Food and water run out this many times faster (<c>-survivalTimeScale N</c>, test runs only). 1 = as set.
        /// </summary>
        public int TimeScale = 1;

        /// <summary>The ADR's numbers.</summary>
        public static SurvivalSettings Default => new SurvivalSettings();

        /// <summary>A copy with food and water running out <paramref name="scale"/> times faster (1 to <see cref="MaxTimeScale"/>).</summary>
        public SurvivalSettings WithTimeScale(int scale)
        {
            var copy = (SurvivalSettings)MemberwiseClone();
            copy.TimeScale = scale < 1 ? 1 : scale > MaxTimeScale ? MaxTimeScale : scale;
            return copy;
        }
    }
}
