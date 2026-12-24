using System;

namespace Game.Net.Combat
{
    /// <summary>
    /// The baked values of one weapon with its loaded ammo (ADR 005 W13): what <see cref="WeaponSimulation"/>, the
    /// damage/spread/recoil/projectile models and the server use. Plain integers (ticks, permille, millidegrees,
    /// centimetres, centi-HP), so every platform computes the same results. Made by <c>WeaponDefinition.Bake</c>
    /// (Game.Weapons) from the asset in milliseconds; the arrays are shared with the definition and must not be changed.
    /// </summary>
    public struct WeaponSettings
    {
        public WeaponClass Class;
        public WeaponSlot Slot;

        // ------------------------------------------------------------------ fire
        public FireModeFlags FireModes;
        public FireMode DefaultFireMode;

        /// <summary>Rounds per minute in Auto (and the swing rate of a melee weapon): credit added per tick (ADR 005 W4).</summary>
        public int Rpm;

        /// <summary>The Semi rate: <see cref="Rpm"/> capped at the combat rules' semi cap (anti-macro, ADR 005 W4).</summary>
        public int SemiRpm;

        /// <summary>Shots per Burst press (2..3: the state's 2-bit stage holds the shots left).</summary>
        public int BurstCount;

        public int BurstRpm;

        /// <summary>Ticks after the last shot of a burst before the next burst (the Ready phase's <see cref="WeaponState.PhaseTicks"/>).</summary>
        public int BurstCooldownTicks;

        // ------------------------------------------------------------------ damage
        /// <summary>Per bullet or pellet, centi-HP (100 HP = 10000), before falloff, region, ammo and armor.</summary>
        public int DamageCentiHp;

        /// <summary>Pellets per shot (1 = a bullet), after the ammo's override.</summary>
        public int PelletCount;

        public int HeadPermille;

        /// <summary>The combat rules' "a headshot always kills" (any weapon, any distance within its range).</summary>
        public bool HeadshotsKill;

        public int TorsoPermille;
        public int LegsPermille;

        /// <summary>Falloff keys sorted by distance (empty = no falloff).</summary>
        public FalloffKey[] Falloff;

        /// <summary>Armor penetration after the ammo's multiplier, permille (armor is 0 in Phase 3).</summary>
        public int ArmorPenetrationPermille;

        /// <summary>Hits further than this do nothing, centimetres.</summary>
        public int MaxRangeCm;

        /// <summary>Within this the weapon must kill within one magazine (a validation rule), centimetres.</summary>
        public int EffectiveRangeCm;

        /// <summary>The ammo's damage multiplier, permille.</summary>
        public int AmmoDamagePermille;

        // ------------------------------------------------------------------ magazine and reload
        /// <summary>Rounds per magazine (0 for melee; at most 255, a byte in the state).</summary>
        public int MagazineSize;

        public int ReloadTacticalTicks;
        public int ReloadEmptyTicks;

        /// <summary>Shotgun-style reload: start, then one round per step, then end (interruptible by a Trigger press).</summary>
        public bool PerShellReload;

        public int ReloadStartTicks;
        public int ReloadPerRoundTicks;
        public int ReloadEndTicks;

        public int EquipTicks;
        public int HolsterTicks;

        // ------------------------------------------------------------------ spread (SpreadModel)
        public int SpreadHipMillideg;
        public int SpreadAdsMillideg;
        public int SpreadMovingMillidegPerMps;
        public int CrouchSpreadPermille;
        public int BloomPerShotMillideg;
        public int BloomMaxMillideg;

        /// <summary>Authored pellet directions (used when its length equals <see cref="PelletCount"/>).</summary>
        public PelletOffset[] PelletPattern;

        /// <summary>Random jitter added to each authored pellet, permille of the cone.</summary>
        public int PelletJitterPermille;

        // ------------------------------------------------------------------ recoil (RecoilModel)
        public RecoilKick[] RecoilPattern;

        /// <summary>Past the end of the pattern, kicks repeat from this index.</summary>
        public int RecoilLoopStart;

        /// <summary>Spray-index units recovered per second while the trigger is up (sub-tick remainder in the state).</summary>
        public int RecoveryPerSecond;

        public int AdsRecoilPermille;

        // ------------------------------------------------------------------ projectile (ProjectileModel)
        public bool Projectile;

        /// <summary>After the ammo's velocity multiplier, cm/s.</summary>
        public int MuzzleVelocityCmPerS;

        /// <summary>Gravity as permille of 9.81 m/s².</summary>
        public int GravityPermille;

        public int ZeroDistanceCm;
        public int MaxFlightTicks;

        // ------------------------------------------------------------------ melee
        public int WindupTicks;
        public int ActiveTicks;
        public int RecoveryTicks;
        public int ReachCm;
        public int SweepRadiusCm;

        // ------------------------------------------------------------------ world
        /// <summary>Stored for Phase 6 (zombies hear shots); unused in Phase 3.</summary>
        public int NoiseRadiusCm;

        /// <summary>A fitted part hides the muzzle flash and makes the shot sound quiet (ADR 034).</summary>
        public bool Silenced;

        public bool IsMelee => Class == WeaponClass.Melee;

        public bool Supports(FireMode mode) => FireModes.Has(mode);

        /// <summary>The kind of shot this weapon fires (ADR 005 W7).</summary>
        public ShotKind ShotKind => IsMelee ? ShotKind.Melee : Projectile ? ShotKind.Projectile
            : PelletCount > 1 ? ShotKind.Pellets : ShotKind.Bullet;

        /// <summary>
        /// The next fire mode after <paramref name="current"/> in the order Semi, Burst, Auto (wrapping) that this weapon
        /// supports; <paramref name="current"/> itself when it is the only one (the fire-mode key, ADR 005 W25).
        /// </summary>
        public FireMode NextFireMode(FireMode current)
        {
            for (var i = 1; i <= 3; i++)
            {
                var mode = (FireMode)(((int)current + i) % 3);
                if (Supports(mode))
                {
                    return mode;
                }
            }

            return Supports(current) ? current : DefaultFireMode;
        }

        /// <summary>Credit added per tick in <paramref name="mode"/> (RPM; Burst at <see cref="BurstRpm"/>, Semi capped).</summary>
        public int RateFor(FireMode mode) =>
            IsMelee ? Rpm : mode == FireMode.Burst ? BurstRpm : mode == FireMode.Semi ? SemiRpm : Rpm;

        /// <summary>
        /// <paramref name="requested"/> when supported, else the default mode (the input's mode is absolute: a weapon
        /// without it keeps its own).
        /// </summary>
        public FireMode ModeOrDefault(FireMode requested) => Supports(requested) ? requested : DefaultFireMode;

        /// <summary>A carbine-like rifle with Semi, Burst and Auto (tests and tools; not the starter asset).</summary>
        public static WeaponSettings TestRifle => new WeaponSettings
        {
            Class = WeaponClass.AssaultRifle,
            Slot = WeaponSlot.Primary,
            FireModes = FireModeFlags.Semi | FireModeFlags.Burst | FireModeFlags.Auto,
            DefaultFireMode = FireMode.Auto,
            Rpm = 700,
            SemiRpm = 600,
            BurstCount = 3,
            BurstRpm = 900,
            BurstCooldownTicks = 8,
            DamageCentiHp = 1900,
            PelletCount = 1,
            HeadPermille = 2000,
            TorsoPermille = 1000,
            LegsPermille = 700,
            Falloff = new[] { new FalloffKey(3000, 1000), new FalloffKey(10000, 700) },
            MaxRangeCm = 30000,
            EffectiveRangeCm = 6000,
            AmmoDamagePermille = 1000,
            MagazineSize = 30,
            ReloadTacticalTicks = 66,
            ReloadEmptyTicks = 84,
            EquipTicks = 24,
            HolsterTicks = 18,
            SpreadHipMillideg = 3000,
            SpreadAdsMillideg = 250,
            SpreadMovingMillidegPerMps = 556,
            CrouchSpreadPermille = 800,
            BloomPerShotMillideg = 150,
            BloomMaxMillideg = 1500,
            PelletPattern = Array.Empty<PelletOffset>(),
            RecoilPattern = new[] { new RecoilKick(450, 0), new RecoilKick(450, 100), new RecoilKick(300, -150) },
            RecoilLoopStart = 1,
            RecoveryPerSecond = 15,
            AdsRecoilPermille = 700,
            NoiseRadiusCm = 11000,
        };
    }
}
