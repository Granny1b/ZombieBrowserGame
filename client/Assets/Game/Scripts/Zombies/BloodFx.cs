using System.Collections.Generic;
using Game.Core;
using Game.Net;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Zombies
{
    public enum BloodBurst { Graze, Burst, Sever, Dribble, Splash,

        /// <summary>A shot on a helmet: no blood at all.</summary>
        Sparks,
    }

    public enum BloodStain { Pool, Starburst, CastOff, Runoff, Drips }

    /// <summary>
    /// Client only: blood bursts and stains (ADR 006 Z8). Committed original art, resolved by id (<c>fx.blood.*</c>,
    /// <c>decal.blood.*</c>). Everything is pooled and capped; when a cap is reached the oldest one is reused. It only shows
    /// what the crowd tells it and decides nothing.
    /// </summary>
    public sealed class BloodFx
    {
        public const int MaxBursts = 16;
        public const int MaxStains = 64;
        public const float MaxDistance = 40f;

        private const float BurstSeconds = 1.6f;
        private const float GrowSeconds = 0.12f;
        private const float PoolGrowSeconds = 3f;
        private const float ShrinkSeconds = 2f;

        /// <summary>Above the surface by this much, so it never flickers into the ground.</summary>
        private const float SurfaceOffset = 0.012f;

        private sealed class Burst
        {
            public GameObject Root;
            public ParticleSystem[] Systems;
            public BloodBurst Kind;
            public float Until;
        }

        private sealed class Stain
        {
            public GameObject Root;
            public MeshFilter Filter;
            public MeshRenderer Renderer;
            public Vector3 Scale;
            public float Born;
            public float Until;
            public float Grow;
            public bool Settled;
        }

        private struct StainArt
        {
            public Mesh Mesh;
            public Material Material;
            public Vector3 Scale;
            public Quaternion Rotation;
        }

        private readonly Transform _root;
        private readonly AssetRegistry _assets;
        private readonly List<Burst> _bursts = new List<Burst>(); // built ones, playing or free
        private readonly Stain[] _stains = new Stain[MaxStains];
        private readonly Dictionary<BloodStain, StainArt> _art = new Dictionary<BloodStain, StainArt>();
        private int _nextStain;
        private uint _random = 2463534242u;

        public BloodFx(Transform parent, AssetRegistry assets)
        {
            _root = new GameObject("Blood").transform;
            _root.SetParent(parent, false);
            _assets = assets;
        }

        public static string Id(BloodBurst kind) => "fx.blood." + kind.ToString().ToLowerInvariant();
        public static string Id(BloodStain kind) => "decal.blood." + kind.ToString().ToLowerInvariant();

        /// <summary>Objects built so far (tests: it stops growing).</summary>
        public int Built { get; private set; }

        public int LiveBursts
        {
            get
            {
                var live = 0;
                foreach (var burst in _bursts) live += burst.Root.activeSelf ? 1 : 0;
                return live;
            }
        }

        /// <summary>Bursts of one kind that are playing (tests).</summary>
        public int Live(BloodBurst kind)
        {
            var live = 0;
            foreach (var burst in _bursts) live += burst.Root.activeSelf && burst.Kind == kind ? 1 : 0;
            return live;
        }

        public int LiveStains
        {
            get
            {
                var live = 0;
                foreach (var stain in _stains) live += stain != null && stain.Root.activeSelf ? 1 : 0;
                return live;
            }
        }

        /// <summary>A burst at <paramref name="at"/> that flies along <paramref name="direction"/>.</summary>
        public void Play(BloodBurst kind, Vector3 at, Vector3 direction, Camera camera)
        {
            if (camera != null)
            {
                var local = camera.transform.InverseTransformPoint(at);
                if (local.z < -1f || CameraZoom.Apparent(local.magnitude) > MaxDistance)
                {
                    return; // behind the camera or too far to notice
                }
            }

            Burst free = null;
            Burst oldest = null;
            var live = 0;
            foreach (var burst in _bursts)
            {
                if (burst.Root.activeSelf)
                {
                    live++;
                    if (oldest == null || burst.Until < oldest.Until) oldest = burst;
                }
                else if (burst.Kind == kind)
                {
                    free = burst;
                }
            }

            if (live >= MaxBursts)
            {
                oldest.Root.SetActive(false);
                if (oldest.Kind == kind) free = oldest;
            }

            free ??= Build(kind);
            if (free == null)
            {
                return;
            }

            free.Until = Time.time + BurstSeconds;
            free.Root.transform.SetPositionAndRotation(at,
                direction.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(direction) : Quaternion.identity);
            free.Root.SetActive(true);
            foreach (var system in free.Systems)
            {
                system.Clear(false);
                system.Play(false);
            }
        }

        /// <summary>
        /// A stain on the first level surface from <paramref name="from"/> along <paramref name="direction"/>. Nothing when
        /// the surface ends inside the stain (a ledge, a corner), because a flat stain would hang in the air.
        /// </summary>
        public bool Mark(BloodStain kind, Vector3 from, Vector3 direction, float reach, float seconds, float scale = 1f, Camera camera = null)
        {
            if (camera != null && CameraZoom.Apparent(Vector3.Distance(camera.transform.position, from)) > MaxDistance)
            {
                return false; // a far fight must not use up the stains around the player
            }

            if (!Physics.Raycast(from, direction, out var hit, reach, GameLayers.LevelMask, QueryTriggerInteraction.Ignore) ||
                !TryGetArt(kind, out var art))
            {
                return false;
            }

            var turn = Quaternion.FromToRotation(Vector3.up, hit.normal) * Quaternion.Euler(0f, Random01() * 360f, 0f);
            scale *= 0.8f + Random01() * 0.4f;
            var half = Mathf.Max(art.Scale.x, art.Scale.y) * scale * 0.4f;
            for (var i = 0; i < 4; i++)
            {
                var side = turn * (i < 2 ? Vector3.right : Vector3.forward) * ((i & 1) == 0 ? half : -half);
                if (!Physics.Raycast(hit.point + side + hit.normal * 0.1f, -hit.normal, 0.16f, GameLayers.LevelMask, QueryTriggerInteraction.Ignore))
                {
                    return false;
                }
            }

            var stain = _stains[_nextStain] ??= BuildStain();
            _nextStain = (_nextStain + 1) % MaxStains; // all live equally long, so the next one is the oldest
            stain.Filter.sharedMesh = art.Mesh;
            stain.Renderer.sharedMaterial = art.Material;
            stain.Scale = art.Scale * scale;
            stain.Born = Time.time;
            stain.Until = Time.time + seconds;
            stain.Grow = kind == BloodStain.Pool ? PoolGrowSeconds : GrowSeconds;
            stain.Settled = false;
            stain.Root.transform.SetPositionAndRotation(hit.point + hit.normal * SurfaceOffset, turn * art.Rotation);
            stain.Root.transform.localScale = Vector3.zero;
            stain.Root.SetActive(true);
            return true;
        }

        public void Update()
        {
            var now = Time.time;
            foreach (var burst in _bursts)
            {
                if (now >= burst.Until && burst.Root.activeSelf) burst.Root.SetActive(false);
            }

            foreach (var stain in _stains)
            {
                if (stain == null || !stain.Root.activeSelf) continue;
                if (now >= stain.Until)
                {
                    stain.Root.SetActive(false);
                    continue;
                }

                var left = stain.Until - now;
                if (stain.Settled && left > ShrinkSeconds) continue;
                var size = Mathf.Min(Mathf.Clamp01((now - stain.Born) / stain.Grow), Mathf.Clamp01(left / ShrinkSeconds));
                stain.Settled = size >= 1f;
                stain.Root.transform.localScale = stain.Scale * Mathf.SmoothStep(0f, 1f, size);
            }
        }

        public void Clear()
        {
            foreach (var burst in _bursts)
            {
                if (burst.Root != null) burst.Root.SetActive(false);
            }

            foreach (var stain in _stains)
            {
                if (stain != null && stain.Root != null) stain.Root.SetActive(false);
            }
        }

        private float Random01()
        {
            _random ^= _random << 13;
            _random ^= _random >> 17;
            _random ^= _random << 5;
            return (_random >> 8) / 16777216f;
        }

        private Burst Build(BloodBurst kind)
        {
            var entry = AssetRegistry.Resolve(Id(kind), _assets);
            if (entry == null || entry.Prefab == null)
            {
                return null;
            }

            var root = Object.Instantiate(entry.Prefab, _root, false);
            var burst = new Burst { Root = root, Kind = kind, Systems = root.GetComponentsInChildren<ParticleSystem>(true) };
            root.SetActive(false);
            _bursts.Add(burst);
            Built++;
            return burst;
        }

        private Stain BuildStain()
        {
            var root = new GameObject("Stain", typeof(MeshFilter), typeof(MeshRenderer));
            root.transform.SetParent(_root, false);
            var stain = new Stain { Root = root, Filter = root.GetComponent<MeshFilter>(), Renderer = root.GetComponent<MeshRenderer>() };
            stain.Renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            Built++;
            return stain;
        }

        /// <summary>The art prefab is one quad under a root whose up is the surface's normal.</summary>
        private bool TryGetArt(BloodStain kind, out StainArt art)
        {
            if (_art.TryGetValue(kind, out art))
            {
                return art.Mesh != null;
            }

            var entry = AssetRegistry.Resolve(Id(kind), _assets);
            var renderer = entry?.Prefab != null ? entry.Prefab.GetComponentInChildren<MeshRenderer>(true) : null;
            if (renderer != null)
            {
                art = new StainArt
                {
                    Mesh = renderer.GetComponent<MeshFilter>().sharedMesh, Material = renderer.sharedMaterial,
                    Scale = renderer.transform.localScale, Rotation = renderer.transform.localRotation,
                };
            }

            _art[kind] = art;
            return art.Mesh != null;
        }
    }
}
