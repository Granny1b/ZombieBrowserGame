using UnityEngine;

namespace Game.Net
{
    /// <summary>
    /// Movement of one server-side load-test dummy (<c>-dummies N</c>): starts at a random point of the map and
    /// walks to random nearby points, forever. Pure math on the XZ plane at ground height 0, deterministic for a
    /// seed, no physics (dummies walk through cover; they only exist to load the network).
    /// </summary>
    public sealed class LoadDummyWalker
    {
        public const float WalkSpeed = 1.5f;      // metres per second, a slow zombie shuffle
        public const float MaxLegLength = 30f;    // metres to the next waypoint at most

        private readonly System.Random _random;
        private readonly float _halfExtent;
        private Vector2 _position;
        private Vector2 _target;

        /// <param name="seed">Random seed (use the dummy's index).</param>
        /// <param name="halfExtent">Dummies stay within -halfExtent..+halfExtent on X and Z.</param>
        public LoadDummyWalker(int seed, float halfExtent)
        {
            _random = new System.Random(seed);
            _halfExtent = Mathf.Max(1f, halfExtent);
            _position = new Vector2(Range(-_halfExtent, _halfExtent), Range(-_halfExtent, _halfExtent));
            _target = NextTarget();
            Yaw = YawTowards(_target - _position);
        }

        public Vector3 Position => new Vector3(_position.x, 0f, _position.y);

        /// <summary>Facing in degrees (0 = +Z, 90 = +X), like <see cref="MotorState.Yaw"/>.</summary>
        public float Yaw { get; private set; }

        public void Step(float dt)
        {
            var toTarget = _target - _position;
            var distance = toTarget.magnitude;
            var step = WalkSpeed * dt;
            if (distance <= step)
            {
                _position = _target;
                _target = NextTarget();
                Yaw = YawTowards(_target - _position);
                return;
            }

            _position += toTarget * (step / distance);
        }

        private Vector2 NextTarget()
        {
            var target = _position + new Vector2(Range(-MaxLegLength, MaxLegLength), Range(-MaxLegLength, MaxLegLength));
            return new Vector2(Mathf.Clamp(target.x, -_halfExtent, _halfExtent),
                Mathf.Clamp(target.y, -_halfExtent, _halfExtent));
        }

        private float Range(float min, float max) => min + (float)_random.NextDouble() * (max - min);

        private static float YawTowards(Vector2 direction) =>
            direction.sqrMagnitude > 1e-6f ? Mathf.Atan2(direction.x, direction.y) * Mathf.Rad2Deg : 0f;
    }
}
