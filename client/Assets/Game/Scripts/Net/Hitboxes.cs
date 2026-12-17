using UnityEngine;

namespace Game.Net
{
    /// <summary>Body region of a player hitbox (the Phase 3 damage model maps it to a weapon multiplier).</summary>
    public enum HitboxRegion : byte
    {
        None = 0,
        Head = 1,
        Torso = 2,
        Legs = 3,

        /// <summary>Crowd bodies only (ADR 006); players have no arm hitboxes.</summary>
        Arms = 4,
    }

    /// <summary>
    /// Where a hitbox owner stood at one tick: feet position, facing (degrees around +Y), pitch (degrees, positive down)
    /// and posture. The server records exactly the dequantized broadcast values (<see cref="PoseQuantization.Dequantize"/>),
    /// so a rewind equals what the client drew. The posture picks the hitbox capsules and eye height (step S9); pitch is
    /// kept for the aim pose, the capsules do not use it (they are vertical, so yaw does not matter either).
    /// </summary>
    public struct HitboxPose
    {
        public int EntityId;
        public Vector3 Feet;
        public float Yaw;
        public float Pitch;

        /// <summary>Picks the hitbox capsules (<see cref="HitboxLayoutSettings.Capsules"/>); Prone is reserved and uses Stand's.</summary>
        public Posture Posture;

        /// <summary>Which shapes: 0 = a player (the posture's capsules), else a crowd body in one stance (<see cref="HitBodies"/>).</summary>
        public byte Body;

        /// <summary>Crowd bodies: bit n = part n is gone and cannot be hit (ADR 006).</summary>
        public ushort Missing;

        /// <summary>The pose the server records for a broadcast entry (the same values the client stores).</summary>
        public static HitboxPose FromSample(int entityId, in PoseSample sample) => new HitboxPose
        {
            EntityId = entityId,
            Feet = sample.Feet,
            Yaw = sample.Yaw,
            Pitch = sample.Pitch,
            Posture = sample.Posture,
        };
    }

    /// <summary>Result of a hitbox raycast. <see cref="Region"/> is <see cref="HitboxRegion.None"/> for a miss.</summary>
    public struct HitboxHit
    {
        public int EntityId;
        public HitboxRegion Region;

        /// <summary>Crowd bodies: the part that was hit (<see cref="BodyCapsule.Part"/>); 0 for a player.</summary>
        public byte Part;
        public float Distance;

        /// <summary>
        /// Rays and swings that start inside the body (<see cref="Distance"/> 0): how far they pass from the capsule's axis,
        /// to choose between bodies. Infinite for the others.
        /// </summary>
        public float InsideGap;

        public bool IsHit => Region != HitboxRegion.None;

        public static HitboxHit Miss => new HitboxHit { EntityId = -1, InsideGap = float.PositiveInfinity };

        /// <summary>
        /// Whether this hit comes before <paramref name="other"/>: nearer, or for two bodies the ray starts inside the one
        /// it passes closer to the middle of. The same answer in any order, so client and server pick the same body.
        /// </summary>
        public bool Beats(in HitboxHit other) =>
            IsHit && (!other.IsHit || Distance < other.Distance ||
                      (Distance <= other.Distance && InsideGap < other.InsideGap));
    }

    /// <summary>A vertical capsule relative to the feet, given by its total extent (bottom and top include the radius).</summary>
    public readonly struct HitCapsule
    {
        public readonly HitboxRegion Region;
        public readonly float Bottom;
        public readonly float Top;
        public readonly float Radius;

        public HitCapsule(HitboxRegion region, float bottom, float top, float radius)
        {
            Region = region;
            Bottom = bottom;
            Top = top;
            Radius = radius;
        }
    }

    /// <summary>
    /// The three player hitboxes (head, torso, legs) and the eye height, and the ray test against them. The client
    /// uses it to decide what it believes it hit; the server uses the same shapes on rewound poses
    /// (<c>Game.Net.Server.HitboxHistory</c>). All capsules are vertical, so the result does not depend on yaw.
    /// The values come from <see cref="Active"/>: the <see cref="HitboxLayoutDefinition"/> asset that the bootstrap
    /// installs at start-up on server and clients alike (<see cref="HitboxLayoutSettings.Default"/> until then and in
    /// tests). The capsules and eye height follow the pose's posture (ADR 003 step S9).
    /// </summary>
    public static class HitboxLayout
    {
        /// <summary>The layout in use by this process. Set once at start-up, before any player spawns.</summary>
        public static HitboxLayoutSettings Active { get; private set; } = HitboxLayoutSettings.Default;

        /// <summary>Installs <paramref name="layout"/> (null restores <see cref="HitboxLayoutSettings.Default"/>).</summary>
        public static void SetActive(HitboxLayoutSettings layout) => Active = layout ?? HitboxLayoutSettings.Default;

        /// <summary>Shots of a standing player start this far above its feet.</summary>
        public static float EyeHeight => Active.EyeHeight(Posture.Stand);

        /// <summary>Where shots of a player in <paramref name="posture"/> at <paramref name="feet"/> start (ADR 003, D5).</summary>
        public static Vector3 Eye(Vector3 feet, Posture posture) => feet + Vector3.up * Active.EyeHeight(posture);

        /// <summary>The centre of the torso capsule of <paramref name="pose"/> (what bots aim at).</summary>
        public static Vector3 TorsoCentre(in HitboxPose pose)
        {
            var torso = Active.Values(pose.Posture).Torso;
            return pose.Feet + Vector3.up * ((torso.Bottom + torso.Top) * 0.5f);
        }

        /// <summary>Nearest hitbox of a player at <paramref name="pose"/> (its posture's capsules) along the ray, if any.</summary>
        /// <param name="direction">Normalised.</param>
        /// <param name="inflate">Added to every capsule's radius (the server's near-miss test); 0 = the hitboxes.</param>
        public static bool Raycast(in HitboxPose pose, Vector3 origin, Vector3 direction, float maxDistance,
            out HitboxRegion region, out float distance, float inflate = 0f) =>
            Active.Raycast(pose.Posture, pose.Feet, origin, direction, maxDistance, out region, out distance, inflate);

        /// <summary>
        /// A melee sweep (ADR 005 W7): the segment from <paramref name="origin"/> along <paramref name="direction"/> for
        /// <paramref name="length"/> against the pose's capsules inflated by <paramref name="radius"/>. A segment that
        /// starts inside an inflated capsule hits it at distance 0 (point-blank swings), but only a capsule in front of the
        /// look, and then the region whose axis the swept segment passes nearest (<see cref="HitboxLayoutSettings.Sweep"/>).
        /// <paramref name="point"/> is the point on the hit capsule's axis the swing reaches (the server checks the level
        /// between the eye and it).
        /// </summary>
        public static bool Sweep(in HitboxPose pose, Vector3 origin, Vector3 direction, float length, float radius,
            out HitboxRegion region, out float distance, out Vector3 point) =>
            Active.Sweep(pose.Posture, pose.Feet, origin, direction, length, radius, out region, out distance, out point);

        /// <summary>
        /// <see cref="Raycast(in HitboxPose, Vector3, Vector3, float, out HitboxRegion, out float, float)"/> for any body:
        /// a player by its posture, a crowd member by its stance and missing parts (ADR 006 Z4).
        /// </summary>
        public static bool Raycast(in HitboxPose pose, Vector3 origin, Vector3 direction, float maxDistance,
            out HitboxHit hit, float inflate = 0f)
        {
            if (pose.Body != HitBodies.Player)
            {
                hit = HitboxHit.Miss;
                var shapes = HitBodies.Get(pose.Body);
                return shapes != null && shapes.Raycast(pose, origin, direction, maxDistance, inflate, out hit);
            }

            var any = Active.Raycast(pose.Posture, pose.Feet, origin, direction, maxDistance, out var region, out var distance,
                out var gap, inflate);
            hit = any
                ? new HitboxHit { EntityId = pose.EntityId, Region = region, Distance = distance, InsideGap = gap }
                : HitboxHit.Miss;
            return any;
        }

        /// <summary>The melee sweep for any body (see the raycast above).</summary>
        public static bool Sweep(in HitboxPose pose, Vector3 origin, Vector3 direction, float length, float radius,
            out HitboxHit hit, out Vector3 point)
        {
            if (pose.Body != HitBodies.Player)
            {
                hit = HitboxHit.Miss;
                point = default;
                var shapes = HitBodies.Get(pose.Body);
                return shapes != null && shapes.Sweep(pose, origin, direction, length, radius, out hit, out point);
            }

            var any = Active.Sweep(pose.Posture, pose.Feet, origin, direction, length, radius, out var region, out var distance,
                out point, out var gap);
            hit = any
                ? new HitboxHit { EntityId = pose.EntityId, Region = region, Distance = distance, InsideGap = gap }
                : HitboxHit.Miss;
            return any;
        }

        // Statics survive play-mode restarts when domain reload is off.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Active = HitboxLayoutSettings.Default;
    }

    /// <summary>
    /// The capsule rules of shots and melee sweeps (ADR 005 W7, its round 2 review): the nearest entry along the segment, or
    /// distance 0 when it starts inside an inflated capsule that lies in front of the look; among several such capsules
    /// the one whose axis the segment passes nearest. Feed it every capsule of one body.
    /// </summary>
    internal struct CapsuleSweep
    {
        private readonly Vector3 _origin;
        private readonly Vector3 _direction;
        private readonly Vector3 _end;
        private readonly float _radius;
        private bool _inside;

        /// <summary>Of the best capsule when the segment starts inside it, else infinite.</summary>
        public float InsideGap;

        /// <summary>Of the best capsule so far (the length before any).</summary>
        public float Distance;

        /// <summary>The point on the best capsule's axis that the swing reaches.</summary>
        public Vector3 Point;

        public CapsuleSweep(Vector3 origin, Vector3 direction, float length, float radius)
        {
            _origin = origin;
            _direction = direction;
            _end = origin + direction * length;
            _radius = radius;
            _inside = false;
            InsideGap = float.PositiveInfinity;
            Distance = length;
            Point = default;
        }

        /// <summary>True when the capsule a-b becomes the best one.</summary>
        public bool Test(Vector3 a, Vector3 b, float capsuleRadius)
        {
            var r = capsuleRadius + _radius;
            var toClosest = HitMath.ClosestPointOnSegment(_origin, a, b) - _origin;
            if (toClosest.sqrMagnitude <= r * r)
            {
                // The segment starts inside (a ray from inside never "enters" it): a hit only in front of the look.
                if (Vector3.Dot(toClosest, _direction) < 0f)
                {
                    return false;
                }

                var gap = HitMath.SegmentDistance(_origin, _end, a, b, out var onAxis);
                if (_inside && gap >= InsideGap)
                {
                    return false;
                }

                _inside = true;
                InsideGap = gap;
                Distance = 0f;
                Point = onAxis;
                return true;
            }

            if (_inside || !HitMath.RaycastCapsule(_origin, _direction, a, b, r, out var t) || t > Distance)
            {
                return false;
            }

            Distance = t;
            Point = HitMath.ClosestPointOnSegment(_origin + _direction * t, a, b);
            return true;
        }
    }

    /// <summary>Ray tests against simple shapes. Rays that start inside a shape do not hit it.</summary>
    public static class HitMath
    {
        /// <summary>Entry distance of a ray into the capsule with segment a-b and radius r.</summary>
        /// <param name="direction">Normalised.</param>
        public static bool RaycastCapsule(Vector3 origin, Vector3 direction, Vector3 a, Vector3 b, float radius,
            out float distance)
        {
            // A capsule is the union of a finite cylinder and two end spheres, so its entry point is the nearest
            // of the cylinder-side entry (if it lies between the ends) and the two sphere entries.
            distance = float.PositiveInfinity;
            var ba = b - a;
            var oa = origin - a;
            var baba = Vector3.Dot(ba, ba);
            var bard = Vector3.Dot(ba, direction);
            var baoa = Vector3.Dot(ba, oa);
            var cylinderA = baba - bard * bard; // 0 when the ray runs along the axis
            if (cylinderA > 1e-8f)
            {
                var cylinderB = baba * Vector3.Dot(oa, direction) - baoa * bard;
                var cylinderC = baba * Vector3.Dot(oa, oa) - baoa * baoa - radius * radius * baba;
                var h = cylinderB * cylinderB - cylinderA * cylinderC;
                if (h < 0f)
                {
                    return false; // misses the infinite cylinder, and the end spheres lie inside it
                }

                var t = (-cylinderB - Mathf.Sqrt(h)) / cylinderA;
                var y = baoa + t * bard; // position along the axis, scaled by |ba|^2
                if (t >= 0f && y > 0f && y < baba)
                {
                    distance = t;
                }
            }

            if (RaycastSphere(origin, direction, a, radius, out var ta) && ta < distance)
            {
                distance = ta;
            }

            if (RaycastSphere(origin, direction, b, radius, out var tb) && tb < distance)
            {
                distance = tb;
            }

            return !float.IsPositiveInfinity(distance);
        }

        /// <summary>Distance from <paramref name="point"/> to the segment a-b.</summary>
        public static float DistanceToSegment(Vector3 point, Vector3 a, Vector3 b) =>
            Vector3.Distance(point, ClosestPointOnSegment(point, a, b));

        /// <summary>The point of the segment a-b nearest to <paramref name="point"/>.</summary>
        public static Vector3 ClosestPointOnSegment(Vector3 point, Vector3 a, Vector3 b)
        {
            var ab = b - a;
            var lengthSquared = Vector3.Dot(ab, ab);
            var t = lengthSquared > 1e-12f ? Mathf.Clamp01(Vector3.Dot(point - a, ab) / lengthSquared) : 0f;
            return a + ab * t;
        }

        /// <summary>
        /// The shortest distance between the segments p1-q1 and p2-q2, and the point of p2-q2 where it is reached
        /// (Ericson, Real-Time Collision Detection 5.1.9; degenerate segments are points).
        /// </summary>
        public static float SegmentDistance(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2, out Vector3 onSecond)
        {
            const float epsilon = 1e-12f;
            var d1 = q1 - p1;
            var d2 = q2 - p2;
            var r = p1 - p2;
            var a = Vector3.Dot(d1, d1);
            var e = Vector3.Dot(d2, d2);
            var f = Vector3.Dot(d2, r);
            float s, t;
            if (a <= epsilon && e <= epsilon)
            {
                onSecond = p2;
                return Vector3.Distance(p1, p2);
            }

            if (a <= epsilon)
            {
                s = 0f;
                t = Mathf.Clamp01(f / e);
            }
            else
            {
                var c = Vector3.Dot(d1, r);
                if (e <= epsilon)
                {
                    t = 0f;
                    s = Mathf.Clamp01(-c / a);
                }
                else
                {
                    var b = Vector3.Dot(d1, d2);
                    var denominator = a * e - b * b;
                    s = denominator > epsilon ? Mathf.Clamp01((b * f - c * e) / denominator) : 0f;
                    t = (b * s + f) / e;
                    if (t < 0f)
                    {
                        t = 0f;
                        s = Mathf.Clamp01(-c / a);
                    }
                    else if (t > 1f)
                    {
                        t = 1f;
                        s = Mathf.Clamp01((b - c) / a);
                    }
                }
            }

            onSecond = p2 + d2 * t;
            return Vector3.Distance(p1 + d1 * s, onSecond);
        }

        public static bool RaycastSphere(Vector3 origin, Vector3 direction, Vector3 centre, float radius,
            out float distance)
        {
            var oc = origin - centre;
            var b = Vector3.Dot(oc, direction);
            var c = Vector3.Dot(oc, oc) - radius * radius;
            var h = b * b - c;
            distance = h < 0f ? -1f : -b - Mathf.Sqrt(h);
            return distance >= 0f;
        }
    }
}
