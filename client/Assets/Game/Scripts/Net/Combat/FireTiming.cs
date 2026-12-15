namespace Game.Net.Combat
{
    /// <summary>
    /// The integer fire-credit accumulator (ADR 005 W4). At 30 Hz whole-tick cooldowns only allow 1800/n RPM; instead every
    /// tick adds the weapon's RPM to a credit, a shot costs <see cref="CreditPerShot"/> (1800) and the remainder carries
    /// over, so 700 RPM is exactly 700 shots per 1800 ticks of held trigger, bit-identical everywhere. At most one shot
    /// per tick (RPM is capped at 1800). Order in a tick: the shot is checked first (credit &gt;= 1800), then
    /// <see cref="Advance"/>: a tick that had a full shot of credit but did not spend it (trigger up, waiting for a
    /// press, a burst cooldown, an empty magazine, sprinting) resets the credit to 1800, the rest value (the next shot is
    /// instant, nothing is banked, so no pause ever lets the following shots come faster than the rate); otherwise the
    /// credit grows by the rate, up to 1800 + RPM while the trigger is held or a burst runs (the remainder carries to the
    /// next shot), else up to 1800.
    /// </summary>
    public static class FireTiming
    {
        /// <summary>Credit one shot costs: ticks per minute, so an RPM of credit per tick is exact.</summary>
        public const int CreditPerShot = CombatUnits.TicksPerMinute;

        /// <summary>The highest rate: one shot every tick.</summary>
        public const int MaxRpm = CombatUnits.TicksPerMinute;

        public static bool CanShoot(ushort credit) => credit >= CreditPerShot;

        /// <summary>
        /// The credit after a tick's growth: + <paramref name="rate"/>, capped at 1800 + rate while
        /// <paramref name="held"/> (trigger held or a burst running, and the weapon ready), else at 1800.
        /// </summary>
        public static ushort Grow(ushort credit, int rate, bool held)
        {
            rate = rate < 0 ? 0 : rate > MaxRpm ? MaxRpm : rate;
            var cap = held ? CreditPerShot + rate : CreditPerShot;
            var next = credit + rate;
            return (ushort)(next > cap ? cap : next);
        }

        /// <summary>The credit after a tick: see the class summary. <paramref name="spent"/>: a shot or swing used credit this tick.</summary>
        public static ushort Advance(ushort credit, int rate, bool held, bool spent) =>
            !spent && credit >= CreditPerShot ? (ushort)CreditPerShot : Grow(credit, rate, held);

        /// <summary>
        /// The tick (from the first shot at tick 0) of the <paramref name="n"/>-th shot (0-based) with the trigger held at
        /// <paramref name="rate"/> RPM and nothing else in the way: ceil(1800 n / rate).
        /// </summary>
        public static int ShotTick(int n, int rate) =>
            n <= 0 || rate <= 0 ? 0 : (int)(((long)n * CreditPerShot + rate - 1) / rate);
    }
}
