namespace Game.Net.Combat
{
    /// <summary>
    /// The sniper projectile's flight (ADR 005 W7, W8), integer: muzzle velocity along the aim, gravity straight down
    /// (<see cref="WeaponSettings.GravityPermille"/> of 9.81 m/s²) and an upward zeroing speed so the path crosses the
    /// line of sight again at <see cref="WeaponSettings.ZeroDistanceCm"/> (exact for a level aim; at other pitches the
    /// same world-up correction, which is what the drop curve shows). No drag. The server steps it one straight chord per
    /// tick (error at most g dt² / 8 = 1.4 mm at 30 Hz); the Weapon Creator's drop curve uses <see cref="RiseAtDistanceUm"/>.
    /// Positions are micrometres (cm x 10000) so a 1 s flight stays exact in 64 bits.
    /// </summary>
    public static class ProjectileModel
    {
        /// <summary>Standard gravity, cm/s².</summary>
        public const int StandardGravityCmPerS2 = 981;

        public const long MicrometresPerCm = 10000;

        public static int GravityCmPerS2(in WeaponSettings settings) =>
            (int)CombatUnits.MulPermille(StandardGravityCmPerS2, settings.GravityPermille);

        /// <summary>The upward speed that zeroes the shot at <see cref="WeaponSettings.ZeroDistanceCm"/>: g Z / (2 v), cm/s.</summary>
        public static int ZeroRiseCmPerS(in WeaponSettings settings)
        {
            var v = settings.MuzzleVelocityCmPerS;
            if (v <= 0 || settings.ZeroDistanceCm <= 0)
            {
                return 0;
            }

            var numerator = (long)GravityCmPerS2(settings) * settings.ZeroDistanceCm;
            return (int)((numerator + v) / (2L * v)); // rounded to the nearest
        }

        /// <summary>
        /// The bullet <paramref name="tick"/> ticks after the shot, relative to the eye: <paramref name="forwardUm"/> along
        /// the aim, <paramref name="riseUm"/> along world up (zeroing rise minus gravity drop), micrometres.
        /// </summary>
        public static void PositionAtTick(in WeaponSettings settings, int tick, out long forwardUm, out long riseUm)
        {
            long k = tick < 0 ? 0 : tick;
            long rate = CombatUnits.TickRate;
            forwardUm = settings.MuzzleVelocityCmPerS * k * MicrometresPerCm / rate;
            // rise = w t - g t² / 2 with t = k / 30: (2 w k 30 - g k²) / (2 · 900)
            var twiceRiseTimes900 = 2L * ZeroRiseCmPerS(settings) * k * rate - (long)GravityCmPerS2(settings) * k * k;
            riseUm = twiceRiseTimes900 * MicrometresPerCm / (2L * rate * rate);
        }

        /// <summary>
        /// Height of the path above the line of sight at <paramref name="distanceCm"/> along it, micrometres (0 at the eye
        /// and at the zero distance, negative beyond): w d / v - g d² / (2 v²).
        /// </summary>
        public static long RiseAtDistanceUm(in WeaponSettings settings, int distanceCm)
        {
            long v = settings.MuzzleVelocityCmPerS;
            if (v <= 0)
            {
                return 0;
            }

            long d = distanceCm < 0 ? 0 : distanceCm;
            var numerator = (2L * ZeroRiseCmPerS(settings) * d * v - (long)GravityCmPerS2(settings) * d * d) * MicrometresPerCm;
            return numerator / (2L * v * v);
        }

        /// <summary>Whole ticks the bullet needs to fly <paramref name="distanceCm"/> (rounded up); int.MaxValue without velocity.</summary>
        public static int TicksToReach(in WeaponSettings settings, int distanceCm)
        {
            var v = settings.MuzzleVelocityCmPerS;
            if (v <= 0)
            {
                return int.MaxValue;
            }

            var d = distanceCm < 0 ? 0L : distanceCm;
            return (int)((d * CombatUnits.TickRate + v - 1) / v);
        }
    }
}
