using System.Collections.Generic;
using Game.Player;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// Test body (ADR 003 step S8): flat ground at y = 0 like <see cref="FlatGround"/>, plus a ceiling of
    /// <see cref="CeilingHeight"/> wherever <see cref="IsUnderCeiling"/> says so. The ceiling only limits
    /// <see cref="CanOccupy"/> (the stand-up check), not movement, so crouched players walk under it and out again. It
    /// records the shapes it was given, so tests can check that a step sets the state's capsule first.
    /// Step S12 adds level <see cref="Boxes"/> (axis-aligned, standing on the ground or floating): rays hit them (like
    /// Unity's raycast, not a box the ray starts inside), a capsule overlapping one does not fit, the ground under the feet
    /// is the highest box top within a step of them, and a box higher than a step stops horizontal moves into it (moves
    /// away from it are free, so a player that dropped off its edge never sticks). Without boxes every move is exactly
    /// <see cref="FlatGround"/>'s.
    /// </summary>
    public sealed class FakeCeilingBody : IMotorBody
    {
        public float CeilingHeight = 1.3f;

        /// <summary>Default: under the ceiling for 0 &lt;= x &lt; 10 (a tunnel along z).</summary>
        public System.Func<Vector3, bool> IsUnderCeiling = feet => feet.x >= 0f && feet.x < 10f;

        /// <summary>Level boxes (step S12): vault obstacles, walls, slabs.</summary>
        public readonly List<Bounds> Boxes = new List<Bounds>();

        /// <summary>The highest ledge a move climbs (the CharacterController's step offset), metres.</summary>
        public const float StepOffset = 0.35f;

        /// <summary>The fit check's capsule starts this far above the feet (the controller's skin width), metres.</summary>
        public const float Skin = 0.01f;

        /// <summary>
        /// A grounded move ends this far above the ground (review round 4: a real CharacterController rests up to its skin
        /// width above the floor, so the vault must measure heights from the ground, not from the feet). 0 = exactly on it.
        /// </summary>
        public float RestHeight;

        /// <summary>Every <see cref="SetShape"/> call (height, radius), in order. Off unless <see cref="RecordShapes"/>.</summary>
        public readonly List<Vector2> Shapes = new List<Vector2>();

        public bool RecordShapes;
        public int StandUpChecks;
        public int BlockedStandUps;
        public int Moves;
        public int Teleports;

        /// <summary>The height of the newest shape (the controller's capsule).</summary>
        public float Height { get; private set; }

        public float Radius { get; private set; } = 0.35f;

        /// <summary>Where the newest <see cref="Teleport"/> put the body.</summary>
        public Vector3 LastTeleport { get; private set; }

        /// <summary>A box from its ground footprint centre (feet level), size and the ground height it stands on.</summary>
        public FakeCeilingBody AddBox(Vector3 baseCentre, Vector3 size)
        {
            Boxes.Add(new Bounds(baseCentre + Vector3.up * (size.y / 2f), size));
            return this;
        }

        public Vector3 Move(Vector3 from, Vector3 displacement, out bool grounded)
        {
            Moves++;
            if (Boxes.Count == 0 && RestHeight == 0f)
            {
                return FlatGround.Instance.Move(from, displacement, out grounded);
            }

            var to = from + displacement;
            foreach (var box in Boxes)
            {
                var wall = box.max.y > from.y - RestHeight + StepOffset && box.min.y < from.y + Mathf.Max(Height, 0.1f);
                if (wall)
                {
                    var after = HorizontalDistance(to, box);
                    if (after < Radius && after < HorizontalDistance(from, box))
                    {
                        to.x = from.x;
                        to.z = from.z;
                        break;
                    }
                }
            }

            var ground = 0f;
            foreach (var box in Boxes)
            {
                if (to.x >= box.min.x && to.x <= box.max.x && to.z >= box.min.z && to.z <= box.max.z &&
                    box.max.y <= from.y - RestHeight + StepOffset + 1e-4f && box.max.y > ground)
                {
                    ground = box.max.y;
                }
            }

            grounded = to.y <= ground + RestHeight;
            if (grounded)
            {
                to.y = ground + RestHeight;
            }

            return to;
        }

        public void SetShape(float height, float radius)
        {
            Height = height;
            Radius = radius;
            if (RecordShapes)
            {
                Shapes.Add(new Vector2(height, radius));
            }
        }

        public bool CanOccupy(Vector3 feet, float height, float radius)
        {
            StandUpChecks++;
            var fits = (!IsUnderCeiling(feet) || feet.y + height <= CeilingHeight) && !OverlapsBox(feet, height, radius);
            if (!fits)
            {
                BlockedStandUps++;
            }

            return fits;
        }

        public bool Raycast(Vector3 origin, Vector3 direction, float distance, out float hitDistance)
        {
            var found = FlatGround.RaycastGround(origin, direction, distance, out hitDistance);
            foreach (var box in Boxes)
            {
                if (RayBox(box, origin, direction, out var t) && t <= distance && (!found || t < hitDistance))
                {
                    hitDistance = t;
                    found = true;
                }
            }

            return found;
        }

        public void Teleport(Vector3 position)
        {
            Teleports++;
            LastTeleport = position;
        }

        /// <summary>A vertical capsule standing on <paramref name="feet"/> overlaps a box (exact for a vertical segment and an AABB).</summary>
        private bool OverlapsBox(Vector3 feet, float height, float radius)
        {
            var bottom = feet.y + radius + Skin; // like CharacterControllerBody: the ground under the feet never counts
            var top = feet.y + Mathf.Max(height - radius, radius);
            foreach (var box in Boxes)
            {
                var h = HorizontalDistance(feet, box);
                var v = Mathf.Max(0f, Mathf.Max(box.min.y - top, bottom - box.max.y));
                if (h * h + v * v < radius * radius - 1e-6f)
                {
                    return true;
                }
            }

            return false;
        }

        private static float HorizontalDistance(Vector3 p, Bounds box)
        {
            var dx = Mathf.Max(0f, Mathf.Max(box.min.x - p.x, p.x - box.max.x));
            var dz = Mathf.Max(0f, Mathf.Max(box.min.z - p.z, p.z - box.max.z));
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>Slab test; like Unity's raycast, a ray that starts inside the box does not hit it.</summary>
        private static bool RayBox(Bounds box, Vector3 origin, Vector3 direction, out float t)
        {
            t = 0f;
            float enter = float.NegativeInfinity, exit = float.PositiveInfinity;
            for (var axis = 0; axis < 3; axis++)
            {
                float o = origin[axis], d = direction[axis], min = box.min[axis], max = box.max[axis];
                if (Mathf.Abs(d) < 1e-9f)
                {
                    if (o < min || o > max)
                    {
                        return false;
                    }

                    continue;
                }

                var t1 = (min - o) / d;
                var t2 = (max - o) / d;
                if (t1 > t2)
                {
                    (t1, t2) = (t2, t1);
                }

                enter = Mathf.Max(enter, t1);
                exit = Mathf.Min(exit, t2);
            }

            if (exit < enter || enter < 0f)
            {
                return false; // missed, or started inside (or behind)
            }

            t = enter;
            return true;
        }
    }
}
