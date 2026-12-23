using System;

namespace Game.Contracts.Content
{
    /// <summary>
    /// The combat rules as published (ADR 005 W29): every value of the client's <c>CombatRulesDefinition</c>. Part of
    /// a content version because the weapon content hash covers them (the semi cap and the default region multipliers
    /// change baked weapon values), so a stored version can rebuild its own hash and a Pull restores its rules.
    /// Integer units; enums as the string constants of <see cref="RespawnRules"/>, <see cref="KillFeedModes"/> and
    /// <see cref="SpreadSeedModes"/>.
    /// </summary>
    [Serializable]
    public class CombatRulesDto
    {
        /// <summary>Health pool, centi-HP (100 HP = 10000).</summary>
        public int maxHealthCentiHp;

        /// <summary>Default head multiplier, permille (seeds new weapons; a weapon sets its own).</summary>
        public int headPermille;

        /// <summary>Default torso multiplier, permille (a weapon's torso override of 0 uses it).</summary>
        public int torsoPermille;

        /// <summary>Default legs multiplier, permille (a weapon's legs override of 0 uses it).</summary>
        public int legsPermille;

        /// <summary>Death screen before the respawn, milliseconds.</summary>
        public int deathScreenMs;

        /// <summary>Where a dead player respawns, one of <see cref="RespawnRules"/>.</summary>
        public string respawnRule;

        /// <summary>Who sees a kill in the kill feed, one of <see cref="KillFeedModes"/>.</summary>
        public string killFeedMode;

        /// <summary>How spread and pellets are seeded, one of <see cref="SpreadSeedModes"/>.</summary>
        public string spreadSeedMode;

        /// <summary>Semi-auto rate cap, RPM: a weapon's semi rate is min(rpm, this).</summary>
        public int semiRpmCap;

        /// <summary>Validation floor: hitscan torso time-to-kill at 10 m without armor, milliseconds.</summary>
        public int ttkFloorMs;

        /// <summary>Placeholder armor tiers for the TTK graph, permille absorbed.</summary>
        public int[] armorPreviewTiersPermille;

        /// <summary>Assumed fraction of shotgun pellets that hit a torso by distance (multiplier = permille of pellets). The game no longer reads it (ADR 037); it is part of the content hash.</summary>
        public FalloffKeyDto[] pelletHitFractions;

        /// <summary>Firing-range target bots respawn at once instead of after the death screen.</summary>
        public bool rangeTargetsRespawnAtOnce;

        /// <summary>Any hit on a head kills, whatever the weapon (players and zombies).</summary>
        public bool headshotsKill;
    }
}
