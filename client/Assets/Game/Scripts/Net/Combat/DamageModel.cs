namespace Game.Net.Combat
{
    /// <summary>
    /// Damage of one hit (ADR 005 W9), integer centi-HP: base x falloff(distance) x region x ammo x
    /// (1 - armor x (1 - penetration)). Each factor is applied in that order and rounded to the nearest centi-HP, so the
    /// server, the Weapon Creator's graphs and the tests get the same numbers. Armor is 0 in Phase 3 (placeholder tiers
    /// only feed the TTK graph).
    /// </summary>
    public static class DamageModel
    {
        /// <summary>What a head hit deals when <see cref="WeaponSettings.HeadshotsKill"/>: more than any health (16 bits on the wire).</summary>
        public const int LethalCentiHp = ushort.MaxValue;

        /// <summary>
        /// Piecewise-linear falloff, permille: flat before the first key and after the last, linear in between; 1000
        /// without keys.
        /// </summary>
        public static int FalloffPermille(FalloffKey[] keys, int distanceCm)
        {
            if (keys == null || keys.Length == 0)
            {
                return 1000;
            }

            if (distanceCm <= keys[0].DistanceCm)
            {
                return keys[0].MultiplierPermille;
            }

            for (var i = 1; i < keys.Length; i++)
            {
                var b = keys[i];
                if (distanceCm > b.DistanceCm)
                {
                    continue;
                }

                var a = keys[i - 1];
                var span = (long)b.DistanceCm - a.DistanceCm;
                if (span <= 0)
                {
                    return b.MultiplierPermille;
                }

                var along = (long)distanceCm - a.DistanceCm;
                var delta = (long)(b.MultiplierPermille - a.MultiplierPermille) * along;
                // Rounded to the nearest permille (half away from zero).
                var step = delta >= 0 ? (delta + span / 2) / span : -((-delta + span / 2) / span);
                return (int)(a.MultiplierPermille + step);
            }

            return keys[keys.Length - 1].MultiplierPermille;
        }

        /// <summary>The weapon's multiplier for <paramref name="region"/>, permille (0 for <see cref="HitboxRegion.None"/>).</summary>
        public static int RegionPermille(in WeaponSettings settings, HitboxRegion region) => region switch
        {
            HitboxRegion.Head => settings.HeadPermille,
            HitboxRegion.Torso => settings.TorsoPermille,
            HitboxRegion.Legs => settings.LegsPermille,
            _ => 0,
        };

        /// <summary>
        /// Damage of one bullet or pellet that hit <paramref name="region"/> at <paramref name="distanceCm"/>, centi-HP.
        /// </summary>
        /// <param name="armorPermille">Damage the armor absorbs, permille (0 in Phase 3).</param>
        public static int HitCentiHp(in WeaponSettings settings, HitboxRegion region, int distanceCm, int armorPermille = 0)
        {
            long damage = settings.DamageCentiHp;
            damage = CombatUnits.MulPermille(damage, FalloffPermille(settings.Falloff, distanceCm));
            damage = CombatUnits.MulPermille(damage, RegionPermille(settings, region));
            damage = CombatUnits.MulPermille(damage, settings.AmmoDamagePermille);
            if (armorPermille > 0)
            {
                damage = CombatUnits.MulPermille(damage, ArmorFactorPermille(armorPermille, settings.ArmorPenetrationPermille));
            }

            if (settings.HeadshotsKill && region == HitboxRegion.Head && damage > 0 && damage < LethalCentiHp)
            {
                damage = LethalCentiHp;
            }

            return (int)(damage < 0 ? 0 : damage > int.MaxValue ? int.MaxValue : damage);
        }

        /// <summary>1 - armor x (1 - penetration), permille.</summary>
        public static int ArmorFactorPermille(int armorPermille, int penetrationPermille)
        {
            armorPermille = armorPermille < 0 ? 0 : armorPermille > 1000 ? 1000 : armorPermille;
            penetrationPermille = penetrationPermille < 0 ? 0 : penetrationPermille > 1000 ? 1000 : penetrationPermille;
            return 1000 - (int)CombatUnits.MulPermille(armorPermille, 1000 - penetrationPermille);
        }

        /// <summary>Hits of <paramref name="damageCentiHp"/> each needed to take <paramref name="healthCentiHp"/>; int.MaxValue for no damage.</summary>
        public static int HitsToKill(int healthCentiHp, int damageCentiHp) =>
            damageCentiHp <= 0 ? int.MaxValue : healthCentiHp <= 0 ? 1 : (healthCentiHp + damageCentiHp - 1) / damageCentiHp;
    }
}
