using Game.Net;
using UnityEngine;

namespace Game.Zombies.Server
{
    /// <summary>The level as the zombie motor needs it. Only level geometry: zombies and players never block each other.</summary>
    public interface IZombieLevel
    {
        /// <summary>A free-standing capsule moved along a horizontal direction; the surface normal where it stops.</summary>
        bool Cast(Vector3 bottom, Vector3 top, float radius, Vector3 direction, float distance, out float hitDistance, out Vector3 normal);

        /// <summary>Whether a capsule stands free of the level. <see cref="Cast"/> does not see what it already touches.</summary>
        bool Fits(Vector3 bottom, Vector3 top, float radius);

        /// <summary>The ground below a point.</summary>
        bool Ground(Vector3 from, float depth, out float height);

        bool Blocked(Vector3 from, Vector3 to);
    }

    public sealed class PhysicsZombieLevel : IZombieLevel
    {
        public bool Cast(Vector3 bottom, Vector3 top, float radius, Vector3 direction, float distance, out float hitDistance, out Vector3 normal)
        {
            var any = Physics.CapsuleCast(bottom, top, radius, direction, out var hit, distance, GameLayers.LevelMask,
                QueryTriggerInteraction.Ignore);
            hitDistance = any ? hit.distance : distance;
            normal = any ? hit.normal : Vector3.zero;
            return any;
        }

        public bool Fits(Vector3 bottom, Vector3 top, float radius) =>
            !Physics.CheckCapsule(bottom, top, radius, GameLayers.LevelMask, QueryTriggerInteraction.Ignore);

        public bool Ground(Vector3 from, float depth, out float height)
        {
            var any = Physics.Raycast(from, Vector3.down, out var hit, depth, GameLayers.LevelMask, QueryTriggerInteraction.Ignore);
            height = any ? hit.point.y : from.y;
            return any;
        }

        /// <summary>Sight and blows: whole glass stops them too (ADR 024 W6), a broken pane does not.</summary>
        public bool Blocked(Vector3 from, Vector3 to)
        {
            var way = to - from;
            var distance = way.magnitude;
            return distance > 1e-4f &&
                   Physics.Raycast(from, way / distance, distance, GameLayers.SightMask, QueryTriggerInteraction.Ignore);
        }
    }

    /// <summary>
    /// Moves a zombie one step (ADR 006 Z5): the body above step height slides along walls, then the feet snap to the ground.
    /// A step with no ground within <see cref="MaxDrop"/> is not taken, so zombies stay on their level.
    /// </summary>
    public static class ZombieMotor
    {
        public const float MaxDrop = 0.6f;
        private const float Skin = 0.02f;

        /// <summary>The least room between the body and a wall at a keyframe.</summary>
        private const float Clearance = 0.002f;

        public static Vector3 Move(IZombieLevel level, Vector3 feet, Vector3 step, float radius, float height, float stepHeight)
        {
            step.y = 0f;
            var left = step;
            var at = feet;
            for (var i = 0; i < 3 && left.sqrMagnitude > 1e-8f; i++)
            {
                var distance = left.magnitude;
                var direction = left / distance;
                var bottom = at + Vector3.up * (stepHeight + radius);
                var top = at + Vector3.up * Mathf.Max(stepHeight + radius, height - radius);
                if (!level.Cast(bottom, top, radius, direction, distance + Skin, out var hit, out var normal))
                {
                    at += left;
                    break;
                }

                var free = Mathf.Clamp(hit - Skin, 0f, distance);
                at += direction * free;
                normal.y = 0f;
                if (normal.sqrMagnitude < 1e-6f)
                {
                    break;
                }

                normal.Normalize();
                left = direction * (distance - free);
                left -= normal * Mathf.Min(0f, Vector3.Dot(left, normal));
            }

            if (level.Ground(at + Vector3.up * (stepHeight + 0.05f), stepHeight + 0.05f + MaxDrop, out var y))
            {
                at.y = y;
                return at;
            }

            return feet;
        }

        /// <summary>
        /// <see cref="Move"/>, ending on the pose grid. Rounding can push the body into a wall that is not parallel to the
        /// grid, and a cast does not see a wall the body already touches: the zombie would walk through it. So a step ends
        /// on the nearest grid point where the body stands free, or is not taken. That also keeps it off ledges it could
        /// not climb back up.
        /// </summary>
        public static Vector3 MoveOnGrid(IZombieLevel level, Vector3 feet, Vector3 step, float radius, float height, float stepHeight)
        {
            var to = Move(level, feet, step, radius, height, stepHeight);
            var grid = PoseQuantization.ToGrid(to);
            var rounded = PoseQuantization.FromGrid(grid);
            if (Fits(level, rounded, radius, height, stepHeight))
            {
                return rounded;
            }

            var best = feet;
            var nearest = float.PositiveInfinity;
            for (var x = -1; x <= 1; x++)
            {
                for (var z = -1; z <= 1; z++)
                {
                    var at = PoseQuantization.FromGrid(new Vector3Int(grid.x + x, grid.y, grid.z + z));
                    var distance = (at - to).sqrMagnitude;
                    if (distance < nearest && (x != 0 || z != 0) && Fits(level, at, radius, height, stepHeight))
                    {
                        nearest = distance;
                        best = at;
                    }
                }
            }

            // One that already stands in something (it was put there) may walk out.
            return nearest < float.PositiveInfinity || Fits(level, feet, radius, height, stepHeight) ? best : rounded;
        }

        private static bool Fits(IZombieLevel level, Vector3 feet, float radius, float height, float stepHeight)
        {
            var bottom = stepHeight + radius + Clearance;
            return level.Fits(feet + Vector3.up * bottom, feet + Vector3.up * Mathf.Max(bottom, height - radius), radius + Clearance);
        }
    }
}
