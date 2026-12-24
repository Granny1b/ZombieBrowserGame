using UnityEngine;

namespace Game.Net
{
    /// <summary>
    /// How far one player sees through the scope (ADR 038): while a living player aims with a sight of <see cref="MinZoom"/> or more,
    /// the server also sends who stands in front of it, up to <see cref="ReachMetres"/> away and <see cref="HalfAngleDegrees"/> to
    /// each side, seen from above. The same rule for players and zombies. <c>default</c> sees nothing.
    /// </summary>
    public readonly struct ScopeSight
    {
        public const float MinZoom = 4f;
        public const float ReachMetres = 160f;

        /// <summary>More than the round picture of a scope of 4 shows (8 degrees), so nobody appears inside it when it moves slowly.</summary>
        public const float HalfAngleDegrees = 12f;

        /// <summary>Who was seen is still sent for so long: a scope that trembles or is lowered for a moment makes nobody blink.</summary>
        public const uint HoldTicks = 3 * NetworkTimings.ServerTickRate;

        private static readonly float Edge = Mathf.Cos(HalfAngleDegrees * Mathf.Deg2Rad);

        private readonly Vector2 _from;
        private readonly Vector2 _ahead;

        public bool IsOpen { get; }

        private ScopeSight(Vector3 feet, float yaw)
        {
            _from = new Vector2(feet.x, feet.z);
            _ahead = new Vector2(Mathf.Sin(yaw * Mathf.Deg2Rad), Mathf.Cos(yaw * Mathf.Deg2Rad));
            IsOpen = true;
        }

        /// <param name="zoom">The most the sight on the weapon in the hands magnifies, 0 without one.</param>
        public static ScopeSight Of(bool alive, bool aiming, float zoom, Vector3 feet, float yaw) =>
            alive && aiming && zoom >= MinZoom ? new ScopeSight(feet, yaw) : default;

        public bool Sees(Vector3 place)
        {
            if (!IsOpen)
            {
                return false;
            }

            var way = new Vector2(place.x, place.z) - _from;
            var distance = way.magnitude;
            return distance <= ReachMetres && Vector2.Dot(way, _ahead) >= Edge * distance;
        }

        /// <summary>Whether it is sent: seen now, or not longer ago than the hold time. <paramref name="until"/> belongs to this pair, 0 at first.</summary>
        public bool Keeps(Vector3 place, uint tick, ref uint until)
        {
            if (Sees(place))
            {
                until = tick + HoldTicks;
                return true;
            }

            return tick < until;
        }
    }
}
