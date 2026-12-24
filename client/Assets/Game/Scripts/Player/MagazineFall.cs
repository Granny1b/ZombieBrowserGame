using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// How an empty magazine falls (pure maths, the artist's numbers; ADR 046, K7): from the hand with a turn, one small bounce,
    /// then it lies on its flat side. All of it is known when it is let go, so nothing is simulated.
    /// </summary>
    public struct MagazineFall
    {
        /// <summary>Metres per second in the space of the player: the hand throws it down, a little to the left and ahead.</summary>
        private static readonly Vector3 Thrown = new Vector3(-0.41f, -1f, 0.48f);

        private const float HalfGravity = 4.905f;
        private const float BounceSeconds = 0.14f;
        private const float TurnX = 260f, TurnY = 80f, TurnZ = 425f; // degrees per second
        private const float LongestFall = 2f;

        private Vector3 _from, _thrown, _half;
        private Quaternion _held, _lying;
        private float _floor;

        /// <summary>Seconds until it touches the floor.</summary>
        public float LandsAfter { get; private set; }

        /// <summary>Seconds until it lies still.</summary>
        public float RestsAfter => LandsAfter + BounceSeconds;

        /// <summary>Where the floor has to be asked for: about where it will land.</summary>
        public static Vector3 LandsNear(Vector3 from, float yaw) => from + Quaternion.Euler(0f, yaw, 0f) * new Vector3(Thrown.x, 0f, Thrown.z) * 0.4f;

        /// <param name="from">Its middle in the hand.</param>
        /// <param name="yaw">Of the player.</param>
        /// <param name="half">Half its size along its own axes, metres.</param>
        /// <param name="floor">Height of the floor.</param>
        public static MagazineFall Start(Vector3 from, Quaternion held, float yaw, Vector3 half, float floor)
        {
            var fall = new MagazineFall { _from = from, _held = held, _thrown = Quaternion.Euler(0f, yaw, 0f) * Thrown, _half = half, _floor = floor };
            const float step = 1f / 240f;
            var t = 0f;
            while (t < LongestFall && fall.Falling(t) > floor + fall.Height(fall.Turned(t)))
            {
                t += step;
            }

            fall.LandsAfter = t;
            fall._lying = Flat(fall.Turned(t), half);
            return fall;
        }

        /// <summary>Its middle and its turn <paramref name="t"/> seconds after it was let go.</summary>
        public void At(float t, out Vector3 middle, out Quaternion turn)
        {
            var moving = Mathf.Clamp(t, 0f, RestsAfter);
            middle = _from + _thrown * moving;
            if (t < LandsAfter)
            {
                turn = Turned(t);
                middle.y = Falling(t);
                return;
            }

            var bounce = moving - LandsAfter;
            turn = Quaternion.Slerp(Turned(LandsAfter), _lying, bounce / BounceSeconds);
            middle.y = _floor + Height(turn) + HalfGravity * bounce * (BounceSeconds - bounce);
        }

        private float Falling(float t) => _from.y + _thrown.y * t - HalfGravity * t * t;

        private Quaternion Turned(float t) => Quaternion.Euler(TurnX * t, TurnY * t, TurnZ * t) * _held;

        /// <summary>Its middle is this high when its lowest corner touches the floor.</summary>
        private float Height(Quaternion turn) =>
            Mathf.Abs((turn * Vector3.right).y) * _half.x + Mathf.Abs((turn * Vector3.up).y) * _half.y + Mathf.Abs((turn * Vector3.forward).y) * _half.z;

        /// <summary>The nearest turn in which its thinnest side stands up.</summary>
        private static Quaternion Flat(Quaternion turn, Vector3 half)
        {
            var thin = half.x <= half.y && half.x <= half.z ? Vector3.right : half.y <= half.z ? Vector3.up : Vector3.forward;
            var axis = turn * thin;
            return Quaternion.FromToRotation(axis, axis.y < 0f ? Vector3.down : Vector3.up) * turn;
        }
    }
}
