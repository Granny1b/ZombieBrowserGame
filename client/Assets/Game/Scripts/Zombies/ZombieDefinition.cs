using System;
using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Zombies
{
    /// <summary>
    /// A zombie type (ADR 006 Z2; root rule 5). Shared by server and clients: the hit shapes must be equal on both sides,
    /// so compare the hash in the <c>[Zombies]</c> log line of both when hits look wrong.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Zombie Definition", fileName = "Zombie")]
    public sealed class ZombieDefinition : ScriptableObject
    {
        [Tooltip("Stable content ID, e.g. zombie.infected.")]
        public string Id = "zombie.infected";

        public string DisplayName = "Infected";

        [Tooltip("The visual in the asset registry. Missing there = the grey-box body built from the hit shapes.")]
        public string AssetId = "zombie.infected";

        [Tooltip("Outfits it can spawn with. Empty = any of the four complete outfits.")]
        public ZombieStyle[] Outfits = Array.Empty<ZombieStyle>();

        [Tooltip("Mix the outfit per body part. Costs more draw calls.")]
        public bool MixOutfits;

        [Tooltip("It appears by itself only in places from this tier up (MapZone.Tier; 0 = a place without a zone).")]
        public int SpawnMinTier = 0;

        [Tooltip("The highest tier it appears in by itself.")]
        public int SpawnMaxTier = ZombieSpawnRules.MaxTier;

        [Tooltip("How often it is chosen compared with the other types that fit the place. 0 = never by itself.")]
        public int SpawnWeight = 100;

        public ZombieSettings Settings = new ZombieSettings();

        public List<string> Validate()
        {
            var problems = new List<string>();
            var s = Settings;
            if (string.IsNullOrWhiteSpace(Id) || !Id.StartsWith("zombie.", StringComparison.Ordinal))
            {
                problems.Add("Id must start with 'zombie.'.");
            }

            for (var i = 0; i < ZombieAnatomy.Count; i++)
            {
                Positive(s.PartHealthCentiHp((ZombiePart)i), $"{(ZombiePart)i} health");
            }

            Range(SpawnMinTier, 0, ZombieSpawnRules.MaxTier, nameof(SpawnMinTier));
            Range(SpawnMaxTier, SpawnMinTier, ZombieSpawnRules.MaxTier, nameof(SpawnMaxTier));
            Range(SpawnWeight, 0, 10000, nameof(SpawnWeight));
            Range(s.LimbBodySharePermille, 0, 1000, nameof(s.LimbBodySharePermille));
            Range(s.LimbBulletPermille, 0, 10000, nameof(s.LimbBulletPermille));
            Range(s.LimbPelletPermille, 0, 10000, nameof(s.LimbPelletPermille));
            Range(s.LimbMeleePermille, 0, 10000, nameof(s.LimbMeleePermille));
            Range(s.SeverMinCentiHp, 1, 100000, nameof(s.SeverMinCentiHp));
            Range(s.PelletsToSeverLimb, 1, 32, nameof(s.PelletsToSeverLimb));
            Range(s.MaxLimbsPerShot, 1, ZombieAnatomy.Limbs, nameof(s.MaxLimbsPerShot));
            Range(s.HelmetHits, 0, 100, nameof(s.HelmetHits));
            Range(s.BodyArmorPermille, 0, 900, nameof(s.BodyArmorPermille));
            foreach (var (speed, name) in new[]
                     {
                         (s.WalkCmPerS, "Walk"), (s.RunCmPerS, "Run"), (s.CrawlCmPerS, "Crawl"),
                         (s.CrawlOneHandCmPerS, "One-hand crawl"), (s.DragCmPerS, "Drag"),
                     })
            {
                // A step of at most 6 ticks has to fit the wire's one-byte delta (ZombieCodec).
                Range(speed, 1, ZombieKey.MaxSpeedCmPerS, name + " speed");
            }

            Positive(s.TurnDegreesPerS, nameof(s.TurnDegreesPerS));
            Positive(s.CrawlTurnDegreesPerS, nameof(s.CrawlTurnDegreesPerS));
            Range(s.DropToCrawlMs, 0, 10000, nameof(s.DropToCrawlMs));
            Range(s.BodyRadiusCm, 10, 100, nameof(s.BodyRadiusCm));
            Range(s.StepHeightCm, 0, 60, nameof(s.StepHeightCm));
            if (s.BodyHeightCm < s.StepHeightCm + 2 * s.BodyRadiusCm)
            {
                problems.Add("BodyHeightCm must be at least the step height plus twice the radius.");
            }

            Range(s.SeparationCm, 0, 300, nameof(s.SeparationCm));
            Range(s.SightCm, 100, (int)(NetInterest.CrowdGridCellSize * 100f), nameof(s.SightCm));
            Range(s.SightDegrees, 1, 360, nameof(s.SightDegrees));
            Range(s.NoticeCm, 0, s.SightCm, nameof(s.NoticeCm));
            Range(s.LoseTargetMs, 0, 60000, nameof(s.LoseTargetMs));
            Range(s.TrackMs, 0, s.LoseTargetMs, nameof(s.TrackMs));
            Range(s.HearingPermille, 0, 2000, nameof(s.HearingPermille));
            Range(s.HearingDelayMs, 0, 10000, nameof(s.HearingDelayMs));
            Range(s.SprintHeardCm, 0, 5000, nameof(s.SprintHeardCm));
            Range(s.WanderRadiusCm, 0, 10000, nameof(s.WanderRadiusCm));
            Range(s.WanderPauseMinMs, 0, s.WanderPauseMaxMs, nameof(s.WanderPauseMinMs));
            Attack(s.StandingAttack, "Standing attack");
            Attack(s.CrawlingAttack, "Crawling attack");
            Range(s.BiteDamagePermille, 0, 1000, nameof(s.BiteDamagePermille));
            Range(s.BiteReachPermille, 100, 1000, nameof(s.BiteReachPermille));
            Range(s.CorpseMs, 2000, 600000, nameof(s.CorpseMs));
            Range(s.DebrisMs, 0, 600000, nameof(s.DebrisMs));
            Range(s.StainMs, 0, 600000, nameof(s.StainMs));
            Shapes(s.Stand, "Stand");
            Shapes(s.Run, "Run");
            Shapes(s.Crawl, "Crawl");
            return problems;

            void Positive(int value, string name)
            {
                if (value <= 0) problems.Add($"{name} must be positive.");
            }

            void Range(int value, int min, int max, string name)
            {
                if (value < min || value > max) problems.Add($"{name} must be {min} to {max} (is {value}).");
            }

            void Attack(in ZombieAttackSettings a, string name)
            {
                Range(a.DamageCentiHp, 0, 100000, name + " damage");
                Range(a.WindupMs, 100, 5000, name + " windup");
                Range(a.CommitMs, a.WindupMs, 10000, name + " commit time");
                Range(a.CooldownMs, a.CommitMs, 60000, name + " cooldown");
                Range(a.ReachCm, 50, 300, name + " reach");
                Range(a.ArcDegrees, 10, 360, name + " arc");
            }

            void Shapes(ZombieCapsule[] capsules, string name)
            {
                var seen = 0;
                foreach (var c in capsules ?? Array.Empty<ZombieCapsule>())
                {
                    if ((int)c.Part >= ZombieAnatomy.Count) problems.Add($"{name}: unknown part {c.Part}.");
                    else seen |= 1 << (int)c.Part;
                    if (c.RadiusCm <= 0) problems.Add($"{name}: {c.Part} needs a radius.");
                }

                for (var i = 0; i < ZombieAnatomy.Count; i++)
                {
                    if ((seen & 1 << i) == 0) problems.Add($"{name}: {(ZombiePart)i} has no hit capsule, so it can never be hit.");
                }
            }
        }

        /// <summary>A hash over everything gameplay uses (not the display name or the look).</summary>
        public uint ComputeHash()
        {
            var s = Settings;
            var h = StableHash.Add(StableHash.Begin(), Id);
            foreach (var v in new[]
                     {
                         s.BodyHealthCentiHp, s.HeadHealthCentiHp, s.UpperArmHealthCentiHp, s.ForearmHealthCentiHp,
                         s.HandHealthCentiHp, s.ThighHealthCentiHp, s.ShinHealthCentiHp, s.FootHealthCentiHp,
                         s.LimbBodySharePermille, s.LimbBulletPermille, s.LimbPelletPermille, s.LimbMeleePermille,
                         s.OneShotSeversLimbs ? 1 : 0, s.SeverMinCentiHp, s.PelletsToSeverLimb, s.MaxLimbsPerShot,
                         s.HelmetHits, s.BodyArmorPermille,
                         s.WalkCmPerS, s.RunCmPerS, s.CrawlCmPerS, s.CrawlOneHandCmPerS, s.DragCmPerS, s.TurnDegreesPerS,
                         s.CrawlTurnDegreesPerS, s.DropToCrawlMs, s.BodyRadiusCm, s.BodyHeightCm, s.StepHeightCm,
                         s.SeparationCm, s.SightCm, s.SightDegrees, s.NoticeCm, s.TrackMs, s.LoseTargetMs,
                         s.HearingPermille, s.HearingDelayMs, s.WanderRadiusCm,
                         s.WanderPauseMinMs, s.WanderPauseMaxMs, s.BiteDamagePermille, s.BiteReachPermille, s.CorpseMs,
                         s.DebrisMs, s.StainMs, s.SprintHeardCm,
                     })
            {
                h = StableHash.Add(h, v);
            }

            foreach (var a in new[] { s.StandingAttack, s.CrawlingAttack })
            {
                h = StableHash.Add(h, a.DamageCentiHp);
                h = StableHash.Add(h, a.WindupMs);
                h = StableHash.Add(h, a.CooldownMs);
                h = StableHash.Add(h, a.CommitMs);
                h = StableHash.Add(h, a.ReachCm);
                h = StableHash.Add(h, a.ArcDegrees);
            }

            foreach (var shapes in new[] { s.Stand, s.Run, s.Crawl })
            {
                h = StableHash.Add(h, shapes.Length);
                foreach (var c in shapes)
                {
                    h = StableHash.Add(h, (int)c.Part);
                    h = StableHash.Add(h, c.A.x);
                    h = StableHash.Add(h, c.A.y);
                    h = StableHash.Add(h, c.A.z);
                    h = StableHash.Add(h, c.B.x);
                    h = StableHash.Add(h, c.B.y);
                    h = StableHash.Add(h, c.B.z);
                    h = StableHash.Add(h, c.RadiusCm);
                }
            }

            foreach (var v in new[] { SpawnMinTier, SpawnMaxTier, SpawnWeight })
            {
                h = StableHash.Add(h, v);
            }

            return h;
        }

        /// <summary>The outfit code of a spawn (28 bits, <see cref="ZombieAnatomy.Preset"/>) from a random number.</summary>
        public uint Outfit(uint random)
        {
            if (!MixOutfits)
            {
                return ZombieAnatomy.Preset(Pick(random));
            }

            var code = 0u;
            for (var i = 0; i < ZombieAnatomy.Count; i++)
            {
                random = random * 1664525u + 1013904223u;
                code = ZombieAnatomy.WithStyle(code, (ZombiePart)i, Pick(random >> 16));
            }

            return code;
        }

        private ZombieStyle Pick(uint random) => Outfits == null || Outfits.Length == 0
            ? (ZombieStyle)(random % ZombieAnatomy.Styles)
            : Outfits[random % (uint)Outfits.Length];
    }
}
