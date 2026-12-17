using System;

namespace Game.Net.Combat
{
    /// <summary>
    /// Combat values that are not per weapon (ADR 005 W29), baked from <c>CombatRulesDefinition</c> (Game.Weapons). Plain
    /// integers so the server-only damage code (Game.Net.Server) can use them without referencing Game.Weapons.
    /// </summary>
    public struct CombatRulesSettings
    {
        /// <summary>The health pool, centi-HP (100 HP = 10000; ADR 005 W9).</summary>
        public int MaxHealthCentiHp;

        /// <summary>Default region multipliers, permille (a weapon may override torso and legs; head is per weapon).</summary>
        public int HeadPermille;

        public int TorsoPermille;
        public int LegsPermille;

        /// <summary>How long the death screen shows before the respawn, milliseconds (W10).</summary>
        public int DeathScreenMs;

        public RespawnRule RespawnRule;
        public KillFeedMode KillFeedMode;
        public SpreadSeedMode SpreadSeedMode;

        /// <summary>Semi-auto rate cap (anti-macro, W4): a weapon's Semi rate is min(RPM, this).</summary>
        public int SemiRpmCap;

        /// <summary>Validation floor: hitscan torso TTK at 10 m without armor (W16, W20), milliseconds.</summary>
        public int TtkFloorMs;

        /// <summary>Placeholder armor tiers for the TTK graph until Phase 4's ArmorDefinition, permille absorbed.</summary>
        public int[] ArmorPreviewTiersPermille;

        /// <summary>
        /// Assumed fraction of a shotgun's pellets that hit a torso-sized target, by distance (permille), until the firing
        /// range measures them (W16). Interpolated like falloff keys.
        /// </summary>
        public FalloffKey[] PelletHitFractions;

        /// <summary>Firing-range target bots respawn at once instead of after the death screen (W17).</summary>
        public bool RangeTargetsRespawnAtOnce;

        /// <summary>Any hit on a head kills, whatever the weapon (players and zombies).</summary>
        public bool HeadshotsKill;

        public static CombatRulesSettings Default => new CombatRulesSettings
        {
            MaxHealthCentiHp = 10000,
            HeadPermille = 2000,
            TorsoPermille = 1000,
            LegsPermille = 700,
            DeathScreenMs = 5000,
            RespawnRule = RespawnRule.FarthestFromKiller,
            KillFeedMode = KillFeedMode.Global,
            SpreadSeedMode = SpreadSeedMode.Hybrid,
            SemiRpmCap = 600,
            TtkFloorMs = 300,
            ArmorPreviewTiersPermille = new[] { 0, 250, 400, 550 },
            PelletHitFractions = new[]
            {
                new FalloffKey(500, 1000), new FalloffKey(1000, 750), new FalloffKey(3000, 200), new FalloffKey(8000, 30),
            },
            RangeTargetsRespawnAtOnce = true,
            HeadshotsKill = true,
        };

        /// <summary>The assumed pellet-hit fraction at <paramref name="distanceCm"/>, permille.</summary>
        public int PelletHitPermille(int distanceCm) =>
            PelletHitFractions == null || PelletHitFractions.Length == 0
                ? 1000
                : DamageModel.FalloffPermille(PelletHitFractions, distanceCm);

        /// <summary>A copy with its arrays copied (definitions hand out baked values; nobody may change the asset's arrays).</summary>
        public CombatRulesSettings Clone()
        {
            var copy = this;
            copy.ArmorPreviewTiersPermille = ArmorPreviewTiersPermille != null
                ? (int[])ArmorPreviewTiersPermille.Clone()
                : Array.Empty<int>();
            copy.PelletHitFractions = PelletHitFractions != null
                ? (FalloffKey[])PelletHitFractions.Clone()
                : Array.Empty<FalloffKey>();
            return copy;
        }
    }
}
