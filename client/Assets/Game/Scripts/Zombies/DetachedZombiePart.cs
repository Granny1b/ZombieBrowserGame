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
        private Bounds _bounds;
        private bool _bleeds;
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
            Begin(mesh.bounds, floor, velocity, spin, seconds);
            _bleeds = true;
        }

        /// <summary>A copy of a piece of gear flies off; it leaves no blood. The original is not touched.</summary>
        public static void Throw(Transform gear, float floor, Vector3 velocity, Vector3 spin, float seconds)
        {
            var bounds = new Bounds();
            var any = false;
            foreach (var renderer in gear.GetComponentsInChildren<MeshRenderer>())
            {
                if (any) bounds.Encapsulate(renderer.bounds);
                else bounds = renderer.bounds;
                any = true;
            }

            if (!any)
            {
                return;
            }

            // It turns about its middle, so the copy hangs in an object that is there.
            var holder = new GameObject("Detached gear");
            holder.transform.position = bounds.center;
            var copy = Instantiate(gear.gameObject, gear.position, gear.rotation, holder.transform);
            copy.transform.localScale = gear.lossyScale;
            holder.AddComponent<DetachedZombiePart>().Begin(new Bounds(Vector3.zero, bounds.size), floor, velocity, spin, seconds);
        }

        private void Begin(Bounds bounds, float floor, Vector3 velocity, Vector3 spin, float seconds)
        {
            _bounds = bounds;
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
            var b = _bounds;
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
                if (_bleeds) Landed?.Invoke(transform.position);
                else ZombieArmorLook.Clang(transform.position, 0.5f);
            }
        }

        private void OnDestroy()
        {
            Alive.Remove(this);
            if (_owned) Destroy(_owned);
        }
    }
}
