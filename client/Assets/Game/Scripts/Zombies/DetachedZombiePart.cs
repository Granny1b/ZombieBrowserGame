using UnityEngine;

namespace Game.Zombies
{
    /// <summary>Short-lived, client-only frozen skin. No collisions or gameplay authority.</summary>
    public sealed class DetachedZombiePart : MonoBehaviour
    {
        private Mesh _owned;
        private Vector3 _velocity;
        private float _floor;
        private float _remaining;
        private Vector3 _spin;

        public void Begin(Mesh mesh, float floor, Vector3 velocity, Vector3 spin, float seconds)
        {
            _owned = mesh;
            _velocity = velocity;
            _spin = spin;
            _floor = floor;
            _remaining = seconds;
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if ((_remaining -= dt) <= 0f) { Destroy(gameObject); return; }
            if (_velocity == Vector3.zero) return;
            _velocity += Physics.gravity * dt;
            transform.position += _velocity * dt;
            transform.Rotate(_spin * dt, Space.World);
            var b = _owned.bounds;
            Vector3 bottom = transform.TransformPoint(b.center);
            float extent = Mathf.Abs(transform.right.y) * b.extents.x +
                Mathf.Abs(transform.up.y) * b.extents.y + Mathf.Abs(transform.forward.y) * b.extents.z;
            float penetration = _floor - (bottom.y - extent);
            if (penetration > 0f && _velocity.y < 0f)
            {
                transform.position += Vector3.up * penetration;
                _velocity = Vector3.zero;
            }
        }

        private void OnDestroy()
        {
            if (_owned) Destroy(_owned);
        }
    }
}
