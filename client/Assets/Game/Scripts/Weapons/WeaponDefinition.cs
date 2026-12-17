using System;
using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Weapons
{
    /// <summary>
    /// One weapon (ADR 005 "WeaponDefinition fields", W14, W16). Integer units in the asset (ms, permille, millidegrees,
    /// cm, cm/s, centi-HP, RPM) so values round-trip exactly through the DTO and JSON; the Weapon Creator (round 3) shows
    /// friendly units. Baked into <see cref="WeaponSettings"/> (milliseconds to ticks, rules and ammo applied), which the
    /// owner and the server simulate (<see cref="WeaponSimulation"/>). Shared content: its gameplay values are hashed into
    /// the weapon content hash (<see cref="WeaponCatalog.ComputeHash"/>, in the <c>[Defs]</c> line); presentation ids are
    /// not. <see cref="Validate"/> holds the design rules and the wire-format limits (the codec cannot carry more).
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Weapons/Weapon", fileName = "weapon.new")]
    public sealed class WeaponDefinition : ScriptableObject
    {
        public const string IdPrefix = "weapon.";

        /// <summary>Most pellets per shot (a pellet is a ray on the server; 9 for the pump shotgun).</summary>
        public const int MaxPellets = 16;

        /// <summary>Most shots of a burst: <c>burstLeft</c> is 2 bits in the reconciled state.</summary>
        public const int MaxBurstCount = 3;

        /// <summary>Most rounds in a magazine: the reconciled magazine is a byte.</summary>
        public const int MaxMagazine = byte.MaxValue;

        /// <summary>Longest projectile flight, milliseconds (the server keeps projectiles at most 1 s).</summary>
        public const int MaxFlightMsLimit = 1000;

        /// <summary>The distance the TTK floor is checked at (ADR 005 W16), centimetres.</summary>
        public const int TtkFloorDistanceCm = 1000;

        // ------------------------------------------------------------------ identity

        [Header("Identity")]
        [Tooltip("Item id (weapon.*), stable forever: inventories, kill events and the API refer to it.")]
        public string Id = "weapon.new";

        public string DisplayName = "New weapon";
        public WeaponClass Class = WeaponClass.AssaultRifle;
        public WeaponSlot Slot = WeaponSlot.Primary;

        // ------------------------------------------------------------------ fire

        [Header("Fire")]
        [Tooltip("Fire modes the weapon has. Pump and bolt actions are Semi with a low RPM. Melee: Semi (one swing per press).")]
        public FireModeFlags FireModes = FireModeFlags.Semi | FireModeFlags.Auto;

        public FireMode DefaultFireMode = FireMode.Auto;

        [Tooltip("Rounds per minute (melee: swings per minute), at most 1800 (one per tick). Semi fire is capped by the combat rules.")]
        public int Rpm = 600;

        [Tooltip("Shots per burst (2..3) when Burst is a fire mode.")]
        public int BurstCount = 3;

        [Tooltip("Rate inside a burst, rounds per minute.")]
        public int BurstRpm = 900;

        [Tooltip("Pause after a burst before the next press fires, milliseconds.")]
        public int BurstCooldownMs = 250;

        // ------------------------------------------------------------------ damage

        [Header("Damage")]
        [Tooltip("Damage per bullet or pellet, centi-HP (25 HP = 2500).")]
        public int DamageCentiHp = 2000;

        [Tooltip("Pellets per shot (1 for bullets).")]
        public int PelletCount = 1;

        [Tooltip("Head multiplier, permille (2000 = x2).")]
        public int HeadMultiplierPermille = 2000;

        [Tooltip("Torso multiplier override, permille; 0 = the combat rules' default.")]
        public int TorsoOverridePermille;

        [Tooltip("Legs multiplier override, permille; 0 = the combat rules' default.")]
        public int LegsOverridePermille;

        [Tooltip("Damage falloff keys (distance cm, multiplier permille), sorted by distance: flat before the first and " +
                 "after the last key, linear in between.")]
        public FalloffKey[] Falloff = { new FalloffKey(3000, 1000), new FalloffKey(10000, 700) };

        [Tooltip("Armor penetration, permille (Phase 4 armor; graphed against placeholder tiers).")]
        public int ArmorPenetrationPermille = 300;

        [Tooltip("Longest shot, centimetres.")]
        public int MaxRangeCm = 30000;

        [Tooltip("The range the weapon is balanced for, centimetres: shots-to-kill must fit the magazine up to here.")]
        public int EffectiveRangeCm = 6000;

        [Tooltip("Allow a one-shot headshot for a non-sniper (validation otherwise rejects it).")]
        public bool AllowOneShotHeadshot;

        // ------------------------------------------------------------------ ammo and reload

        [Header("Ammo and reload")]
        [Tooltip("The ammo item it loads (ammo.*); empty for melee.")]
        public string AmmoId = "ammo.556";

        [Tooltip("Other ammo ids it accepts (Phase 4 inventory; data only now).")]
        public string[] CompatibleAmmoIds = Array.Empty<string>();

        [Tooltip("Rounds per magazine (at most 255; 0 for melee).")]
        public int MagazineSize = 30;

        public int ReloadTacticalMs = 2200;
        public int ReloadEmptyMs = 2800;

        [Tooltip("Load one round at a time (start, per round, end), interruptible by the trigger.")]
        public bool PerShellReload;

        public int ReloadStartMs = 400;
        public int ReloadPerRoundMs = 550;
        public int ReloadEndMs = 500;
        public int EquipMs = 800;
        public int HolsterMs = 600;

        // ------------------------------------------------------------------ spread

        [Header("Spread")]
        [Tooltip("Cone half-angle from the hip, millidegrees.")]
        public int SpreadHipMillideg = 3000;

        [Tooltip("Cone half-angle while aiming, millidegrees.")]
        public int SpreadAdsMillideg = 250;

        [Tooltip("Added per m/s of horizontal speed, millidegrees.")]
        public int SpreadMovingMillidegPerMps = 556;

        [Tooltip("Cone multiplier while crouched, permille.")]
        public int CrouchSpreadPermille = 800;

        public int BloomPerShotMillideg = 150;
        public int BloomMaxMillideg = 1500;

        [Tooltip("Authored pellet directions (permille of the cone; one per pellet) or empty for random pellets.")]
        public PelletOffset[] PelletPattern = Array.Empty<PelletOffset>();

        [Tooltip("Random jitter around each authored pellet, permille of the cone (server secret in Hybrid mode).")]
        public int PelletJitterPermille;

        // ------------------------------------------------------------------ recoil

        [Header("Recoil")]
        [Tooltip("Enforced recoil: kick i turns shot i + 1 (millidegrees, pitch up, yaw right).")]
        public RecoilKick[] RecoilPattern = { new RecoilKick(450, 0) };

        [Tooltip("Past the end the pattern repeats from this kick.")]
        public int RecoilLoopStart;

        [Tooltip("Spray-index units recovered per second with the trigger up.")]
        public int RecoveryPerSecond = 15;

        [Tooltip("Recoil while aiming, permille.")]
        public int AdsRecoilPermille = 700;

        // ------------------------------------------------------------------ projectile

        [Header("Projectile")]
        [Tooltip("A simulated bullet (velocity and drop) instead of hitscan.")]
        public bool Projectile;

        public int MuzzleVelocityCmPerS = 45000;

        [Tooltip("Gravity, permille of 9.81 m/s².")]
        public int GravityPermille = 1000;

        [Tooltip("The path crosses the line of sight again at this distance, centimetres.")]
        public int ZeroDistanceCm = 5000;

        [Tooltip("Longest flight, milliseconds (at most 1000).")]
        public int MaxFlightMs = 1000;

        // ------------------------------------------------------------------ melee

        [Header("Melee")]
        public int WindupMs = 250;
        public int ActiveMs = 150;
        public int RecoveryMs = 350;
        public int ReachCm = 200;
        public int SweepRadiusCm = 30;

        // ------------------------------------------------------------------ world

        [Header("World")]
        [Tooltip("How far the shot is heard, centimetres (stored now, used by zombies in Phase 6).")]
        public int NoiseRadiusCm = 11000;

        [Tooltip("Attachment slots (data only in Phase 3).")]
        public AttachmentSlotFlags AttachmentSlots;

        // ------------------------------------------------------------------ presentation (not hashed)

        [Header("Presentation (not hashed)")]
        public string ModelId = string.Empty;

        public string IconId = string.Empty;
        public string FireSoundId = string.Empty;
        public string DryFireSoundId = string.Empty;
        public string ReloadSoundId = string.Empty;
        public string MuzzleFlashFxId = string.Empty;
        public string TracerFxId = string.Empty;
        public string ImpactFxId = string.Empty;

        public bool IsMelee => Class == WeaponClass.Melee;

        // ------------------------------------------------------------------ bake

        /// <summary>
        /// The simulation's values: milliseconds to ticks, the semi cap and default region multipliers from
        /// <paramref name="rules"/>, and the multipliers of <paramref name="ammo"/> (null = none).
        /// </summary>
        public WeaponSettings Bake(in CombatRulesSettings rules, AmmoDefinition ammo)
        {
            var melee = IsMelee;
            var pellets = BakedPelletCount(ammo);
            var semiCap = rules.SemiRpmCap > 0 ? rules.SemiRpmCap : FireTiming.MaxRpm;
            return new WeaponSettings
            {
                Class = Class,
                Slot = Slot,
                FireModes = melee ? FireModeFlags.Semi : FireModes,
                DefaultFireMode = melee ? FireMode.Semi : DefaultFireMode,
                Rpm = Clamp(Rpm, 1, FireTiming.MaxRpm),
                SemiRpm = Clamp(Math.Min(Rpm, semiCap), 1, FireTiming.MaxRpm),
                BurstCount = Clamp(BurstCount, 1, MaxBurstCount),
                BurstRpm = Clamp(BurstRpm, 1, FireTiming.MaxRpm),
                BurstCooldownTicks = Ticks(BurstCooldownMs),
                DamageCentiHp = DamageCentiHp,
                PelletCount = Clamp(pellets, 1, MaxPellets),
                HeadPermille = HeadMultiplierPermille,
                HeadshotsKill = rules.HeadshotsKill,
                TorsoPermille = TorsoOverridePermille > 0 ? TorsoOverridePermille : rules.TorsoPermille,
                LegsPermille = LegsOverridePermille > 0 ? LegsOverridePermille : rules.LegsPermille,
                Falloff = Falloff != null ? (FalloffKey[])Falloff.Clone() : Array.Empty<FalloffKey>(),
                ArmorPenetrationPermille = Clamp((int)CombatUnits.MulPermille(ArmorPenetrationPermille,
                    ammo != null ? ammo.PenetrationPermille : 1000), 0, 1000),
                MaxRangeCm = MaxRangeCm,
                EffectiveRangeCm = EffectiveRangeCm,
                AmmoDamagePermille = ammo != null ? ammo.DamagePermille : 1000,
                MagazineSize = melee ? 0 : Clamp(MagazineSize, 0, MaxMagazine),
                ReloadTacticalTicks = Ticks(ReloadTacticalMs),
                ReloadEmptyTicks = Ticks(ReloadEmptyMs),
                PerShellReload = PerShellReload,
                ReloadStartTicks = Ticks(ReloadStartMs),
                ReloadPerRoundTicks = Ticks(ReloadPerRoundMs),
                ReloadEndTicks = Ticks(ReloadEndMs),
                EquipTicks = Ticks(EquipMs),
                HolsterTicks = Ticks(HolsterMs),
                SpreadHipMillideg = SpreadHipMillideg,
                SpreadAdsMillideg = SpreadAdsMillideg,
                SpreadMovingMillidegPerMps = SpreadMovingMillidegPerMps,
                CrouchSpreadPermille = CrouchSpreadPermille,
                BloomPerShotMillideg = BloomPerShotMillideg,
                BloomMaxMillideg = BloomMaxMillideg,
                PelletPattern = PelletPattern != null ? (PelletOffset[])PelletPattern.Clone() : Array.Empty<PelletOffset>(),
                PelletJitterPermille = PelletJitterPermille,
                RecoilPattern = RecoilPattern != null ? (RecoilKick[])RecoilPattern.Clone() : Array.Empty<RecoilKick>(),
                RecoilLoopStart = RecoilLoopStart,
                RecoveryPerSecond = RecoveryPerSecond,
                AdsRecoilPermille = AdsRecoilPermille,
                Projectile = Projectile,
                MuzzleVelocityCmPerS = Projectile
                    ? (int)CombatUnits.MulPermille(MuzzleVelocityCmPerS, ammo != null ? ammo.VelocityPermille : 1000)
                    : 0,
                GravityPermille = GravityPermille,
                ZeroDistanceCm = ZeroDistanceCm,
                MaxFlightTicks = Ticks(MaxFlightMs),
                WindupTicks = Ticks(WindupMs),
                ActiveTicks = Ticks(ActiveMs),
                RecoveryTicks = Ticks(RecoveryMs),
                ReachCm = ReachCm,
                SweepRadiusCm = SweepRadiusCm,
                NoiseRadiusCm = NoiseRadiusCm,
            };
        }

        private static int Ticks(int ms) => Clamp(CombatUnits.MsToTicks(ms), 0, CombatUnits.MaxPhaseTicks);

        private static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;

        // ------------------------------------------------------------------ validation

        /// <summary>
        /// Every problem with this weapon (empty when fine): ranges, the wire-format limits, and the ADR 005 W16 design
        /// rules (TTK floor, shots-to-kill within the magazine up to the effective range, one-shot headshots) checked
        /// with the game's own models against <paramref name="rules"/> and <paramref name="ammo"/>.
        /// </summary>
        public List<string> Validate(in CombatRulesSettings rules, AmmoDefinition ammo)
        {
            var p = new List<string>();
            var melee = IsMelee;
            if (!IsItemId(Id, IdPrefix))
            {
                p.Add($"Id '{Id}' must start with '{IdPrefix}' and use lower-case letters, digits, '_' and '.' only.");
            }

            if (string.IsNullOrWhiteSpace(DisplayName))
            {
                p.Add("Display name is empty.");
            }

            if (melee != (Slot == WeaponSlot.Melee))
            {
                p.Add(melee ? "A melee weapon belongs in the Melee slot." : "Only melee weapons go in the Melee slot.");
            }

            // Fire.
            if (melee)
            {
                if (FireModes != FireModeFlags.Semi || DefaultFireMode != FireMode.Semi)
                {
                    p.Add("Melee: fire modes must be Semi only (one swing per press).");
                }
            }
            else
            {
                if (FireModes == FireModeFlags.None || (FireModes & ~(FireModeFlags.Semi | FireModeFlags.Burst | FireModeFlags.Auto)) != 0)
                {
                    p.Add("Fire modes: at least one of Semi, Burst, Auto, and nothing else.");
                }

                if (!FireModes.Has(DefaultFireMode))
                {
                    p.Add($"Default fire mode {DefaultFireMode} is not one of the weapon's fire modes.");
                }
            }

            Range(p, "RPM", Rpm, 1, FireTiming.MaxRpm);
            if (!melee && FireModes == FireModeFlags.Semi && Rpm > rules.SemiRpmCap)
            {
                p.Add($"RPM {Rpm} of a semi-only weapon is above the semi cap {rules.SemiRpmCap} (it would fire at {rules.SemiRpmCap}).");
            }

            if (!melee && FireModes.Has(FireMode.Burst))
            {
                Range(p, "Burst count", BurstCount, 2, MaxBurstCount);
                Range(p, "Burst RPM", BurstRpm, 1, FireTiming.MaxRpm);
                Range(p, "Burst cooldown (ms)", BurstCooldownMs, 0, CombatUnits.MaxPhaseMs);
            }

            // Damage.
            Range(p, "Damage (centi-HP)", DamageCentiHp, 1, 1000000);
            Range(p, "Pellet count", PelletCount, 1, MaxPellets);
            Range(p, "Head multiplier (permille)", HeadMultiplierPermille, 1, 10000);
            Range(p, "Torso override (permille, 0 = default)", TorsoOverridePermille, 0, 10000);
            Range(p, "Legs override (permille, 0 = default)", LegsOverridePermille, 0, 10000);
            p.AddRange(FalloffProblems("Falloff", Falloff, allowZero: false));
            Range(p, "Armor penetration (permille)", ArmorPenetrationPermille, 0, 1000);
            Range(p, "Max range (cm)", MaxRangeCm, 1, 100000);
            Range(p, "Effective range (cm)", EffectiveRangeCm, 1, Math.Max(1, MaxRangeCm));

            // Ammo and timings (wire limits: phase durations are one byte of ticks).
            if (melee)
            {
                if (!string.IsNullOrEmpty(AmmoId) || MagazineSize != 0)
                {
                    p.Add("Melee: no ammo id and a magazine of 0.");
                }

                Range(p, "Windup (ms)", WindupMs, 0, CombatUnits.MaxPhaseMs);
                Range(p, "Active (ms)", ActiveMs, CombatUnits.TicksToMs(1), CombatUnits.MaxPhaseMs);
                Range(p, "Recovery (ms)", RecoveryMs, 0, CombatUnits.MaxPhaseMs);
                Range(p, "Reach (cm)", ReachCm, 1, 1000);
                Range(p, "Sweep radius (cm)", SweepRadiusCm, 0, 200);
            }
            else
            {
                if (!IsItemId(AmmoId, AmmoDefinition.IdPrefix))
                {
                    p.Add($"Ammo id '{AmmoId}' must be an ammo.* id.");
                }
                else if (ammo == null || ammo.Id != AmmoId)
                {
                    p.Add($"Ammo '{AmmoId}' is not in the catalog.");
                }

                Range(p, "Magazine", MagazineSize, 1, MaxMagazine);
                if (PerShellReload)
                {
                    Range(p, "Reload start (ms)", ReloadStartMs, 0, CombatUnits.MaxPhaseMs);
                    Range(p, "Reload per round (ms)", ReloadPerRoundMs, 0, CombatUnits.MaxPhaseMs);
                    Range(p, "Reload end (ms)", ReloadEndMs, 0, CombatUnits.MaxPhaseMs);
                }
                else
                {
                    Range(p, "Tactical reload (ms)", ReloadTacticalMs, 0, CombatUnits.MaxPhaseMs);
                    Range(p, "Empty reload (ms)", ReloadEmptyMs, 0, CombatUnits.MaxPhaseMs);
                }
            }

            if (CompatibleAmmoIds != null)
            {
                foreach (var id in CompatibleAmmoIds)
                {
                    if (!IsItemId(id, AmmoDefinition.IdPrefix))
                    {
                        p.Add($"Compatible ammo id '{id}' must be an ammo.* id.");
                    }
                }
            }

            Range(p, "Equip (ms)", EquipMs, 0, CombatUnits.MaxPhaseMs);
            Range(p, "Holster (ms)", HolsterMs, 0, CombatUnits.MaxPhaseMs);

            // Spread and recoil.
            Range(p, "Hip spread (millideg)", SpreadHipMillideg, 0, 45000);
            Range(p, "ADS spread (millideg)", SpreadAdsMillideg, 0, 45000);
            Range(p, "Moving spread (millideg per m/s)", SpreadMovingMillidegPerMps, 0, 45000);
            Range(p, "Crouch spread (permille)", CrouchSpreadPermille, 0, 2000);
            Range(p, "Bloom per shot (millideg)", BloomPerShotMillideg, 0, 45000);
            Range(p, "Bloom max (millideg)", BloomMaxMillideg, 0, 45000);
            Range(p, "Pellet jitter (permille)", PelletJitterPermille, 0, 1000);
            var pattern = PelletPattern ?? Array.Empty<PelletOffset>();
            var pellets = BakedPelletCount(ammo);
            if (pattern.Length > 0 && pattern.Length != pellets)
            {
                // Against the baked count (an ammo's override included): SpreadModel uses the pattern only when its
                // length equals the baked count and otherwise falls back to random pellets without a word.
                p.Add(pellets != PelletCount
                    ? $"Pellet pattern has {pattern.Length} entries, but ammo '{AmmoId}' fires {pellets} pellets (its pellet " +
                      "count override); one entry per pellet, or empty for random pellets."
                    : $"Pellet pattern has {pattern.Length} entries for {PelletCount} pellets (one per pellet, or empty for random pellets).");
            }

            for (var i = 0; i < pattern.Length; i++)
            {
                var o = pattern[i];
                if ((long)o.XPermille * o.XPermille + (long)o.YPermille * o.YPermille > 1000L * 1000L)
                {
                    p.Add($"Pellet {i} ({o.XPermille}, {o.YPermille}) lies outside the cone (x² + y² must be at most 1000²).");
                }
            }

            var kicks = RecoilPattern ?? Array.Empty<RecoilKick>();
            if (kicks.Length > 0 && (RecoilLoopStart < 0 || RecoilLoopStart >= kicks.Length))
            {
                p.Add($"Recoil loop start {RecoilLoopStart} must index the pattern (0..{kicks.Length - 1}).");
            }

            foreach (var kick in kicks)
            {
                if (Math.Abs(kick.PitchMillideg) > 20000 || Math.Abs(kick.YawMillideg) > 20000)
                {
                    p.Add($"Recoil kick ({kick.PitchMillideg}, {kick.YawMillideg}) millideg is larger than 20 degrees.");
                    break;
                }
            }

            // A gun needs recovery: it is the only thing that brings the spray index back to 0 outside a switch, and a
            // spray index above 0 keeps the 5 B timer block in every reconcile (review wire-1). Melee never counts one.
            Range(p, "Recovery per second", RecoveryPerSecond, melee ? 0 : 1, CombatUnits.TickRate * byte.MaxValue);
            Range(p, "ADS recoil (permille)", AdsRecoilPermille, 0, 2000);

            // Projectile.
            if (Projectile)
            {
                if (melee)
                {
                    p.Add("A melee weapon cannot fire projectiles.");
                }

                Range(p, "Muzzle velocity (cm/s)", MuzzleVelocityCmPerS, 1000, 2000000);
                Range(p, "Gravity (permille)", GravityPermille, 0, 5000);
                Range(p, "Zero distance (cm)", ZeroDistanceCm, 0, Math.Max(0, MaxRangeCm));
                Range(p, "Max flight (ms)", MaxFlightMs, CombatUnits.TicksToMs(1), MaxFlightMsLimit);
            }

            Range(p, "Noise radius (cm)", NoiseRadiusCm, 0, 100000);

            if (p.Count == 0)
            {
                DesignRules(p, rules, ammo);
            }

            return p;
        }

        /// <summary>The W16 balance rules, run only when every value is in range (they simulate the weapon).</summary>
        private void DesignRules(List<string> p, in CombatRulesSettings rules, AmmoDefinition ammo)
        {
            var s = Bake(rules, ammo);
            var health = rules.MaxHealthCentiHp;
            if (IsMelee)
            {
                return;
            }

            // A bullet that flies is gone after its longest flight, wherever the ranges end.
            if (s.Projectile)
            {
                var flown = (long)s.MuzzleVelocityCmPerS * Math.Max(1, s.MaxFlightTicks) / CombatUnits.TickRate;
                if (EffectiveRangeCm > flown)
                {
                    p.Add($"The bullet flies only {flown / 100f:0.#} m, less than the effective range of {EffectiveRangeCm / 100f:0.#} m.");
                }
            }

            // TTK floor for every gun, projectile weapons included: TtkModel computes the instant-hit TTK (no flight
            // time), which is what W16/W20 mean by "hitscan torso TTK at 10 m" (review content-4).
            {
                var fraction = s.PelletCount > 1 ? rules.PelletHitPermille(TtkFloorDistanceCm) : 1000;
                var ttk = TtkModel.MinTtkMs(s, health, HitboxRegion.Torso, TtkFloorDistanceCm, fraction);
                if (ttk >= 0 && ttk < rules.TtkFloorMs)
                {
                    p.Add($"Torso TTK at 10 m is {ttk} ms, below the floor of {rules.TtkFloorMs} ms.");
                }
            }

            // Switching away and back re-equips at rest (full credit), so holster + equip must last at least one shot
            // interval of the slowest fire mode (and a burst cooldown), or a switch would beat the fire rate (review auth-1).
            {
                var switchTicks = Math.Max(1, s.HolsterTicks) + Math.Max(1, s.EquipTicks);
                var interval = SlowestShotIntervalTicks(s);
                if (switchTicks < interval)
                {
                    p.Add($"Holster + equip is {switchTicks} ticks, shorter than one shot interval ({interval} ticks): " +
                          "switching away and back would fire faster than the rate. Lengthen holster or equip.");
                }
            }

            // Shots to kill (torso) must fit the magazine up to the effective range (pellet weapons with the assumed
            // pellet-hit fractions).
            var effective = Math.Min(EffectiveRangeCm, MaxRangeCm);
            for (var d = 0; ; d = Math.Min(d + 100, effective))
            {
                var fraction = s.PelletCount > 1 ? rules.PelletHitPermille(d) : 1000;
                var shots = TtkModel.ShotsToKill(s, health, HitboxRegion.Torso, d, fraction);
                if (shots > s.MagazineSize)
                {
                    p.Add($"At {d / 100f:0.#} m (within the effective range of {effective / 100f:0.#} m) a torso kill needs " +
                          $"{(shots == int.MaxValue ? "infinite" : shots.ToString())} shots, more than the magazine of {s.MagazineSize}.");
                    break;
                }

                if (d >= effective)
                {
                    break;
                }
            }

            // One-shot headshots: only snipers, unless allowed. Judged for weapons authored as single-bullet guns, on the
            // whole shot (every pellet an ammo's override adds hits); a shotgun's pellets are judged by TTK (review content-5).
            if (!rules.HeadshotsKill && PelletCount == 1 && Class != WeaponClass.Sniper && !AllowOneShotHeadshot &&
                TtkModel.ShotsToKill(s, health, HitboxRegion.Head, 0) <= 1)
            {
                p.Add("A headshot kills in one shot; only snipers may (set Allow One Shot Headshot to override).");
            }
        }

        /// <summary>Pellets per shot after the ammo's override (what <see cref="Bake"/> gives).</summary>
        public int BakedPelletCount(AmmoDefinition ammo) =>
            Clamp(ammo != null && ammo.PelletCountOverride > 0 ? ammo.PelletCountOverride : PelletCount, 1, MaxPellets);

        /// <summary>
        /// The longest gap between two shots of one fire mode with nothing else in the way, ticks: one shot interval at
        /// the slowest supported rate, and a burst's cooldown.
        /// </summary>
        public static int SlowestShotIntervalTicks(in WeaponSettings s)
        {
            var interval = 0;
            for (var mode = FireMode.Semi; mode <= FireMode.Auto; mode++)
            {
                if (s.Supports(mode))
                {
                    interval = Math.Max(interval, FireTiming.ShotTick(1, s.RateFor(mode)));
                }
            }

            if (s.Supports(FireMode.Burst))
            {
                interval = Math.Max(interval, s.BurstCooldownTicks);
            }

            return interval;
        }

        private static void Range(List<string> problems, string name, int value, int min, int max)
        {
            if (value < min || value > max)
            {
                problems.Add($"{name} {value} must be {min}..{max}.");
            }
        }

        /// <summary>Falloff-style keys: distances strictly increasing from 0, multipliers in (0, 1000] (or [0, 1000]).</summary>
        public static List<string> FalloffProblems(string name, FalloffKey[] keys, bool allowZero)
        {
            var problems = new List<string>();
            if (keys == null)
            {
                return problems;
            }

            for (var i = 0; i < keys.Length; i++)
            {
                var k = keys[i];
                if (k.DistanceCm < 0 || i > 0 && k.DistanceCm <= keys[i - 1].DistanceCm)
                {
                    problems.Add($"{name}: key {i} at {k.DistanceCm} cm must be after the previous key (sorted, no duplicates).");
                }

                if (k.MultiplierPermille > 1000 || (allowZero ? k.MultiplierPermille < 0 : k.MultiplierPermille <= 0))
                {
                    problems.Add($"{name}: key {i} multiplier {k.MultiplierPermille} permille must be in " +
                                 (allowZero ? "[0, 1000]." : "(0, 1000]."));
                }
            }

            return problems;
        }

        /// <summary>An item id: <paramref name="prefix"/> then lower-case letters, digits, '_' and '.' (at most 64 characters).</summary>
        public static bool IsItemId(string id, string prefix)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 64 || !id.StartsWith(prefix, StringComparison.Ordinal) ||
                id.Length == prefix.Length)
            {
                return false;
            }

            foreach (var c in id)
            {
                if (!(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '_' || c == '.'))
                {
                    return false;
                }
            }

            return true;
        }

        // ------------------------------------------------------------------ hash

        /// <summary>
        /// Stable hash of the gameplay values (id included, display name and presentation ids excluded), from the raw
        /// asset values: the same asset gives the same hash on every machine.
        /// </summary>
        public uint ComputeHash()
        {
            var h = StableHash.Begin();
            h = StableHash.Add(h, Id);
            h = StableHash.Add(h, (int)Class);
            h = StableHash.Add(h, (int)Slot);
            h = StableHash.Add(h, (int)FireModes);
            h = StableHash.Add(h, (int)DefaultFireMode);
            h = StableHash.Add(h, Rpm);
            h = StableHash.Add(h, BurstCount);
            h = StableHash.Add(h, BurstRpm);
            h = StableHash.Add(h, BurstCooldownMs);
            h = StableHash.Add(h, DamageCentiHp);
            h = StableHash.Add(h, PelletCount);
            h = StableHash.Add(h, HeadMultiplierPermille);
            h = StableHash.Add(h, TorsoOverridePermille);
            h = StableHash.Add(h, LegsOverridePermille);
            h = AddFalloff(h, Falloff);
            h = StableHash.Add(h, ArmorPenetrationPermille);
            h = StableHash.Add(h, MaxRangeCm);
            h = StableHash.Add(h, EffectiveRangeCm);
            h = StableHash.Add(h, AllowOneShotHeadshot);
            h = StableHash.Add(h, AmmoId);
            var compatible = CompatibleAmmoIds ?? Array.Empty<string>();
            h = StableHash.Add(h, compatible.Length);
            foreach (var id in compatible)
            {
                h = StableHash.Add(h, id);
            }

            h = StableHash.Add(h, MagazineSize);
            h = StableHash.Add(h, ReloadTacticalMs);
            h = StableHash.Add(h, ReloadEmptyMs);
            h = StableHash.Add(h, PerShellReload);
            h = StableHash.Add(h, ReloadStartMs);
            h = StableHash.Add(h, ReloadPerRoundMs);
            h = StableHash.Add(h, ReloadEndMs);
            h = StableHash.Add(h, EquipMs);
            h = StableHash.Add(h, HolsterMs);
            h = StableHash.Add(h, SpreadHipMillideg);
            h = StableHash.Add(h, SpreadAdsMillideg);
            h = StableHash.Add(h, SpreadMovingMillidegPerMps);
            h = StableHash.Add(h, CrouchSpreadPermille);
            h = StableHash.Add(h, BloomPerShotMillideg);
            h = StableHash.Add(h, BloomMaxMillideg);
            var pellets = PelletPattern ?? Array.Empty<PelletOffset>();
            h = StableHash.Add(h, pellets.Length);
            foreach (var o in pellets)
            {
                h = StableHash.Add(StableHash.Add(h, o.XPermille), o.YPermille);
            }

            h = StableHash.Add(h, PelletJitterPermille);
            var kicks = RecoilPattern ?? Array.Empty<RecoilKick>();
            h = StableHash.Add(h, kicks.Length);
            foreach (var k in kicks)
            {
                h = StableHash.Add(StableHash.Add(h, k.PitchMillideg), k.YawMillideg);
            }

            h = StableHash.Add(h, RecoilLoopStart);
            h = StableHash.Add(h, RecoveryPerSecond);
            h = StableHash.Add(h, AdsRecoilPermille);
            h = StableHash.Add(h, Projectile);
            h = StableHash.Add(h, MuzzleVelocityCmPerS);
            h = StableHash.Add(h, GravityPermille);
            h = StableHash.Add(h, ZeroDistanceCm);
            h = StableHash.Add(h, MaxFlightMs);
            h = StableHash.Add(h, WindupMs);
            h = StableHash.Add(h, ActiveMs);
            h = StableHash.Add(h, RecoveryMs);
            h = StableHash.Add(h, ReachCm);
            h = StableHash.Add(h, SweepRadiusCm);
            h = StableHash.Add(h, NoiseRadiusCm);
            return StableHash.Add(h, (int)AttachmentSlots);
        }

        public static uint AddFalloff(uint h, FalloffKey[] keys)
        {
            keys ??= Array.Empty<FalloffKey>();
            h = StableHash.Add(h, keys.Length);
            foreach (var k in keys)
            {
                h = StableHash.Add(StableHash.Add(h, k.DistanceCm), k.MultiplierPermille);
            }

            return h;
        }
    }
}
