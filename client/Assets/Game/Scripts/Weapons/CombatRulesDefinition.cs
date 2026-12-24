using System;
using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Weapons
{
    /// <summary>
    /// Combat values that are not per weapon (ADR 005 W29): the health pool, default region multipliers, death and
    /// respawn, the kill feed, the spread seed mode, and the validation floors the weapon inspector checks against.
    /// Committed static content (rule 5), part of the weapon content hash because the semi-auto cap and the default
    /// region multipliers change baked weapon values. Baked into <see cref="CombatRulesSettings"/> (Game.Net) so the
    /// server-only code can use it without this assembly.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Weapons/Combat Rules", fileName = "CombatRules")]
    public sealed class CombatRulesDefinition : ScriptableObject
    {
        [Tooltip("Health pool, centi-HP (100 HP = 10000).")]
        public int MaxHealthCentiHp = 10000;

        [Tooltip("Default head multiplier, permille (a weapon sets its own head multiplier; this seeds new weapons).")]
        public int HeadPermille = 2000;

        [Tooltip("Default torso multiplier, permille (a weapon's torso override of 0 uses this).")]
        public int TorsoPermille = 1000;

        [Tooltip("Default legs multiplier, permille (a weapon's legs override of 0 uses this).")]
        public int LegsPermille = 700;

        [Tooltip("Death screen before the respawn, milliseconds.")]
        public int DeathScreenMs = 5000;

        public RespawnRule RespawnRule = RespawnRule.FarthestFromKiller;
        public KillFeedMode KillFeedMode = KillFeedMode.Global;

        [Tooltip("Hybrid: authored shotgun pellets shared, jitter and cone samples from a server secret (default). " +
                 "Shared: everything from a seed the client knows (predicted tracers match).")]
        public SpreadSeedMode SpreadSeedMode = SpreadSeedMode.Hybrid;

        [Tooltip("Semi-auto rate cap (anti-macro): a weapon's semi rate is min(RPM, this).")]
        public int SemiRpmCap = 600;

        [Tooltip("Validation floor: instant-hit (\"hitscan\") torso time-to-kill at 10 m without armor, for every gun (projectile ones too), milliseconds.")]
        public int TtkFloorMs = 300;

        [Tooltip("Placeholder armor tiers (permille absorbed) for the TTK graph until Phase 4's armor.")]
        public int[] ArmorPreviewTiersPermille = { 0, 250, 400, 550 };

        [Tooltip("Not used any more: the share of the pellets that arrives is worked out from the weapon's spread (PelletModel, ADR 037). Kept because it is part of the content hash and of published content.")]
        public FalloffKey[] PelletHitFractions = CombatRulesSettings.Default.PelletHitFractions;

        [Tooltip("Firing-range target bots respawn at once instead of after the death screen.")]
        public bool RangeTargetsRespawnAtOnce = true;

        [Tooltip("Any hit on a head kills, whatever the weapon (players and zombies). Off: each weapon's head multiplier counts.")]
        public bool HeadshotsKill = true;

        /// <summary>Resets every field to the ADR 005 starting values.</summary>
        public void ResetToDefaults() => Apply(CombatRulesSettings.Default);

        public void Apply(CombatRulesSettings s)
        {
            MaxHealthCentiHp = s.MaxHealthCentiHp;
            HeadPermille = s.HeadPermille;
            TorsoPermille = s.TorsoPermille;
            LegsPermille = s.LegsPermille;
            DeathScreenMs = s.DeathScreenMs;
            RespawnRule = s.RespawnRule;
            KillFeedMode = s.KillFeedMode;
            SpreadSeedMode = s.SpreadSeedMode;
            SemiRpmCap = s.SemiRpmCap;
            TtkFloorMs = s.TtkFloorMs;
            ArmorPreviewTiersPermille = (int[])s.ArmorPreviewTiersPermille.Clone();
            PelletHitFractions = (FalloffKey[])s.PelletHitFractions.Clone();
            RangeTargetsRespawnAtOnce = s.RangeTargetsRespawnAtOnce;
            HeadshotsKill = s.HeadshotsKill;
        }

        public CombatRulesSettings Bake() => new CombatRulesSettings
        {
            MaxHealthCentiHp = MaxHealthCentiHp,
            HeadPermille = HeadPermille,
            TorsoPermille = TorsoPermille,
            LegsPermille = LegsPermille,
            DeathScreenMs = DeathScreenMs,
            RespawnRule = RespawnRule,
            KillFeedMode = KillFeedMode,
            SpreadSeedMode = SpreadSeedMode,
            SemiRpmCap = SemiRpmCap,
            TtkFloorMs = TtkFloorMs,
            ArmorPreviewTiersPermille = ArmorPreviewTiersPermille != null ? (int[])ArmorPreviewTiersPermille.Clone() : Array.Empty<int>(),
            PelletHitFractions = PelletHitFractions != null ? (FalloffKey[])PelletHitFractions.Clone() : Array.Empty<FalloffKey>(),
            RangeTargetsRespawnAtOnce = RangeTargetsRespawnAtOnce,
            HeadshotsKill = HeadshotsKill,
        };

        /// <summary>The rules of <paramref name="rules"/>, or the ADR defaults when null (tests, a catalog without rules).</summary>
        public static CombatRulesSettings BakeOrDefault(CombatRulesDefinition rules) =>
            rules != null ? rules.Bake() : CombatRulesSettings.Default;

        public List<string> Validate() => Validate(Bake());

        public static List<string> Validate(in CombatRulesSettings s)
        {
            var problems = new List<string>();
            if (s.MaxHealthCentiHp < 100 || s.MaxHealthCentiHp > 1000000)
            {
                problems.Add($"Max health {s.MaxHealthCentiHp} centi-HP must be 100..1000000 (1..10000 HP).");
            }

            CheckPermille(problems, "Head multiplier", s.HeadPermille, 1, 10000);
            CheckPermille(problems, "Torso multiplier", s.TorsoPermille, 1, 10000);
            CheckPermille(problems, "Legs multiplier", s.LegsPermille, 1, 10000);
            if (s.DeathScreenMs < 0 || s.DeathScreenMs > 60000)
            {
                problems.Add($"Death screen {s.DeathScreenMs} ms must be 0..60000.");
            }

            if (s.SemiRpmCap < 1 || s.SemiRpmCap > FireTiming.MaxRpm)
            {
                problems.Add($"Semi RPM cap {s.SemiRpmCap} must be 1..{FireTiming.MaxRpm}.");
            }

            if (s.TtkFloorMs < 0 || s.TtkFloorMs > 10000)
            {
                problems.Add($"TTK floor {s.TtkFloorMs} ms must be 0..10000.");
            }

            var tiers = s.ArmorPreviewTiersPermille ?? Array.Empty<int>();
            foreach (var tier in tiers)
            {
                if (tier < 0 || tier > 1000)
                {
                    problems.Add($"Armor preview tier {tier} permille must be 0..1000.");
                }
            }

            problems.AddRange(WeaponDefinition.FalloffProblems("Pellet hit fractions", s.PelletHitFractions, allowZero: true));
            return problems;
        }

        private static void CheckPermille(List<string> problems, string name, int value, int min, int max)
        {
            if (value < min || value > max)
            {
                problems.Add($"{name} {value} permille must be {min}..{max}.");
            }
        }

        public uint ComputeHash() => ComputeHash(Bake());

        /// <summary>Stable hash of every value (the weapon content hash includes it).</summary>
        public static uint ComputeHash(in CombatRulesSettings s)
        {
            var h = StableHash.Begin();
            h = StableHash.Add(h, s.MaxHealthCentiHp);
            h = StableHash.Add(h, s.HeadPermille);
            h = StableHash.Add(h, s.TorsoPermille);
            h = StableHash.Add(h, s.LegsPermille);
            h = StableHash.Add(h, s.DeathScreenMs);
            h = StableHash.Add(h, (int)s.RespawnRule);
            h = StableHash.Add(h, (int)s.KillFeedMode);
            h = StableHash.Add(h, (int)s.SpreadSeedMode);
            h = StableHash.Add(h, s.SemiRpmCap);
            h = StableHash.Add(h, s.TtkFloorMs);
            var tiers = s.ArmorPreviewTiersPermille ?? Array.Empty<int>();
            h = StableHash.Add(h, tiers.Length);
            foreach (var tier in tiers)
            {
                h = StableHash.Add(h, tier);
            }

            h = WeaponDefinition.AddFalloff(h, s.PelletHitFractions);
            h = StableHash.Add(h, s.RangeTargetsRespawnAtOnce);
            return StableHash.Add(h, s.HeadshotsKill);
        }
    }
}
