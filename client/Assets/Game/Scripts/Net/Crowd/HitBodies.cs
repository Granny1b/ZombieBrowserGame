using System;
using UnityEngine;

namespace Game.Net
{
    /// <summary>
    /// One hit capsule of a non-player body in the body's own space (feet at the origin, facing +Z): the segment
    /// <see cref="A"/>-<see cref="B"/> thickened by <see cref="Radius"/>. <see cref="Part"/> is the body's own part index
    /// (bit <see cref="Part"/> of <see cref="HitboxPose.Missing"/> removes it).
    /// </summary>
    public readonly struct BodyCapsule
    {
        public readonly byte Part;
        public readonly HitboxRegion Region;
        public readonly Vector3 A;
        public readonly Vector3 B;
        public readonly float Radius;

        public BodyCapsule(byte part, HitboxRegion region, Vector3 a, Vector3 b, float radius)
        {
            Part = part;
            Region = region;
            A = a;
            B = b;
            Radius = radius;
        }

        public Vector3 Centre => (A + B) * 0.5f;
    }

    /// <summary>
    /// The hit capsules of one body kind (a zombie in one stance; ADR 006 Z4). Like the player layout it is pure maths on
    /// a recorded pose, used by the client's aim and by the server's rewind with the same values. The capsules turn with
    /// the pose's yaw; parts in the pose's missing mask are skipped. A yaw-independent bounding sphere comes first, so a
    /// ray that passes a crowd costs one test per body.
    /// </summary>
    public sealed class HitBodyShapes
    {
        private readonly BodyCapsule[] _capsules;
        private readonly float _boundHeight; // the sphere's centre, above the feet
        private readonly float _boundRadius;

        public HitBodyShapes(BodyCapsule[] capsules)
        {
            _capsules = capsules ?? throw new ArgumentNullException(nameof(capsules));
            var low = float.PositiveInfinity;
            var high = float.NegativeInfinity;
            foreach (var c in capsules)
            {
                low = Mathf.Min(low, Mathf.Min(c.A.y, c.B.y) - c.Radius);
                high = Mathf.Max(high, Mathf.Max(c.A.y, c.B.y) + c.Radius);
            }

            _boundHeight = capsules.Length > 0 ? (low + high) * 0.5f : 0f;
            var centre = new Vector3(0f, _boundHeight, 0f);
            foreach (var c in capsules)
            {
                _boundRadius = Mathf.Max(_boundRadius, Vector3.Distance(c.A, centre) + c.Radius);
                _boundRadius = Mathf.Max(_boundRadius, Vector3.Distance(c.B, centre) + c.Radius);
            }
        }

        public int Count => _capsules.Length;

        public BodyCapsule this[int index] => _capsules[index];

        /// <summary>The world-space centre of the first capsule of <paramref name="part"/> (what bots aim at).</summary>
        public bool TryGetCentre(in HitboxPose pose, int part, out Vector3 centre)
        {
            foreach (var c in _capsules)
            {
                if (c.Part == part && !IsMissing(pose.Missing, part))
                {
                    centre = pose.Feet + Quaternion.Euler(0f, pose.Yaw, 0f) * c.Centre;
                    return true;
                }
            }

            centre = pose.Feet;
            return false;
        }

        /// <summary>Nearest present capsule along the ray (<see cref="HitboxLayout.Raycast(in HitboxPose, Vector3, Vector3, float, out HitboxHit, float)"/>).</summary>
        public bool Raycast(in HitboxPose pose, Vector3 origin, Vector3 direction, float maxDistance, float inflate,
            out HitboxHit hit)
        {
            hit = HitboxHit.Miss;
            if (!NearBound(pose.Feet, origin, direction, maxDistance, inflate))
            {
                return false;
            }

            ToLocal(pose, ref origin, ref direction);
            var nearest = maxDistance;
            foreach (var c in _capsules)
            {
                if (!IsMissing(pose.Missing, c.Part) &&
                    HitMath.RaycastCapsule(origin, direction, c.A, c.B, c.Radius + inflate, out var t) && t <= nearest)
                {
                    nearest = t;
                    hit = new HitboxHit { EntityId = pose.EntityId, Region = c.Region, Part = c.Part, Distance = t };
                }
            }

            return hit.IsHit;
        }

        /// <summary>A melee sweep by the same rules as the player layout's (<see cref="CapsuleSweep"/>).</summary>
        public bool Sweep(in HitboxPose pose, Vector3 origin, Vector3 direction, float length, float radius,
            out HitboxHit hit, out Vector3 point)
        {
            hit = HitboxHit.Miss;
            point = default;
            if (!NearBound(pose.Feet, origin, direction, length, radius))
            {
                return false;
            }

            ToLocal(pose, ref origin, ref direction);
            var sweep = new CapsuleSweep(origin, direction, length, radius);
            foreach (var c in _capsules)
            {
                if (!IsMissing(pose.Missing, c.Part) && sweep.Test(c.A, c.B, c.Radius))
                {
                    hit = new HitboxHit { EntityId = pose.EntityId, Region = c.Region, Part = c.Part };
                }
            }

            if (!hit.IsHit)
            {
                return false;
            }

            hit.Distance = sweep.Distance;
            hit.InsideGap = sweep.InsideGap;
            point = pose.Feet + Quaternion.Euler(0f, pose.Yaw, 0f) * sweep.Point;
            return true;
        }

        public static bool IsMissing(ushort missing, int part) => (missing >> part & 1) != 0;

        private bool NearBound(Vector3 feet, Vector3 origin, Vector3 direction, float length, float inflate)
        {
            var toCentre = new Vector3(feet.x, feet.y + _boundHeight, feet.z) - origin;
            var along = Mathf.Clamp(Vector3.Dot(toCentre, direction), 0f, length);
            var reach = _boundRadius + inflate;
            return (toCentre - direction * along).sqrMagnitude <= reach * reach;
        }

        private static void ToLocal(in HitboxPose pose, ref Vector3 origin, ref Vector3 direction)
        {
            var radians = pose.Yaw * Mathf.Deg2Rad;
            var sin = Mathf.Sin(radians);
            var cos = Mathf.Cos(radians);
            var o = origin - pose.Feet;
            origin = new Vector3(o.x * cos - o.z * sin, o.y, o.x * sin + o.z * cos);
            direction = new Vector3(direction.x * cos - direction.z * sin, direction.y,
                direction.x * sin + direction.z * cos);
        }
    }

    /// <summary>
    /// The shapes behind <see cref="HitboxPose.Body"/>. 0 is a player (<see cref="HitboxLayout"/>); every other number is
    /// registered by the content that owns it (the zombie catalog), with the same values on server and clients.
    /// </summary>
    public static class HitBodies
    {
        public const byte Player = 0;

        private static readonly HitBodyShapes[] Shapes = new HitBodyShapes[256];

        public static void Set(byte body, HitBodyShapes shapes)
        {
            if (body == Player)
            {
                throw new ArgumentException("Body 0 is the player layout.", nameof(body));
            }

            Shapes[body] = shapes;
        }

        /// <summary>The shapes of <paramref name="body"/>, or null (then it cannot be hit).</summary>
        public static HitBodyShapes Get(byte body) => Shapes[body];

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Array.Clear(Shapes, 0, Shapes.Length);
    }
}
