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
    }

    /// <summary>Where a hitbox owner stood at one tick: feet position and facing (degrees around +Y).</summary>
    public struct HitboxPose
    {
        public int EntityId;
        public Vector3 Feet;
        public float Yaw;
    }

    /// <summary>Result of a hitbox raycast. <see cref="Region"/> is <see cref="HitboxRegion.None"/> for a miss.</summary>
    public struct HitboxHit
    {
        public int EntityId;
        public HitboxRegion Region;
        public float Distance;

        public bool IsHit => Region != HitboxRegion.None;

        public static HitboxHit Miss => new HitboxHit { EntityId = -1 };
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
    /// The three player hitboxes (head, torso, legs) for the 1.8 m grey-box capsule, and the ray test against them.
    /// The client uses it to decide what it believes it hit; the server uses the same shapes on rewound poses
    /// (<c>Game.Net.Server.HitboxHistory</c>). All capsules are vertical, so the result does not depend on yaw.
    /// </summary>
    /// <remarks>Grey-box values. They move to the character definition with the Phase 3 damage model.</remarks>
    public static class HitboxLayout
    {
        /// <summary>Shots start this far above the shooter's feet.</summary>
        public const float EyeHeight = 1.6f;

        public static readonly HitCapsule[] Capsules =
        {
            new HitCapsule(HitboxRegion.Head, 1.52f, 1.80f, 0.13f),
            new HitCapsule(HitboxRegion.Torso, 0.90f, 1.52f, 0.25f),
            new HitCapsule(HitboxRegion.Legs, 0.00f, 0.90f, 0.20f),
        };

        /// <summary>Nearest hitbox of a player standing at <paramref name="feet"/> along the ray, if any.</summary>
        /// <param name="direction">Normalised.</param>
        public static bool Raycast(Vector3 feet, Vector3 origin, Vector3 direction, float maxDistance,
            out HitboxRegion region, out float distance)
        {
            region = HitboxRegion.None;
            distance = maxDistance;
            foreach (var capsule in Capsules)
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
