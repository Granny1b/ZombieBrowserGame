namespace Game.Net.Combat
{
    /// <summary>
    /// Spread cone and pellet directions (ADR 005 W6), integer only. The client always sends the un-spread aim; the
    /// server turns each pellet (or the single bullet) by an offset inside the cone. Cone half-angle = hip or ADS base +
    /// moving penalty x speed + bloom (per shot of the spray, capped), x the crouch factor when crouched.
    /// Seeds: <see cref="SharedSeed"/> is known to the client (predicted tracers match); <see cref="SecretSeed"/> mixes in
    /// a per-match server secret. In <see cref="SpreadSeedMode.Hybrid"/> (default) authored pellets are shared and their
    /// jitter and every random cone sample are secret; in <see cref="SpreadSeedMode.Shared"/> everything is shared.
    /// </summary>
    public static class SpreadModel
    {
        /// <summary>The cone half-angle, millidegrees.</summary>
        /// <param name="speedCmPerS">The shooter's horizontal speed.</param>
        public static int ConeMillideg(in WeaponSettings settings, int sprayIndex, bool aiming, bool crouched, int speedCmPerS)
        {
            long cone = aiming ? settings.SpreadAdsMillideg : settings.SpreadHipMillideg;
            if (speedCmPerS > 0)
            {
                cone += (long)settings.SpreadMovingMillidegPerMps * speedCmPerS / 100;
            }

            if (sprayIndex > 0 && settings.BloomPerShotMillideg > 0)
            {
                var bloom = (long)settings.BloomPerShotMillideg * sprayIndex;
                cone += bloom < settings.BloomMaxMillideg ? bloom : settings.BloomMaxMillideg;
            }

            if (crouched)
            {
                cone = CombatUnits.MulPermille(cone, settings.CrouchSpreadPermille);
            }

            return (int)(cone < 0 ? 0 : cone > int.MaxValue ? int.MaxValue : cone);
        }

        /// <summary>The seed the client can compute too: shooter and the shot's input tick.</summary>
        public static uint SharedSeed(int shooterId, uint inputTick) => Mix(Mix(0x9E3779B9u, (uint)shooterId), inputTick);

        /// <summary>The server's seed: as <see cref="SharedSeed"/> plus a per-match secret the client never sees.</summary>
        public static uint SecretSeed(uint matchSecret, int shooterId, uint inputTick) =>
            Mix(SharedSeed(shooterId, inputTick), matchSecret);

        /// <summary>
        /// The offset of pellet <paramref name="pellet"/> (0 for a bullet) inside a cone of
        /// <paramref name="coneMillideg"/>, millidegrees (pitch positive up, yaw positive right). With an authored pattern
        /// for every pellet: pattern x cone plus a jitter of <see cref="WeaponSettings.PelletJitterPermille"/> of the cone;
        /// otherwise a uniform sample of the disc.
        /// </summary>
        public static void PelletOffset(in WeaponSettings settings, int coneMillideg, int pellet, uint sharedSeed,
            uint secretSeed, SpreadSeedMode mode, out int pitchMillideg, out int yawMillideg)
        {
            var randomSeed = mode == SpreadSeedMode.Shared ? sharedSeed : secretSeed;
            var pattern = settings.PelletPattern;
            if (pattern != null && pattern.Length > 0 && pattern.Length == settings.PelletCount && pellet >= 0 &&
                pellet < pattern.Length)
            {
                SampleDisc(randomSeed, pellet, out var jx, out var jy);
                var x = CombatUnits.MulPermille(pattern[pellet].XPermille, coneMillideg) +
                        CombatUnits.MulPermille(CombatUnits.MulPermille(jx, coneMillideg), settings.PelletJitterPermille);
                var y = CombatUnits.MulPermille(pattern[pellet].YPermille, coneMillideg) +
                        CombatUnits.MulPermille(CombatUnits.MulPermille(jy, coneMillideg), settings.PelletJitterPermille);
                yawMillideg = (int)x;
                pitchMillideg = (int)y;
                return;
            }

            SampleDisc(randomSeed, pellet, out var sx, out var sy);
            yawMillideg = (int)CombatUnits.MulPermille(sx, coneMillideg);
            pitchMillideg = (int)CombatUnits.MulPermille(sy, coneMillideg);
        }

        /// <summary>
        /// A deterministic point uniformly distributed in the unit disc, permille (x² + y² &lt;= 1000²), from
        /// <paramref name="seed"/> and <paramref name="index"/> (rejection sampling with hashed candidates; the centre after
        /// 16 misses, probability about 1e-11).
        /// </summary>
        public static void SampleDisc(uint seed, int index, out int xPermille, out int yPermille)
        {
            var h = Mix(seed, (uint)index);
            for (var attempt = 0; attempt < 16; attempt++)
            {
                h = Mix(h, (uint)attempt + 0x85EBCA6Bu);
                var x = (int)(h % 2001u) - 1000;
                var y = (int)((h >> 11) % 2001u) - 1000;
                if (x * x + y * y <= 1000 * 1000)
                {
                    xPermille = x;
                    yPermille = y;
                    return;
                }
            }

            xPermille = 0;
            yPermille = 0;
        }

        /// <summary>A 32-bit integer mix (murmur3's finalizer over a combined value): same result on every platform.</summary>
        public static uint Mix(uint a, uint b)
        {
            unchecked
            {
                var h = a ^ (b * 0xCC9E2D51u);
                h = (h << 15) | (h >> 17);
                h *= 0x1B873593u;
                h ^= h >> 16;
                h *= 0x85EBCA6Bu;
                h ^= h >> 13;
                h *= 0xC2B2AE35u;
                h ^= h >> 16;
                return h;
            }
        }
    }
}
