using Game.Net;
using UnityEngine;

namespace Game.Zombies.Server
{
    /// <summary>The level as the zombie motor needs it. Only level geometry: zombies and players never block each other.</summary>
    public interface IZombieLevel
    {
        /// <summary>A free-standing capsule moved along a horizontal direction; the surface normal where it stops.</summary>
        bool Cast(Vector3 bottom, Vector3 top, float radius, Vector3 direction, float distance, out float hitDistance, out Vector3 normal);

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

        public bool Ground(Vector3 from, float depth, out float height)
        {
            var any = Physics.Raycast(from, Vector3.down, out var hit, depth, GameLayers.LevelMask, QueryTriggerInteraction.Ignore);
            height = any ? hit.point.y : from.y;
            return any;
        }

        public bool Blocked(Vector3 from, Vector3 to)
        {
            var way = to - from;
            var distance = way.magnitude;
            return distance > 1e-4f &&
                   PhysicsLevelRaycaster.Instance.Raycast(from, way / distance, distance, out _);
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
    }
}
