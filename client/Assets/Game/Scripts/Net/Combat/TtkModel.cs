namespace Game.Net.Combat
{
    /// <summary>
    /// Shots and time to kill (ADR 005 W16, W20), for validation rules and the Weapon Creator's graphs. Times come from
    /// the real <see cref="WeaponSimulation"/> driven at its fastest (trigger held, a new press whenever the previous one
    /// was used), so they include the tick grid, the semi cap and burst cooldowns exactly as the game fires.
    /// The ADR's starter table uses the continuous formula <see cref="ContinuousMs"/> ((shots - 1) x 60 / RPM).
    /// </summary>
    public static class TtkModel
    {
        /// <summary>A value that cannot be reached (more shots than a magazine, no damage, unsupported mode).</summary>
        public const int Unreachable = -1;

        /// <summary>
        /// Damage of one shot (all pellets that hit, <paramref name="pelletHitPermille"/> of them for pellet weapons),
        /// centi-HP. A bullet weapon ignores the fraction.
        /// </summary>
        public static int ShotCentiHp(in WeaponSettings settings, HitboxRegion region, int distanceCm,
            int pelletHitPermille = 1000, int armorPermille = 0)
        {
            var perHit = DamageModel.HitCentiHp(settings, region, distanceCm, armorPermille);
            if (settings.PelletCount <= 1)
            {
                return perHit;
            }

            var pellets = (long)perHit * settings.PelletCount;
            return (int)CombatUnits.MulPermille(pellets, pelletHitPermille);
        }

        /// <summary>Shots to take <paramref name="healthCentiHp"/>; int.MaxValue when a shot does no damage.</summary>
        public static int ShotsToKill(in WeaponSettings settings, int healthCentiHp, HitboxRegion region, int distanceCm,
            int pelletHitPermille = 1000, int armorPermille = 0) =>
            DamageModel.HitsToKill(healthCentiHp, ShotCentiHp(settings, region, distanceCm, pelletHitPermille, armorPermille));

        /// <summary>
        /// Ticks from the first to the <paramref name="shots"/>-th shot (0 for one shot) in <paramref name="mode"/>, starting
        /// ready with a full magazine; <see cref="Unreachable"/> when the magazine holds fewer rounds (no reload counted) or
        /// the mode is not supported. Melee counts swing starts.
        /// </summary>
        public static int TicksForShots(in WeaponSettings settings, FireMode mode, int shots)
        {
            if (shots <= 0 || (!settings.IsMelee && (!settings.Supports(mode) || shots > settings.MagazineSize)))
            {
                return Unreachable;
            }

            var loadout = default(WeaponLoadout);
            loadout.Set(0, WeaponSlotLoadout.Of(settings, settings.MagazineSize, 0));
            var state = WeaponState.Spawn(WeaponSlot.Primary, settings, settings.MagazineSize);
            state.Mode = settings.IsMelee ? settings.DefaultFireMode : mode;
            var input = new WeaponInput { Trigger = true, RequestedSlot = 0, RequestedFireMode = state.Mode };
            var fired = 0;
            var first = -1;
            // Enough for any legal weapon: 255 shots at the slowest legal rate, plus cooldowns and swings.
            var limit = shots * (CombatUnits.TicksPerMinute + 3 * CombatUnits.MaxPhaseTicks) + 1;
            for (var tick = 0; tick < limit; tick++)
            {
                if (input.TriggerSeq == state.SeenTriggerSeq)
                {
                    input.TriggerSeq = WeaponInput.NextSeq(input.TriggerSeq); // a new press once the last one was used
                }

                var result = WeaponSimulation.Step(ref state, input, loadout, default);
                if (result.Fired || result.SwingStarted)
                {
                    if (first < 0)
                    {
                        first = tick;
                    }

                    if (++fired == shots)
                    {
                        return tick - first;
                    }
                }
            }

            return Unreachable;
        }

        /// <summary>
        /// Time to kill in milliseconds (from the first shot to the killing one) with every shot hitting
        /// <paramref name="region"/> at <paramref name="distanceCm"/>; <see cref="Unreachable"/> when it needs more than a
        /// magazine or the mode is not supported.
        /// </summary>
        public static int TtkMs(in WeaponSettings settings, FireMode mode, int healthCentiHp, HitboxRegion region,
            int distanceCm, int pelletHitPermille = 1000, int armorPermille = 0)
        {
            var shots = ShotsToKill(settings, healthCentiHp, region, distanceCm, pelletHitPermille, armorPermille);
            if (shots == int.MaxValue)
            {
                return Unreachable;
            }

            var ticks = TicksForShots(settings, mode, shots);
            return ticks < 0 ? Unreachable : CombatUnits.TicksToMs(ticks);
        }

        /// <summary>The continuous formula of the ADR's table: (shots - 1) x 60000 / RPM, milliseconds (rounded).</summary>
        public static int ContinuousMs(int shots, int rpm) =>
            shots <= 1 || rpm <= 0 ? 0 : (int)(((long)(shots - 1) * 60000L + rpm / 2) / rpm);

        /// <summary>
        /// The shortest <see cref="TtkMs"/> over the weapon's fire modes (what the TTK floor is checked against);
        /// <see cref="Unreachable"/> when no mode kills within a magazine.
        /// </summary>
        public static int MinTtkMs(in WeaponSettings settings, int healthCentiHp, HitboxRegion region, int distanceCm,
            int pelletHitPermille = 1000, int armorPermille = 0)
        {
            var best = Unreachable;
            for (var mode = FireMode.Semi; mode <= FireMode.Auto; mode++)
            {
                if (!settings.IsMelee && !settings.Supports(mode) || settings.IsMelee && mode != FireMode.Semi)
                {
                    continue;
                }

                var ms = TtkMs(settings, mode, healthCentiHp, region, distanceCm, pelletHitPermille, armorPermille);
                if (ms >= 0 && (best < 0 || ms < best))
                {
                    best = ms;
                }
            }

            return best;
        }
    }
}
