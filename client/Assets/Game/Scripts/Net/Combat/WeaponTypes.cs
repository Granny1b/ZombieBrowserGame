using System;

namespace Game.Net.Combat
{
    /// <summary>Weapon class (ADR 005, "WeaponDefinition fields"). Pump and bolt actions are <see cref="FireMode.Semi"/> with a low RPM.</summary>
    public enum WeaponClass : byte
    {
        Pistol = 0,
        Shotgun = 1,
        AssaultRifle = 2,
        Sniper = 3,
        Melee = 4,
    }

    /// <summary>
    /// Loadout slot (ADR 005 W3: <c>RequestedSlot</c> is 2 bits, absolute). Phase 4 keeps the names (primary, secondary,
    /// sidearm, melee).
    /// </summary>
    public enum WeaponSlot : byte
    {
        Primary = 0,
        Secondary = 1,
        Sidearm = 2,
        Melee = 3,
    }

    /// <summary>One fire mode (2 bits in the input and the reconciled state; 3 is reserved).</summary>
    public enum FireMode : byte
    {
        Semi = 0,
        Burst = 1,
        Auto = 2,
    }

    /// <summary>The fire modes a weapon supports (at most the three of <see cref="FireMode"/>).</summary>
    [Flags]
    public enum FireModeFlags : byte
    {
        None = 0,
        Semi = 1,
        Burst = 2,
        Auto = 4,
    }

    /// <summary>What the active weapon is doing (2 bits in the reconciled state).</summary>
    public enum WeaponPhase : byte
    {
        /// <summary>Can fire. <see cref="WeaponState.PhaseTicks"/> &gt; 0 here is the burst cooldown.</summary>
        Ready = 0,

        Reloading = 1,

        /// <summary>Holstering the active weapon, then equipping the requested one (<see cref="WeaponState.Stage"/>).</summary>
        Switching = 2,

        /// <summary>Melee swing: windup, active (the server sweeps), recovery (<see cref="WeaponState.Stage"/>).</summary>
        Swing = 3,
    }

    /// <summary>
    /// The kind of a shot (ADR 005 W7: one validation path with shot kinds; 2 bits in the slim <c>FireRequest</c>).
    /// Round 1 validates every kind as one hitscan ray; pellets, projectiles and melee sweeps are round 2.
    /// </summary>
    public enum ShotKind : byte
    {
        /// <summary>One hitscan ray.</summary>
        Bullet = 0,

        /// <summary>Several pellets in one rewind (shotguns).</summary>
        Pellets = 1,

        /// <summary>A lag-compensated projectile with drop (the sniper).</summary>
        Projectile = 2,

        /// <summary>A melee swing (its start; the server sweeps the active ticks).</summary>
        Melee = 3,

        /// <summary>
        /// Bleeding, hunger or thirst (ADR 023 S5): made by the server's survival feature, never sent by a client (the fire
        /// request's 2 bits cannot even carry it). No hit marker for anyone, no damage notice for the victim.
        /// </summary>
        Survival = 4,
    }

    /// <summary>Attachment slots of a weapon: data only in Phase 3 (no gameplay or visual effect; ADR 005).</summary>
    [Flags]
    public enum AttachmentSlotFlags : byte
    {
        None = 0,
        Optic = 1,
        Muzzle = 2,
        Grip = 4,
        Magazine = 8,
        Stock = 16,
    }

    /// <summary>
    /// Where pellet and cone randomness comes from (ADR 005 W6, a server setting in <c>CombatRulesDefinition</c>).
    /// </summary>
    public enum SpreadSeedMode : byte
    {
        /// <summary>
        /// Default: shotgun pellets follow the definition's authored pattern (shared, predictable) plus a small
        /// server-secret jitter; rifle and pistol cone samples use the per-match server secret.
        /// </summary>
        Hybrid = 0,

        /// <summary>Everything from a seed the client knows too (predicted tracers match; spread can be pre-compensated).</summary>
        Shared = 1,
    }

    /// <summary>Who sees a kill in the kill feed (ADR 005 W10).</summary>
    public enum KillFeedMode : byte
    {
        Global = 0,
        InvolvedOnly = 1,
        Off = 2,
    }

    /// <summary>Where a dead player respawns (ADR 005 W10).</summary>
    public enum RespawnRule : byte
    {
        /// <summary>The spawn point farthest from the killer.</summary>
        FarthestFromKiller = 0,

        /// <summary>A random spawn point.</summary>
        Random = 1,
    }

    /// <summary>One damage falloff key: flat before the first key and after the last, linear in between.</summary>
    [Serializable]
    public struct FalloffKey
    {
        /// <summary>Distance from the shot origin (travelled distance for projectiles), centimetres.</summary>
        public int DistanceCm;

        /// <summary>Damage multiplier at that distance, permille (0..1000].</summary>
        public int MultiplierPermille;

        public FalloffKey(int distanceCm, int multiplierPermille)
        {
            DistanceCm = distanceCm;
            MultiplierPermille = multiplierPermille;
        }
    }

    /// <summary>
    /// One kick of a recoil pattern (ADR 005 W5): how far the shot after this one is turned, millidegrees. Positive pitch
    /// turns the shot up (the input's pitch convention is positive down, see <see cref="RecoilModel.ApplyToLook"/>),
    /// positive yaw to the right.
    /// </summary>
    [Serializable]
    public struct RecoilKick
    {
        public int PitchMillideg;
        public int YawMillideg;

        public RecoilKick(int pitchMillideg, int yawMillideg)
        {
            PitchMillideg = pitchMillideg;
            YawMillideg = yawMillideg;
        }
    }

    /// <summary>
    /// One authored pellet direction inside the spread cone (ADR 005 W6), permille of the cone half-angle: x to the right,
    /// y up; inside the unit circle (x² + y² &lt;= 1000²).
    /// </summary>
    [Serializable]
    public struct PelletOffset
    {
        public int XPermille;
        public int YPermille;

        public PelletOffset(int xPermille, int yPermille)
        {
            XPermille = xPermille;
            YPermille = yPermille;
        }
    }

    /// <summary>Integer unit helpers shared by the weapon models (ADR 005 W14: integers in the asset, the DTO and the state).</summary>
    public static class CombatUnits
    {
        /// <summary>Server ticks per second (<see cref="NetworkTimings.ServerTickRate"/>).</summary>
        public const int TickRate = NetworkTimings.ServerTickRate;

        /// <summary>Ticks per minute: an RPM of this fires once per tick (the cap, ADR 005 W4).</summary>
        public const int TicksPerMinute = 60 * TickRate;

        /// <summary>The longest phase the reconciled state can carry (<c>phaseTicks</c> is a byte): 8.5 s.</summary>
        public const int MaxPhaseTicks = byte.MaxValue;

        /// <summary>Milliseconds to whole ticks, rounded to the nearest (half up): 2200 ms = 66 ticks, 250 ms = 8 ticks.</summary>
        public static int MsToTicks(int ms) => ms <= 0 ? 0 : (int)(((long)ms * TickRate + 500L) / 1000L);

        /// <summary>Ticks to milliseconds, rounded to the nearest.</summary>
        public static int TicksToMs(int ticks) => ticks <= 0 ? 0 : (int)(((long)ticks * 1000L + TickRate / 2) / TickRate);

        /// <summary>The largest millisecond value that still fits <see cref="MaxPhaseTicks"/> after <see cref="MsToTicks"/>.</summary>
        public static int MaxPhaseMs => (MaxPhaseTicks * 1000 + 499) / TickRate; // 8516 rounds to 255 ticks

        /// <summary><paramref name="value"/> x <paramref name="permille"/> / 1000, rounded half away from zero (exact integers on every platform).</summary>
        public static long MulPermille(long value, int permille)
        {
            var product = value * permille;
            return product >= 0 ? (product + 500L) / 1000L : -((-product + 500L) / 1000L);
        }

        /// <summary>Whether <paramref name="flags"/> contains <paramref name="mode"/>.</summary>
        public static bool Has(this FireModeFlags flags, FireMode mode) => (flags & ToFlag(mode)) != 0;

        public static FireModeFlags ToFlag(FireMode mode) => mode switch
        {
            FireMode.Semi => FireModeFlags.Semi,
            FireMode.Burst => FireModeFlags.Burst,
            FireMode.Auto => FireModeFlags.Auto,
            _ => FireModeFlags.None,
        };

        /// <summary>Number of modes set in <paramref name="flags"/>.</summary>
        public static int Count(FireModeFlags flags)
        {
            var count = 0;
            for (var bits = (int)flags; bits != 0; bits &= bits - 1)
            {
                count++;
            }

            return count;
        }
    }
}
