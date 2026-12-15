using System;
using System.Collections.Generic;
using Game.Net;
using UnityEngine;

namespace Game.Zombies
{
    /// <summary>
    /// Short-lived, client-only frozen skin. Falls onto the level by itself; no rigid body and no gameplay authority.
    /// At most <see cref="MaxAlive"/> exist: a new one replaces the oldest.
    /// </summary>
    public sealed class DetachedZombiePart : MonoBehaviour
    {
        public const int MaxAlive = 12;

        private const float FloorProbe = 12f;
        private static readonly List<DetachedZombiePart> Alive = new List<DetachedZombiePart>(MaxAlive);

        private Mesh _owned;
        private Vector3 _velocity;
        private float _floor;
        private float _remaining;
        private Vector3 _spin;

        /// <summary>A part came to rest here (blood under it).</summary>
        public static event Action<Vector3> Landed;

        public static int AliveCount => Alive.Count;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Alive.Clear();
            Landed = null;
        }

        public static void DestroyAll()
        {
            for (var i = Alive.Count - 1; i >= 0; i--)
            {
                if (Alive[i] != null) Destroy(Alive[i].gameObject);
            }

            Alive.Clear();
        }

        /// <param name="floor">Where it lands when there is no level under it.</param>
        public void Begin(Mesh mesh, float floor, Vector3 velocity, Vector3 spin, float seconds)
        {
            _owned = mesh;
            _velocity = velocity;
            _spin = spin;
            _floor = floor;
            _remaining = seconds;
            if (Alive.Count >= MaxAlive)
            {
                var oldest = Alive[0];
                Alive.RemoveAt(0);
                if (oldest != null) Destroy(oldest.gameObject);
            }

            Alive.Add(this);
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if ((_remaining -= dt) <= 0f) { Destroy(gameObject); return; }
            if (_velocity == Vector3.zero) return;
            _velocity += Physics.gravity * dt;

            var position = transform.position;
            var sideways = new Vector3(_velocity.x, 0f, _velocity.z);
            var b = _owned.bounds;
            if (sideways != Vector3.zero && Physics.Raycast(position, sideways.normalized, sideways.magnitude * dt + b.extents.magnitude * 0.5f,
                    GameLayers.LevelMask, QueryTriggerInteraction.Ignore))
            {
                _velocity.x = _velocity.z = 0f; // a wall: it drops down along it
            }

            if (Physics.Raycast(position, Vector3.down, out var ground, FloorProbe, GameLayers.LevelMask, QueryTriggerInteraction.Ignore))
            {
                _floor = ground.point.y;
            }

            transform.position = position + _velocity * dt;
            transform.Rotate(_spin * dt, Space.World);
            Vector3 bottom = transform.TransformPoint(b.center);
            float extent = Mathf.Abs(transform.right.y) * b.extents.x +
                Mathf.Abs(transform.up.y) * b.extents.y + Mathf.Abs(transform.forward.y) * b.extents.z;
            float penetration = _floor - (bottom.y - extent);
            if (penetration > 0f && _velocity.y < 0f)
            {
                transform.position += Vector3.up * penetration;
                _velocity = Vector3.zero;
                Landed?.Invoke(transform.position);
            }
        }

        private void OnDestroy()
        {
            Alive.Remove(this);
            if (_owned) Destroy(_owned);
        }
    }
}
