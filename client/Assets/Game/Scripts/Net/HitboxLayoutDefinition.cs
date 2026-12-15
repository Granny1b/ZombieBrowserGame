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
    /// How shots are aimed and validated (ADR 003, D5; step S10). Part of the hitbox layout because the eye heights above
    /// are the shot origin and both sides use the range: the client aims and claims within <see cref="MaxRange"/>, the
    /// server validates with all of it. Shared and hashed like the hitboxes.
    /// </summary>
    [Serializable]
    public struct ShotRules
    {
        /// <summary>Upper bound of <see cref="BufferTimeoutTicks"/>: the hitbox history is sized for it.</summary>
        public const int MaxBufferTimeoutTicks = 30;

        /// <summary>Upper bound of <see cref="InputWindowTicks"/>: the per-shooter input record is sized for it.</summary>
        public const int MaxInputWindowTicks = 30;

        [Tooltip("Range of the camera aim ray, the client claim and the server's level and hitbox raycasts, metres.")]
        public float MaxRange;

        [Tooltip("How far the camera ray may pass from the shooter's eye, metres: at least the camera's largest shoulder " +
                 "offset (the client re-bases the camera ray on the predicted eye, so the pivot's smoothing does not count). " +
                 "The server allows a shot direction asin(radius / distance) + the tolerance off the input's yaw/pitch.")]
        public float ParallaxRadius;

        [Tooltip("Extra direction tolerance on top of the parallax, degrees.")]
        public float DirectionToleranceDegrees;

        [Tooltip("Server: the parallax distance is where the shot first comes within this of a rewound hitbox (or reaches " +
                 "it, or the level), so a shot aimed at a near player that misses it by a little is judged by that " +
                 "player's distance, not by the wall behind it, metres.")]
        public float NearMissMargin;

        [Tooltip("Server: a shot may name an input tick at most this many ticks older than the newest input the server " +
                 "already simulated for that player (the request and its input normally arrive together).")]
        public int InputWindowTicks;

        [Tooltip("Server: a shot waits at most this many server ticks for its input tick to be simulated, then it is " +
                 "dropped (and counted as timed out).")]
        public int BufferTimeoutTicks;

        [Tooltip("Server: at most this many shots of one player wait for their input at a time; more are rejected.")]
        public int MaxPendingShots;

        [Tooltip("Server, counter only (ADR 005 W7): a shot whose view time is more than this many ticks older than the " +
                 "latency-based estimate (arrival - round trip / 2 - interpolation delay) counts as viewTimeSuspect. " +
                 "Not enforced until the measurements show honest shots never trip it.")]
        public int ViewTimeSuspectTicks;

        /// <summary>Upper bound of <see cref="ViewTimeSuspectTicks"/>.</summary>
        public const int MaxViewTimeSuspectTicks = 30;

        public static ShotRules Default => new ShotRules
        {
            MaxRange = 300f,
            ParallaxRadius = 0.8f,
            DirectionToleranceDegrees = 3f,
            NearMissMargin = 0.1f,
            InputWindowTicks = 10,
            BufferTimeoutTicks = 20,
            MaxPendingShots = 24, // ADR 005 round 1: one shot per tick (the 1800 RPM cap) behind a 15-input server queue, plus jitter
            ViewTimeSuspectTicks = 6, // ADR 005 W7, W29: counter only
        };

        /// <summary>
        /// The largest angle, degrees, a shot direction may deviate from the input's look direction when the first thing
        /// it reaches is <paramref name="distance"/> metres from the eye (nothing hit: <see cref="MaxRange"/>). A camera
        /// ray that passes within r of the eye reaches a point d from the eye at an angle of exactly asin(r / d) from the
        /// eye's line of sight (atan2(r, d), the first sketch, is too tight below about 3 m), plus the tolerance. 90
        /// degrees plus the tolerance when the point is within the radius.
        /// </summary>
        public float AllowedDeviationDegrees(float distance)
        {
            var parallax = distance > ParallaxRadius && distance > 0f
                ? Mathf.Asin(Mathf.Clamp01(ParallaxRadius / distance)) * Mathf.Rad2Deg
                : 90f;
            return parallax + DirectionToleranceDegrees;
        }

        public List<string> Validate()
        {
            var problems = new List<string>();
            if (!(MaxRange > 0f) || MaxRange > 1000f) problems.Add($"Shots: max range {MaxRange} m must be in (0, 1000].");
            if (!(ParallaxRadius >= 0f) || ParallaxRadius > 3f) problems.Add($"Shots: parallax radius {ParallaxRadius} m must be in [0, 3] (it should cover the camera's shoulder offset).");
            if (!(DirectionToleranceDegrees >= 0f) || DirectionToleranceDegrees > 20f) problems.Add($"Shots: direction tolerance {DirectionToleranceDegrees} must be in [0, 20] degrees.");
            if (!(NearMissMargin >= 0f) || NearMissMargin > 0.5f) problems.Add($"Shots: near-miss margin {NearMissMargin} m must be in [0, 0.5].");
            if (InputWindowTicks < 1 || InputWindowTicks > MaxInputWindowTicks) problems.Add($"Shots: input window {InputWindowTicks} must be 1..{MaxInputWindowTicks} ticks.");
            if (BufferTimeoutTicks < 1 || BufferTimeoutTicks > MaxBufferTimeoutTicks) problems.Add($"Shots: buffer timeout {BufferTimeoutTicks} must be 1..{MaxBufferTimeoutTicks} ticks.");
            if (MaxPendingShots < 1 || MaxPendingShots > 64) problems.Add($"Shots: max pending shots {MaxPendingShots} must be 1..64.");
            if (ViewTimeSuspectTicks < 1 || ViewTimeSuspectTicks > MaxViewTimeSuspectTicks) problems.Add($"Shots: view-time suspect threshold {ViewTimeSuspectTicks} must be 1..{MaxViewTimeSuspectTicks} ticks.");
            return problems;
        }

        /// <summary>The values with anything out of range replaced by the default (never trusted blindly at run time).</summary>
        public ShotRules Sanitized()
        {
            var d = Default;
            var s = this;
            if (!(s.MaxRange > 0f) || s.MaxRange > 1000f) s.MaxRange = d.MaxRange;
            if (!(s.ParallaxRadius >= 0f) || s.ParallaxRadius > 3f) s.ParallaxRadius = d.ParallaxRadius;
            if (!(s.DirectionToleranceDegrees >= 0f) || s.DirectionToleranceDegrees > 20f) s.DirectionToleranceDegrees = d.DirectionToleranceDegrees;
            if (!(s.NearMissMargin >= 0f) || s.NearMissMargin > 0.5f) s.NearMissMargin = d.NearMissMargin;
            if (s.InputWindowTicks < 1 || s.InputWindowTicks > MaxInputWindowTicks) s.InputWindowTicks = d.InputWindowTicks;
            if (s.BufferTimeoutTicks < 1 || s.BufferTimeoutTicks > MaxBufferTimeoutTicks) s.BufferTimeoutTicks = d.BufferTimeoutTicks;
            if (s.MaxPendingShots < 1 || s.MaxPendingShots > 64) s.MaxPendingShots = d.MaxPendingShots;
            if (s.ViewTimeSuspectTicks < 1 || s.ViewTimeSuspectTicks > MaxViewTimeSuspectTicks) s.ViewTimeSuspectTicks = d.ViewTimeSuspectTicks;
            return s;
        }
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

        [Tooltip("Hitboxes and eye height while crouched (ADR 003 steps S8/S9).")]
        public PostureHitboxes Crouch = HitboxLayoutSettings.DefaultCrouch;

        [Tooltip("Aim range and the server's shot checks (ADR 003, D5; step S10).")]
        public ShotRules Shots = ShotRules.Default;

        public HitboxLayoutSettings Bake() => new HitboxLayoutSettings(Stand, Crouch, Shots);

        /// <summary>Problems that make the layout unusable or suspicious (empty when fine).</summary>
        public List<string> Validate()
        {
            var problems = new List<string>();
            Check(problems, "Stand", Stand);
            Check(problems, "Crouch", Crouch);
            problems.AddRange(Shots.Validate());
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

        /// <summary>Aim range and the server's shot checks (out-of-range values replaced by the defaults).</summary>
        public readonly ShotRules Shots;

        private readonly PostureHitboxes _standValues;
        private readonly PostureHitboxes _crouchValues;
        private readonly HitCapsule[] _stand;
        private readonly HitCapsule[] _crouch;

        public HitboxLayoutSettings(in PostureHitboxes stand, in PostureHitboxes crouch)
            : this(stand, crouch, ShotRules.Default)
        {
        }

        public HitboxLayoutSettings(in PostureHitboxes stand, in PostureHitboxes crouch, in ShotRules shots)
        {
            Shots = shots.Sanitized();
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
        /// <param name="inflate">Added to every capsule's radius (the server's near-miss test); 0 = the hitboxes.</param>
        public bool Raycast(Posture posture, Vector3 feet, Vector3 origin, Vector3 direction, float maxDistance,
            out HitboxRegion region, out float distance, float inflate = 0f)
        {
            region = HitboxRegion.None;
            distance = maxDistance;
            var capsules = posture == Posture.Crouch ? _crouch : _stand;
            foreach (var capsule in capsules)
            {
                var a = feet + Vector3.up * (capsule.Bottom + capsule.Radius);
                var b = feet + Vector3.up * (capsule.Top - capsule.Radius);
                if (HitMath.RaycastCapsule(origin, direction, a, b, capsule.Radius + inflate, out var t) && t <= distance)
                {
                    distance = t;
                    region = capsule.Region;
                }
            }

            return region != HitboxRegion.None;
        }

        /// <summary>
        /// A melee sweep against the capsules of a player in <paramref name="posture"/> at <paramref name="feet"/>, each
        /// inflated by <paramref name="radius"/> (<see cref="HitboxLayout.Sweep"/>): the nearest entry along the segment, or
        /// distance 0 when the segment starts inside an inflated capsule. The inside case (point-blank, players overlap
        /// since they do not collide) follows the look like an entry does (review findings on round 2):
        /// <list type="bullet">
        /// <item>only a capsule whose axis point nearest the eye lies in front of the look counts
        /// (dot(closest - origin, direction) &gt;= 0), so a player behind the attacker is never hit;</item>
        /// <item>its region is the inside capsule whose axis the swept segment passes nearest (a level look at a head
        /// 0.3 m away is a head hit, a swing pitched down at the same player a torso hit), not the first in head, torso,
        /// legs order.</item>
        /// </list>
        /// <paramref name="point"/> is the point on the hit capsule's axis the swing reaches (nearest the swept segment), so
        /// the caller can check the level between the eye and the body (<c>HitboxHistory.Sweep</c>).
        /// </summary>
        public bool Sweep(Posture posture, Vector3 feet, Vector3 origin, Vector3 direction, float length, float radius,
            out HitboxRegion region, out float distance, out Vector3 point)
        {
            region = HitboxRegion.None;
            distance = length;
            point = default;
            var inside = false;
            var insideGap = float.PositiveInfinity;
            var end = origin + direction * length;
            var capsules = posture == Posture.Crouch ? _crouch : _stand;
            foreach (var capsule in capsules)
            {
                var a = feet + Vector3.up * (capsule.Bottom + capsule.Radius);
                var b = feet + Vector3.up * (capsule.Top - capsule.Radius);
                var r = capsule.Radius + radius;
                var closest = HitMath.ClosestPointOnSegment(origin, a, b);
                var toClosest = closest - origin;
                if (toClosest.sqrMagnitude <= r * r)
                {
                    // The segment starts inside (a ray from inside never "enters" it): a hit only in front of the look.
                    if (Vector3.Dot(toClosest, direction) < 0f)
                    {
                        continue;
                    }

                    var gap = HitMath.SegmentDistance(origin, end, a, b, out var onAxis);
                    if (!inside || gap < insideGap)
                    {
                        inside = true;
                        insideGap = gap;
                        region = capsule.Region;
                        distance = 0f;
                        point = onAxis;
                    }

                    continue;
                }

                if (!inside && HitMath.RaycastCapsule(origin, direction, a, b, r, out var t) && t <= distance)
                {
                    distance = t;
                    region = capsule.Region;
                    point = HitMath.ClosestPointOnSegment(origin + direction * t, a, b);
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
            hash = StableHash.Add(hash, Shots.MaxRange);
            hash = StableHash.Add(hash, Shots.ParallaxRadius);
            hash = StableHash.Add(hash, Shots.DirectionToleranceDegrees);
            hash = StableHash.Add(hash, Shots.NearMissMargin);
            hash = StableHash.Add(hash, Shots.InputWindowTicks);
            hash = StableHash.Add(hash, Shots.BufferTimeoutTicks);
            hash = StableHash.Add(hash, Shots.MaxPendingShots);
            return StableHash.Add(hash, Shots.ViewTimeSuspectTicks);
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
