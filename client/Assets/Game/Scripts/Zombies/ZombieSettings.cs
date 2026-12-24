using System;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Zombies
{
    /// <summary>Which hit shapes and gait a zombie uses: it follows from its limb loss and whether it runs.</summary>
    public enum ZombieStance : byte
    {
        Stand = 0,
        Run = 1,
        Crawl = 2,
    }

    /// <summary>One attack, baked (ADR 006 Z5). Units as everywhere in combat: centi-HP, ms, cm, degrees.</summary>
    [Serializable]
    public struct ZombieAttackSettings
    {
        [Tooltip("Damage to the player, centi-HP (1500 = 15 HP).")] public int DamageCentiHp;
        [Tooltip("From the visible start to the moment it hits, ms. Stepping away in this time dodges it.")] public int WindupMs;
        [Tooltip("From the start of one attack to the earliest next one, ms.")] public int CooldownMs;
        [Tooltip("How long it stands still after the start, ms.")] public int CommitMs;
        [Tooltip("Horizontal distance from feet to feet at which it hits, cm.")] public int ReachCm;
        [Tooltip("Full width of the arc in front of it, degrees.")] public int ArcDegrees;
    }

    /// <summary>One hit capsule of a stance as authored: centimetres, feet at the origin, facing +Z, left arm at -X.</summary>
    [Serializable]
    public struct ZombieCapsule
    {
        public ZombiePart Part;
        public Vector3Int A;
        public Vector3Int B;
        [Min(1)] public int RadiusCm;

        public ZombieCapsule(ZombiePart part, int ax, int ay, int az, int bx, int by, int bz, int radiusCm)
        {
            Part = part;
            A = new Vector3Int(ax, ay, az);
            B = new Vector3Int(bx, by, bz);
            RadiusCm = radiusCm;
        }
    }

    /// <summary>Every tunable value of a zombie type (ADR 006 Z2), as serialized in <see cref="ZombieDefinition"/>.</summary>
    [Serializable]
    public sealed class ZombieSettings
    {
        /// <summary>The ears of a normal zombie. What is not a shot is written in the metres at which one of these hears it.</summary>
        public const int NormalHearingPermille = 400;

        [Header("Health (centi-HP: 100 = 1 HP)")]
        public int BodyHealthCentiHp = 10000;
        public int HeadHealthCentiHp = 5000;
        public int UpperArmHealthCentiHp = 4000;
        public int ForearmHealthCentiHp = 3000;
        public int HandHealthCentiHp = 1500;
        public int ThighHealthCentiHp = 6000;
        public int ShinHealthCentiHp = 4500;
        public int FootHealthCentiHp = 3000;

        [Tooltip("Share of a limb hit that also hurts the body, permille.")] public int LimbBodySharePermille = 350;
        [Tooltip("Extra multiplier on limbs for bullets and projectiles, permille.")] public int LimbBulletPermille = 1000;
        [Tooltip("Extra multiplier on limbs for pellets, permille.")] public int LimbPelletPermille = 1000;
        [Tooltip("Extra multiplier on limbs for melee, permille.")] public int LimbMeleePermille = 1000;

        [Header("One shot per limb (ADR 015)")]
        [Tooltip("On: one good hit takes a limb off where it hit. Off: the health of each part decides.")]
        public bool OneShotSeversLimbs;
        [Tooltip("A hit on a limb that deals at least this takes it off, centi-HP (600 = 6 HP). Weaker hits wear the part down.")]
        public int SeverMinCentiHp = 600;
        [Tooltip("Pellets of one shot that have to hit the same arm or leg to take it off.")]
        public int PelletsToSeverLimb = 1;
        [Tooltip("The most arms and legs one shot can take.")] public int MaxLimbsPerShot = 2;

        [Header("Armor (ADR 015)")]
        [Tooltip("Shots the helmet stops before the head is bare. 0 = no helmet.")] public int HelmetHits;
        [Tooltip("What the vest takes off hits on the torso, permille. The weapon's penetration counts. 0 = no vest.")]
        public int BodyArmorPermille;

        [Header("Movement (cm/s)")]
        public int WalkCmPerS = 110;
        public int RunCmPerS = 240;
        [Tooltip("Crawling with two hands.")] public int CrawlCmPerS = 44;
        [Tooltip("Crawling with one hand.")] public int CrawlOneHandCmPerS = 39;
        [Tooltip("No hands left, pushing with a foot.")] public int DragCmPerS = 25;
        public int TurnDegreesPerS = 240;
        public int CrawlTurnDegreesPerS = 70;
        [Tooltip("It cannot act while it falls to the ground after losing a leg, ms.")] public int DropToCrawlMs = 1200;
        public int BodyRadiusCm = 35;
        public int BodyHeightCm = 170;
        public int StepHeightCm = 35;
        [Tooltip("Zombies closer than this push apart, cm.")] public int SeparationCm = 80;

        [Header("Senses")]
        public int SightCm = 2500;
        [Tooltip("Full width of the view, degrees.")] public int SightDegrees = 200;
        [Tooltip("It notices a player this close in any direction, cm.")] public int NoticeCm = 300;
        [Tooltip("After it lost sight of a player it knows where they are for this long (it hears them run), ms.")]
        public int TrackMs = 3000;
        [Tooltip("It gives up a player it has not seen for this long, ms. The way to a sound it heard comes on top. " +
                 "A hit turns it to another player at most once in this time, unless that one is much nearer.")]
        public int LoseTargetMs = 10000;
        [Tooltip("How well it hears: the share of a weapon's noise radius within which a shot draws it, permille. " +
                 "400 is normal: it hears glass and loud mission steps as far away as they say; with 600 half again as far.")]
        public int HearingPermille = NormalHearingPermille;
        [Tooltip("The longest it takes to react to a sound, ms (each zombie and time a random part of it).")]
        public int HearingDelayMs = 700;
        [Tooltip("It hears a sprinting player this close and goes to look, cm (through walls too, like a shot). 0 = never.")]
        public int SprintHeardCm = 1200;
        public int WanderRadiusCm = 800;
        public int WanderPauseMinMs = 2000;
        public int WanderPauseMaxMs = 7000;

        [Header("Attack")]
        public ZombieAttackSettings StandingAttack = new ZombieAttackSettings
        {
            DamageCentiHp = 1500, WindupMs = 500, CooldownMs = 1500, CommitMs = 1000, ReachCm = 120, ArcDegrees = 110,
        };

        public ZombieAttackSettings CrawlingAttack = new ZombieAttackSettings
        {
            DamageCentiHp = 1000, WindupMs = 500, CooldownMs = 1800, CommitMs = 1000, ReachCm = 130, ArcDegrees = 100,
        };

        [Tooltip("Damage when it has no hands left and can only bite, permille.")] public int BiteDamagePermille = 600;
        [Tooltip("Reach when it can only bite, permille.")] public int BiteReachPermille = 800;

        [Header("Lifetimes (ms)")]
        public int CorpseMs = 20000;
        public int DebrisMs = 10000;
        public int StainMs = 30000;

        [Header("Hit shapes (cm)")]
        public ZombieCapsule[] Stand = ZombieHitShapes.DefaultStand();
        public ZombieCapsule[] Run = ZombieHitShapes.DefaultRun();
        public ZombieCapsule[] Crawl = ZombieHitShapes.DefaultCrawl();

        public int PartHealthCentiHp(ZombiePart part)
        {
            switch (part)
            {
                case ZombiePart.Torso: return BodyHealthCentiHp;
                case ZombiePart.Head: return HeadHealthCentiHp;
                case ZombiePart.UpperArmL: case ZombiePart.UpperArmR: return UpperArmHealthCentiHp;
                case ZombiePart.ForearmL: case ZombiePart.ForearmR: return ForearmHealthCentiHp;
                case ZombiePart.HandL: case ZombiePart.HandR: return HandHealthCentiHp;
                case ZombiePart.ThighL: case ZombiePart.ThighR: return ThighHealthCentiHp;
                case ZombiePart.ShinL: case ZombiePart.ShinR: return ShinHealthCentiHp;
                default: return FootHealthCentiHp;
            }
        }

        public int LimbPermille(ShotKind kind) => kind switch
        {
            ShotKind.Pellets => LimbPelletPermille,
            ShotKind.Melee => LimbMeleePermille,
            _ => LimbBulletPermille,
        };

        /// <summary>Hits of <paramref name="hitCentiHp"/> on an unhurt part until it comes off (for a shotgun: pellets).</summary>
        public int HitsToSever(ZombiePart part, int hitCentiHp, ShotKind kind)
        {
            var dealt = (int)CombatUnits.MulPermille(hitCentiHp, LimbPermille(kind));
            var worn = DamageModel.HitsToKill(PartHealthCentiHp(part), dealt);
            return OneShotSeversLimbs && dealt >= SeverMinCentiHp
                ? System.Math.Min(worn, kind == ShotKind.Pellets ? PelletsToSeverLimb : 1)
                : worn;
        }

        /// <summary>Travel speed for a loss, cm/s; 0 when it cannot travel at all.</summary>
        public int SpeedCmPerS(LimbLoss loss, bool running)
        {
            if (!ZombieAnatomy.CanMove(loss))
            {
                return 0;
            }

            if (!ZombieAnatomy.Crawling(loss))
            {
                return running ? RunCmPerS : WalkCmPerS;
            }

            return Hands(loss) switch { 2 => CrawlCmPerS, 1 => CrawlOneHandCmPerS, _ => DragCmPerS };
        }

        /// <summary>The attack it can still make with this loss (bite values without hands).</summary>
        public ZombieAttackSettings Attack(LimbLoss loss)
        {
            var attack = ZombieAnatomy.Crawling(loss) ? CrawlingAttack : StandingAttack;
            if (Hands(loss) == 0)
            {
                attack.DamageCentiHp = (int)CombatUnits.MulPermille(attack.DamageCentiHp, BiteDamagePermille);
                attack.ReachCm = (int)CombatUnits.MulPermille(attack.ReachCm, BiteReachPermille);
            }

            return attack;
        }

        public static int Hands(LimbLoss loss) =>
            (ZombieAnatomy.Missing(loss, ZombiePart.HandL) ? 0 : 1) + (ZombieAnatomy.Missing(loss, ZombiePart.HandR) ? 0 : 1);

        public static ZombieStance Stance(LimbLoss loss, bool running) =>
            ZombieAnatomy.Crawling(loss) ? ZombieStance.Crawl : running ? ZombieStance.Run : ZombieStance.Stand;

        public ZombieCapsule[] Capsules(ZombieStance stance) =>
            stance == ZombieStance.Crawl ? Crawl : stance == ZombieStance.Run ? Run : Stand;
    }

    /// <summary>
    /// The default hit capsules per stance and their runtime form. The numbers are the average limb positions of our own
    /// standing, walking, running and crawling animations, with radii that cover most of each part's swing; arms, shins and
    /// feet are a little thicker than the model because they move (ADR 006 Z4, option A).
    /// </summary>
    public static class ZombieHitShapes
    {
        /// <summary>The <see cref="HitboxPose.Body"/> of a definition in a stance; 0 is the player.</summary>
        public static byte Body(int definitionIndex, ZombieStance stance) => (byte)(1 + definitionIndex * 3 + (int)stance);

        /// <summary>More definitions than this do not fit the body byte.</summary>
        public const int MaxDefinitions = 84;

        public static HitboxRegion Region(ZombiePart part) =>
            part == ZombiePart.Torso ? HitboxRegion.Torso :
            part == ZombiePart.Head ? HitboxRegion.Head :
            part < ZombiePart.ThighL ? HitboxRegion.Arms : HitboxRegion.Legs;

        public static HitBodyShapes Build(ZombieCapsule[] capsules)
        {
            var baked = new BodyCapsule[capsules.Length];
            for (var i = 0; i < capsules.Length; i++)
            {
                var c = capsules[i];
                baked[i] = new BodyCapsule((byte)c.Part, Region(c.Part), (Vector3)c.A * 0.01f, (Vector3)c.B * 0.01f, c.RadiusCm * 0.01f);
            }

            return new HitBodyShapes(baked);
        }

        public static ZombieCapsule[] DefaultStand() => new[]
        {
            new ZombieCapsule(ZombiePart.Torso, 0, 82, -1, -3, 132, 5, 19),
            new ZombieCapsule(ZombiePart.Head, -5, 148, 15, -6, 158, 22, 15),
            new ZombieCapsule(ZombiePart.UpperArmL, -23, 131, 3, -29, 108, 20, 10),
            new ZombieCapsule(ZombiePart.ForearmL, -29, 106, 22, -30, 97, 43, 11),
            new ZombieCapsule(ZombiePart.HandL, -30, 94, 49, -30, 84, 50, 12),
            new ZombieCapsule(ZombiePart.UpperArmR, 18, 134, 3, 24, 106, 7, 10),
            new ZombieCapsule(ZombiePart.ForearmR, 24, 103, 9, 26, 86, 23, 11),
            new ZombieCapsule(ZombiePart.HandR, 26, 80, 25, 27, 72, 25, 12),
            new ZombieCapsule(ZombiePart.ThighL, -11, 76, -1, -14, 46, 5, 12),
            new ZombieCapsule(ZombiePart.ShinL, -12, 40, 5, -12, 18, 0, 11),
            new ZombieCapsule(ZombiePart.FootL, -11, 8, -6, -12, 7, 14, 10),
            new ZombieCapsule(ZombiePart.ThighR, 11, 75, -3, 13, 44, -2, 12),
            new ZombieCapsule(ZombiePart.ShinR, 11, 38, -4, 10, 18, -12, 11),
            new ZombieCapsule(ZombiePart.FootR, 10, 8, -20, 12, 7, 1, 10),
        };

        public static ZombieCapsule[] DefaultRun() => new[]
        {
            new ZombieCapsule(ZombiePart.Torso, 0, 84, 0, -3, 134, 11, 19),
            new ZombieCapsule(ZombiePart.Head, -5, 147, 24, -6, 157, 32, 15),
            new ZombieCapsule(ZombiePart.UpperArmL, -23, 133, 11, -29, 112, 27, 11),
            new ZombieCapsule(ZombiePart.ForearmL, -29, 111, 30, -31, 105, 48, 13),
            new ZombieCapsule(ZombiePart.HandL, -31, 103, 54, -31, 94, 57, 15),
            new ZombieCapsule(ZombiePart.UpperArmR, 18, 136, 10, 25, 110, 14, 11),
            new ZombieCapsule(ZombiePart.ForearmR, 25, 107, 16, 28, 92, 28, 13),
            new ZombieCapsule(ZombiePart.HandR, 28, 87, 30, 28, 79, 31, 15),
            new ZombieCapsule(ZombiePart.ThighL, -11, 78, -2, -12, 48, 5, 13),
            new ZombieCapsule(ZombiePart.ShinL, -9, 42, 2, -8, 24, -13, 13),
            new ZombieCapsule(ZombiePart.FootL, -7, 14, -24, -8, 11, -8, 13),
            new ZombieCapsule(ZombiePart.ThighR, 12, 77, -2, 12, 46, 0, 13),
            new ZombieCapsule(ZombiePart.ShinR, 10, 40, -3, 7, 24, -19, 13),
            new ZombieCapsule(ZombiePart.FootR, 6, 14, -31, 7, 11, -16, 13),
        };

        public static ZombieCapsule[] DefaultCrawl() => new[]
        {
            new ZombieCapsule(ZombiePart.Torso, 0, 20, -6, 0, 33, 42, 18),
            new ZombieCapsule(ZombiePart.Head, 0, 44, 60, -1, 49, 71, 15),
            new ZombieCapsule(ZombiePart.UpperArmL, -23, 32, 44, -40, 18, 50, 11),
            new ZombieCapsule(ZombiePart.ForearmL, -41, 16, 54, -35, 11, 71, 10),
            new ZombieCapsule(ZombiePart.HandL, -33, 9, 78, -34, 9, 91, 11),
            new ZombieCapsule(ZombiePart.UpperArmR, 23, 32, 43, 40, 18, 47, 11),
            new ZombieCapsule(ZombiePart.ForearmR, 41, 16, 51, 35, 11, 67, 10),
            new ZombieCapsule(ZombiePart.HandR, 33, 9, 75, 34, 9, 88, 11),
            new ZombieCapsule(ZombiePart.ThighL, -14, 16, -20, -21, 12, -46, 12),
            new ZombieCapsule(ZombiePart.ShinL, -19, 13, -54, -13, 17, -76, 10),
            new ZombieCapsule(ZombiePart.FootL, -11, 16, -83, -10, 8, -89, 10),
            new ZombieCapsule(ZombiePart.ThighR, 14, 16, -20, 21, 12, -46, 12),
            new ZombieCapsule(ZombiePart.ShinR, 19, 13, -54, 13, 17, -76, 10),
            new ZombieCapsule(ZombiePart.FootR, 11, 16, -83, 10, 8, -89, 10),
        };
    }
}
