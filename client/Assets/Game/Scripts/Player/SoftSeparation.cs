using System.Collections.Generic;
using UnityEngine;

namespace Game.Player
{
    /// <summary>Another player as soft separation sees it: its id and its feet at the start of the tick.</summary>
    public struct SoftSeparationNeighbour
    {
        public int Id;
        public Vector3 Feet;

        public SoftSeparationNeighbour(int id, Vector3 feet)
        {
            Id = id;
            Feet = feet;
        }
    }

    /// <summary>
    /// Soft player separation (ADR 004): players do not collide with each other (Player x Player is off in the layer
    /// matrix); instead the server pushes overlapping players apart at a capped speed. Pure maths: the server calls
    /// it for every player with the poses all players had at the start of the tick, so the result does not depend on
    /// the order in which it simulates them, and passes the result to
    /// <see cref="PlayerMotorSimulation.Step(in Game.Net.MotorState,in Game.Net.PlayerInput,float,in PlayerMotorSettings,IMotorBody,Vector3)"/>,
    /// which moves it through the body (so a push never goes through a wall).
    /// The owner does not predict it (ADR 004 step 1): it is corrected by at most about push speed x round trip.
    /// </summary>
    public static class SoftSeparation
    {
        /// <summary>Below this horizontal distance (metres) two players count as stacked; see <see cref="TieBreakDirection"/>.</summary>
        public const float StackedDistance = 1e-3f;

        /// <summary>
        /// The push velocity (m/s, horizontal, y = 0) of the player <paramref name="selfId"/> at
        /// <paramref name="selfFeet"/>. Each neighbour within <see cref="PlayerMotorSettings.PushRadius"/> (and within
        /// <see cref="PlayerMotorSettings.PushHeightRange"/> in height) pushes straight away from itself with weight
        /// 1 - distance / radius; the sum times <see cref="PlayerMotorSettings.MaxPushSpeed"/> is capped at that speed.
        /// For two players the pushes are exactly opposite. Entries with <paramref name="selfId"/> are skipped.
        /// </summary>
        public static Vector3 Compute(Vector3 selfFeet, int selfId, IReadOnlyList<SoftSeparationNeighbour> neighbours,
            in PlayerMotorSettings settings)
        {
            var radius = settings.PushRadius;
            var maxSpeed = settings.MaxPushSpeed;
            if (neighbours == null || neighbours.Count == 0 || !(radius > 0f) || !(maxSpeed > 0f))
            {
                return Vector3.zero;
            }

            var sumX = 0f;
            var sumZ = 0f;
            var radiusSquared = radius * radius;
            for (var i = 0; i < neighbours.Count; i++)
            {
                var other = neighbours[i];
                if (other.Id == selfId || Mathf.Abs(selfFeet.y - other.Feet.y) >= settings.PushHeightRange)
                {
                    continue;
                }

                var dx = selfFeet.x - other.Feet.x;
                var dz = selfFeet.z - other.Feet.z;
                var distanceSquared = dx * dx + dz * dz;
                if (distanceSquared >= radiusSquared)
                {
                    continue;
                }

                var distance = Mathf.Sqrt(distanceSquared);
                float dirX, dirZ;
                if (distance < StackedDistance)
                {
                    var tie = TieBreakDirection(selfId, other.Id);
                    dirX = tie.x;
                    dirZ = tie.y;
                }
                else
                {
                    dirX = dx / distance;
                    dirZ = dz / distance;
                }

                var weight = 1f - distance / radius;
                sumX += dirX * weight;
                sumZ += dirZ * weight;
            }

            var pushX = sumX * maxSpeed;
            var pushZ = sumZ * maxSpeed;
            var speedSquared = pushX * pushX + pushZ * pushZ;
            if (speedSquared > maxSpeed * maxSpeed)
            {
                var scale = maxSpeed / Mathf.Sqrt(speedSquared);
                pushX *= scale;
                pushZ *= scale;
            }

            return new Vector3(pushX, 0f, pushZ);
        }

        /// <summary>
        /// The direction (x, z) <paramref name="selfId"/> is pushed away from <paramref name="otherId"/> when they stand
        /// on the same spot: a fixed angle per pair, positive for the lower id, opposite for the higher one, so two
        /// stacked players separate the same way on every run.
        /// </summary>
        public static Vector2 TieBreakDirection(int selfId, int otherId)
        {
            var low = Mathf.Min(selfId, otherId);
            var high = Mathf.Max(selfId, otherId);
            var mix = unchecked((uint)low * 2654435761u ^ (uint)high * 2246822519u);
            var radians = (mix % 3600u) * (Mathf.PI / 1800f);
            var direction = new Vector2(Mathf.Sin(radians), Mathf.Cos(radians));
            return selfId <= otherId ? direction : -direction;
        }
    }
}
