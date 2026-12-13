using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Net
{
    /// <summary>One vertical hitbox capsule relative to the feet: total extent (bottom and top include the radius).</summary>
    [Serializable]
    public struct HitCapsuleValues
    {
        [Tooltip("Lowest point above the feet, metres (includes the radius).")] public float Bottom;
        [Tooltip("Highest point above the feet, metres (includes the radius).")] public float Top;
        [Tooltip("Metres.")] public float Radius;

        public HitCapsuleValues(float bottom, float top, float radius)
        {
            Bottom = bottom;
            Top = top;
            Radius = radius;
        }
    }

    /// <summary>The hitboxes and eye height of one posture.</summary>
    [Serializable]
    public struct PostureHitboxes
    {
        [Tooltip("Shots start this far above the feet (ADR 003, D5: the server rebuilds the origin from it), metres.")]
        public float EyeHeight;

        public HitCapsuleValues Head;
        public HitCapsuleValues Torso;
        public HitCapsuleValues Legs;
    }

    /// <summary>
    /// Player hitboxes and eye heights per posture (static content data, rule 5). Server and clients must load the
    /// same values: the client claims hits against them and the server rewinds them, so the asset is part of the
    /// character settings hash logged at start-up and connect. The bootstrap bakes it into
    /// <see cref="HitboxLayout.Active"/>. Edit it in the inspector (Scene-view gizmos show the capsules).
    /// Prone is reserved (ADR 003, D4) and has no entry yet.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Characters/Hitbox Layout", fileName = "PlayerHitboxes")]
    public sealed class HitboxLayoutDefinition : ScriptableObject
    {
        public PostureHitboxes Stand = HitboxLayoutSettings.DefaultStand;

        [Tooltip("Not simulated yet (crouch arrives with ADR 003 step S8); starting values for tuning.")]
        public PostureHitboxes Crouch = HitboxLayoutSettings.DefaultCrouch;

        public HitboxLayoutSettings Bake() => new HitboxLayoutSettings(Stand, Crouch);

        /// <summary>Problems that make the layout unusable or suspicious (empty when fine).</summary>
        public List<string> Validate()
        {
            var problems = new List<string>();
            Check(problems, "Stand", Stand);
            Check(problems, "Crouch", Crouch);
            return problems;
        }

        private static void Check(List<string> problems, string posture, in PostureHitboxes p)
        {
            Check(problems, posture + " head", p.Head);
            Check(problems, posture + " torso", p.Torso);
            Check(problems, posture + " legs", p.Legs);
            if (p.EyeHeight <= 0f || p.EyeHeight > p.Head.Top)
            {
                problems.Add($"{posture}: eye height {p.EyeHeight} m should be above the feet and below the top of the head ({p.Head.Top} m).");
            }
        }

        private static void Check(List<string> problems, string name, in HitCapsuleValues c)
        {
            if (c.Radius <= 0f)
            {
                problems.Add($"{name}: radius must be positive.");
            }

            if (c.Top - c.Bottom < 2f * c.Radius - 1e-4f)
            {
                problems.Add($"{name}: top - bottom ({c.Top - c.Bottom:0.###} m) must be at least the diameter ({2f * c.Radius:0.###} m).");
            }
        }
    }

    /// <summary>
    /// Baked, immutable hitbox layout (what <see cref="HitboxLayout.Active"/> holds). Plain C#, so the server-only
    /// hit validation (created by type name) and tests use it without any asset.
    /// </summary>
    public sealed class HitboxLayoutSettings
    {
        /// <summary>The Phase 1 grey-box values for the 1.8 m capsule.</summary>
        public static readonly PostureHitboxes DefaultStand = new PostureHitboxes
        {
            EyeHeight = 1.6f,
            Head = new HitCapsuleValues(1.52f, 1.80f, 0.13f),
            Torso = new HitCapsuleValues(0.90f, 1.52f, 0.25f),
            Legs = new HitCapsuleValues(0.00f, 0.90f, 0.20f),
        };

        /// <summary>Starting values for crouch (ADR 003), not used by the simulation yet.</summary>
        public static readonly PostureHitboxes DefaultCrouch = new PostureHitboxes
        {
            EyeHeight = 1.1f,
            Head = new HitCapsuleValues(1.00f, 1.26f, 0.13f),
            Torso = new HitCapsuleValues(0.50f, 1.06f, 0.26f),
            Legs = new HitCapsuleValues(0.00f, 0.50f, 0.22f),
        };

        public static readonly HitboxLayoutSettings Default = new HitboxLayoutSettings(DefaultStand, DefaultCrouch);

        private readonly PostureHitboxes _standValues;
        private readonly PostureHitboxes _crouchValues;
        private readonly HitCapsule[] _stand;
        private readonly HitCapsule[] _crouch;

        public HitboxLayoutSettings(in PostureHitboxes stand, in PostureHitboxes crouch)
        {
            _standValues = stand;
            _crouchValues = crouch;
            _stand = ToCapsules(stand);
            _crouch = ToCapsules(crouch);
        }

        /// <summary>The values of <paramref name="posture"/>. Prone is reserved and falls back to Stand.</summary>
        public PostureHitboxes Values(Posture posture) => posture == Posture.Crouch ? _crouchValues : _standValues;

        public IReadOnlyList<HitCapsule> Capsules(Posture posture) => posture == Posture.Crouch ? _crouch : _stand;

        public float EyeHeight(Posture posture) => Values(posture).EyeHeight;

        /// <summary>Nearest hitbox of a player in <paramref name="posture"/> at <paramref name="feet"/> along the ray.</summary>
        /// <param name="direction">Normalised.</param>
        public bool Raycast(Posture posture, Vector3 feet, Vector3 origin, Vector3 direction, float maxDistance,
            out HitboxRegion region, out float distance)
        {
            region = HitboxRegion.None;
            distance = maxDistance;
            var capsules = posture == Posture.Crouch ? _crouch : _stand;
            foreach (var capsule in capsules)
            {
                var a = feet + Vector3.up * (capsule.Bottom + capsule.Radius);
                var b = feet + Vector3.up * (capsule.Top - capsule.Radius);
                if (HitMath.RaycastCapsule(origin, direction, a, b, capsule.Radius, out var t) && t <= distance)
                {
                    distance = t;
                    region = capsule.Region;
                }
            }

            return region != HitboxRegion.None;
        }

        /// <summary>Stable hash of every value (same bits, same hash, on every platform).</summary>
        public uint ComputeHash()
        {
            var hash = StableHash.Begin();
            hash = Add(hash, _standValues);
            hash = Add(hash, _crouchValues);
            return hash;
        }

        private static uint Add(uint hash, in PostureHitboxes p)
        {
            hash = StableHash.Add(hash, p.EyeHeight);
            hash = Add(hash, p.Head);
            hash = Add(hash, p.Torso);
            return Add(hash, p.Legs);
        }

        private static uint Add(uint hash, in HitCapsuleValues c) =>
            StableHash.Add(StableHash.Add(StableHash.Add(hash, c.Bottom), c.Top), c.Radius);

        private static HitCapsule[] ToCapsules(in PostureHitboxes p) => new[]
        {
            new HitCapsule(HitboxRegion.Head, p.Head.Bottom, p.Head.Top, p.Head.Radius),
            new HitCapsule(HitboxRegion.Torso, p.Torso.Bottom, p.Torso.Top, p.Torso.Radius),
            new HitCapsule(HitboxRegion.Legs, p.Legs.Bottom, p.Legs.Top, p.Legs.Radius),
        };
    }
}
