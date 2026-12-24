using Game.Core;
using Game.Net;
using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// Client-only shot effects of one player (ADR 005 W11, W12; with <see cref="CombatFx"/> its particles, else placeholder
    /// cubes): a muzzle flash, impacts where shots end on the level, and visual bullets for projectile
    /// weapons, next to the player's <see cref="TracerPool"/>. The owner shows its own shots from its first prediction;
    /// other players' shots show when the remote view reaches the tick whose broadcast carried the fired flag. Visual only,
    /// never used for hits.
    /// <para>
    /// Pooled: a few flashes, impacts and bullets per player, created on first use (small cubes from one shared mesh built
    /// in code, so nothing depends on built-in primitives or colliders), parented to one scene object so they stay where
    /// they were placed while the player moves, and destroyed with the player. No allocation per shot. The materials are
    /// committed placeholders set by the grey-box generator; without one that effect is skipped. Does nothing on the
    /// dedicated server.
    /// </para>
    /// </summary>
    public sealed class ShotFx : MonoBehaviour
    {
        public const int FlashCapacity = 2;
        public const int ImpactCapacity = 12;
        public const int ProjectileCapacity = 4;

        /// <summary>How long a muzzle flash shows, seconds (a bit over one frame at 30 fps).</summary>
        public const float FlashSeconds = 0.05f;

        public const float ImpactSeconds = 0.6f;

        [Tooltip("Muzzle flash material (committed placeholder). Without one no flash is drawn.")]
        [SerializeField] private Material _flashMaterial;

        [Tooltip("Impact material (committed placeholder). Without one no impact is drawn.")]
        [SerializeField] private Material _impactMaterial;

        [Tooltip("Visual bullet material for projectile weapons (committed placeholder). Without one no bullet is drawn.")]
        [SerializeField] private Material _projectileMaterial;

        private struct Item
        {
            public Transform Transform;
            public GameObject GameObject;
            public float HideAt;
        }

        private struct Bullet
        {
            public Transform Transform;
            public GameObject GameObject;
            public Vector3 Start;
            public Vector3 Forward;
            public float Speed; // m/s along Forward
            public float Rise; // m/s world up (zeroing)
            public float Gravity; // m/s²
            public float Age;
            public float MaxAge;
            public float MaxDistance;
            public bool Active;
        }

        private static Mesh _cube;
        private static Transform _root;

        private readonly Item[] _flashes = new Item[FlashCapacity];
        private readonly Item[] _impacts = new Item[ImpactCapacity];
        private readonly Bullet[] _bullets = new Bullet[ProjectileCapacity];
        private int _flashCount;
        private int _impactCount;
        private int _bulletCount;
        private int _nextImpact;
        private int _visible;

        public Material FlashMaterial { get => _flashMaterial; set => _flashMaterial = value; }
        public Material ImpactMaterial { get => _impactMaterial; set => _impactMaterial = value; }
        public Material ProjectileMaterial { get => _projectileMaterial; set => _projectileMaterial = value; }

        /// <summary>Effects showing now (tests and overlays).</summary>
        public int Visible => _visible;

        private static bool Enabled => !GameInfo.IsDedicatedServer;

        /// <summary>The weapon in the hands has a silencer (ADR 034): its shots show no flash.</summary>
        public bool Silenced { get; set; }

        /// <summary>A muzzle flash at <paramref name="muzzle"/>, facing <paramref name="forward"/>.</summary>
        /// <param name="strength">The weapon's (<see cref="CameraFeel.ShotStrength"/>).</param>
        /// <param name="own">The local player's shot.</param>
        public void Flash(Vector3 muzzle, Vector3 forward, float strength = 1f, bool own = false)
        {
            if (Silenced)
            {
                return;
            }

            if (CombatFx.Instance is CombatFx fx)
            {
                fx.Flash(muzzle, forward, strength, own);
                return;
            }

            if (!Enabled || _flashMaterial == null)
            {
                return;
            }

            var index = Take(_flashes, ref _flashCount, FlashCapacity, _flashMaterial, 0.12f, "Flash");
            Place(ref _flashes[index], muzzle, forward, FlashSeconds);
        }

        /// <summary>An impact mark at <paramref name="point"/> on a surface with <paramref name="normal"/>.</summary>
        public void Impact(Vector3 point, Vector3 normal, float strength = 1f)
        {
            if (CombatFx.Instance is CombatFx fx)
            {
                // The callers know where the shot came from; what it met has a surface of its own.
                if (Physics.Raycast(point + normal * 0.3f, -normal, out var surface, 0.6f, GameLayers.LevelMask, QueryTriggerInteraction.Ignore))
                {
                    normal = surface.normal;
                }

                fx.Impact(point, normal, strength);
                GameAudio.Play("sfx.impact.world", point, Mathf.Clamp(strength, 0.6f, 1f));
                return;
            }

            if (!Enabled || _impactMaterial == null)
            {
                return;
            }

            int index;
            if (_impactCount < ImpactCapacity)
            {
                index = Take(_impacts, ref _impactCount, ImpactCapacity, _impactMaterial, 0.08f, "Impact");
            }
            else
            {
                index = _nextImpact; // the oldest one
                _nextImpact = (_nextImpact + 1) % ImpactCapacity;
            }

            Place(ref _impacts[index], point + normal * 0.01f, normal, ImpactSeconds);
        }

        /// <summary>
        /// A visual bullet from <paramref name="start"/> along <paramref name="forward"/> at <paramref name="speed"/> m/s, rising
        /// at <paramref name="rise"/> m/s and falling at <paramref name="gravity"/> m/s² (the weapon's
        /// <c>ProjectileModel</c> values), hidden after <paramref name="maxSeconds"/>, <paramref name="maxDistance"/> or at
        /// the first level surface (an impact shows there).
        /// </summary>
        public void Projectile(Vector3 start, Vector3 forward, float speed, float rise, float gravity, float maxSeconds,
            float maxDistance)
        {
            if (!Enabled || _projectileMaterial == null || !(speed > 0f))
            {
                return;
            }

            var index = -1;
            for (var i = 0; i < _bulletCount; i++)
            {
                if (!_bullets[i].Active)
                {
                    index = i;
                    break;
                }
            }

            if (index < 0)
            {
                if (_bulletCount < ProjectileCapacity)
                {
                    index = _bulletCount++;
                    var go = Create("Bullet" + index, _projectileMaterial, 0.06f);
                    _bullets[index].GameObject = go;
                    _bullets[index].Transform = go.transform;
                }
                else
                {
                    index = 0; // all in flight: reuse the first
                }
            }

            ref var b = ref _bullets[index];
            if (!b.Active)
            {
                _visible++;
            }

            b.Start = start;
            b.Forward = forward.normalized;
            b.Speed = speed;
            b.Rise = rise;
            b.Gravity = gravity;
            b.Age = 0f;
            b.MaxAge = Mathf.Max(0.05f, maxSeconds);
            b.MaxDistance = maxDistance;
            b.Active = true;
            b.Transform.SetPositionAndRotation(start, Quaternion.LookRotation(b.Forward));
            b.GameObject.SetActive(true);
        }

        private void Update()
        {
            if (_visible == 0)
            {
                return;
            }

            var now = Time.time;
            Expire(_flashes, _flashCount, now);
            Expire(_impacts, _impactCount, now);
            var dt = Time.deltaTime;
            for (var i = 0; i < _bulletCount; i++)
            {
                ref var b = ref _bullets[i];
                if (!b.Active)
                {
                    continue;
                }

                var from = b.Transform.position;
                b.Age += dt;
                var t = b.Age;
                var to = b.Start + b.Forward * (b.Speed * t) + Vector3.up * (b.Rise * t - 0.5f * b.Gravity * t * t);
                var segment = to - from;
                var length = segment.magnitude;
                if (length > 1e-5f && PhysicsLevelRaycaster.Instance.Raycast(from, segment / length, length, out var hit))
                {
                    Impact(from + segment / length * hit, -segment / length);
                    Hide(ref b);
                    continue;
                }

                if (b.Age >= b.MaxAge || b.Speed * t >= b.MaxDistance)
                {
                    Hide(ref b);
                    continue;
                }

                b.Transform.SetPositionAndRotation(to, length > 1e-5f ? Quaternion.LookRotation(segment) : b.Transform.rotation);
            }
        }

        private void Hide(ref Bullet b)
        {
            b.Active = false;
            b.GameObject.SetActive(false);
            _visible--;
        }

        private void Expire(Item[] items, int count, float now)
        {
            for (var i = 0; i < count; i++)
            {
                if (items[i].GameObject.activeSelf && now >= items[i].HideAt)
                {
                    items[i].GameObject.SetActive(false);
                    _visible--;
                }
            }
        }

        private int Take(Item[] items, ref int count, int capacity, Material material, float size, string name)
        {
            for (var i = 0; i < count; i++)
            {
                if (!items[i].GameObject.activeSelf)
                {
                    return i;
                }
            }

            if (count < capacity)
            {
                var go = Create(name + count, material, size);
                items[count].GameObject = go;
                items[count].Transform = go.transform;
                return count++;
            }

            var oldest = 0;
            for (var i = 1; i < count; i++)
            {
                if (items[i].HideAt < items[oldest].HideAt)
                {
                    oldest = i;
                }
            }

            return oldest;
        }

        private void Place(ref Item item, Vector3 position, Vector3 forward, float seconds)
        {
            item.Transform.SetPositionAndRotation(position,
                forward.sqrMagnitude > 1e-8f ? Quaternion.LookRotation(forward) : Quaternion.identity);
            if (!item.GameObject.activeSelf)
            {
                item.GameObject.SetActive(true);
                _visible++;
            }

            item.HideAt = Time.time + seconds;
        }

        private GameObject Create(string name, Material material, float size)
        {
            if (_root == null)
            {
                _root = new GameObject("ShotFx").transform;
            }

            var go = new GameObject(name);
            go.transform.SetParent(_root, false);
            go.transform.localScale = Vector3.one * size;
            go.layer = gameObject.layer;
            go.AddComponent<MeshFilter>().sharedMesh = CubeMesh();
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            go.SetActive(false);
            return go;
        }

        private void OnDestroy()
        {
            Destroy(_flashes, _flashCount);
            Destroy(_impacts, _impactCount);
            for (var i = 0; i < _bulletCount; i++)
            {
                if (_bullets[i].GameObject != null)
                {
                    Destroy(_bullets[i].GameObject);
                }
            }
        }

        private static void Destroy(Item[] items, int count)
        {
            for (var i = 0; i < count; i++)
            {
                if (items[i].GameObject != null)
                {
                    Object.Destroy(items[i].GameObject);
                }
            }
        }

        /// <summary>A unit cube (centred, 24 vertices for flat normals), built once in code.</summary>
        public static Mesh CubeMesh()
        {
            if (_cube != null)
            {
                return _cube;
            }

            var vertices = new Vector3[24];
            var normals = new Vector3[24];
            var triangles = new int[36];
            var faces = new[] { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
            for (var f = 0; f < 6; f++)
            {
                var n = faces[f];
                var u = Mathf.Abs(n.y) > 0.5f ? Vector3.right : Vector3.up;
                var v = Vector3.Cross(n, u);
                var c = n * 0.5f;
                vertices[f * 4 + 0] = c + (-u - v) * 0.5f;
                vertices[f * 4 + 1] = c + (u - v) * 0.5f;
                vertices[f * 4 + 2] = c + (u + v) * 0.5f;
                vertices[f * 4 + 3] = c + (-u + v) * 0.5f;
                for (var k = 0; k < 4; k++)
                {
                    normals[f * 4 + k] = n;
                }

                // Clockwise seen from outside (along -n), Unity's front face.
                triangles[f * 6 + 0] = f * 4 + 0;
                triangles[f * 6 + 1] = f * 4 + 1;
                triangles[f * 6 + 2] = f * 4 + 2;
                triangles[f * 6 + 3] = f * 4 + 0;
                triangles[f * 6 + 4] = f * 4 + 2;
                triangles[f * 6 + 5] = f * 4 + 3;
            }

            _cube = new Mesh { name = "ShotFxCube", vertices = vertices, normals = normals, triangles = triangles };
            _cube.RecalculateBounds();
            return _cube;
        }
    }
}
