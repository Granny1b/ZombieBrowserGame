using System.Collections.Generic;
using Game.Core;
using UnityEngine;

namespace Game.Windows
{
    /// <summary>
    /// What a player sees of the windows (ADR 024 W9); client only, never on the dedicated server or in batch mode. Each
    /// window gets the panes of its kind's look id (children Intact, Broken, Scatter) from the local registry, or a pale
    /// quad on a clean clone. A fresh break plays a pooled shatter and the break sound; after the shatter the shards lie on
    /// the floor where the window allows it. A late joiner sees broken windows at once, without either. Renderers only: the
    /// pane colliders belong to the server's word (<see cref="WindowClient"/>).
    /// </summary>
    public sealed class WindowViews : MonoBehaviour
    {
        private const int FxPoolSize = 3;
        private const string Tag = "[Windows]";

        private sealed class View
        {
            public GameObject Intact;
            public GameObject Broken;
            public GameObject Scatter;
            public bool ShowsBroken;
            public float ScatterAt = -1f;
        }

        private sealed class Fx
        {
            public GameObject Root;
            public Animation Animation;
            public AnimationClip Clip;
            public float FreeAt;
        }

        private readonly List<Fx> _fx = new List<Fx>(FxPoolSize);
        private BreakableWindow[] _windows;
        private WindowVariant[] _variants;
        private View[] _views;
        private Mesh _quad;

        /// <summary>Builds the looks of <paramref name="windows"/> under a new object; null when there is nothing to show.</summary>
        public static WindowViews Create(BreakableWindow[] windows, WindowCatalog catalog)
        {
            if (windows == null || windows.Length == 0 || catalog == null)
            {
                return null;
            }

            var views = new GameObject("WindowViews").AddComponent<WindowViews>();
            views.Build(windows, catalog);
            return views;
        }

        /// <summary>The server's word: broken bits, and those broken since the last message (play the shatter).</summary>
        public void Show(ulong broken, ulong fresh)
        {
            for (var i = 0; i < _views.Length; i++)
            {
                var bit = 1UL << i;
                var view = _views[i];
                if ((broken & bit) == 0)
                {
                    if (view.ShowsBroken)
                    {
                        SetBroken(i, false, false);
                    }

                    continue;
                }

                if (view.ShowsBroken)
                {
                    continue;
                }

                if ((fresh & bit) != 0)
                {
                    SetBroken(i, true, false);
                    PlayShatter(i);
                }
                else
                {
                    SetBroken(i, true, true); // a late join or a reconnect: as it lies now
                }
            }
        }

        private void Build(BreakableWindow[] windows, WindowCatalog catalog)
        {
            _windows = windows;
            _variants = new WindowVariant[windows.Length];
            _views = new View[windows.Length];
            var looks = 0;
            for (var i = 0; i < windows.Length; i++)
            {
                var variant = _variants[i] = catalog.Find(windows[i].Variant);
                var view = _views[i] = new View();
                if (variant == null)
                {
                    continue;
                }

                var prefab = AssetRegistry.Resolve(variant.LookId, null)?.Prefab;
                if (prefab != null)
                {
                    var look = Instantiate(prefab, windows[i].transform.position, windows[i].transform.rotation, transform);
                    look.name = windows[i].Id;
                    Clean(look);
                    view.Intact = Child(look, "Intact");
                    view.Broken = Child(look, "Broken");
                    view.Scatter = Child(look, "Scatter");
                    looks++;
                }
                else
                {
                    view.Intact = Quad(windows[i], variant, catalog.FallbackPane);
                }

                view.Intact?.SetActive(true);
                view.Broken?.SetActive(false);
                view.Scatter?.SetActive(false);
            }

            if (looks < windows.Length)
            {
                Debug.Log($"{Tag} {windows.Length - looks} of {windows.Length} windows show the plain glass (no local look)");
            }
        }

        private void Update()
        {
            var now = Time.time;
            for (var i = 0; i < _views.Length; i++)
            {
                var view = _views[i];
                if (view.ScatterAt >= 0f && now >= view.ScatterAt)
                {
                    view.ScatterAt = -1f;
                    if (view.ShowsBroken && _windows[i].Scatter)
                    {
                        view.Scatter?.SetActive(true);
                    }
                }
            }

            foreach (var fx in _fx)
            {
                if (fx.Root.activeSelf && now >= fx.FreeAt)
                {
                    fx.Root.SetActive(false);
                }
            }
        }

        private void OnDestroy()
        {
            if (_quad != null)
            {
                Destroy(_quad);
            }
        }

        private void SetBroken(int i, bool broken, bool scatterNow)
        {
            var view = _views[i];
            view.ShowsBroken = broken;
            view.Intact?.SetActive(!broken);
            view.Broken?.SetActive(broken);
            view.ScatterAt = -1f;
            view.Scatter?.SetActive(broken && scatterNow && _windows[i].Scatter);
        }

        private void PlayShatter(int i)
        {
            var variant = _variants[i];
            var window = _windows[i];
            if (variant == null)
            {
                return;
            }

            GameAudio.Play(variant.SoundId, window.PaneCentre(variant));
            _views[i].ScatterAt = Time.time + variant.FxSeconds;
            var fx = TakeFx(variant.FxId);
            if (fx == null)
            {
                return;
            }

            fx.Root.transform.SetPositionAndRotation(window.transform.position, window.transform.rotation);
            fx.Root.SetActive(true);
            fx.FreeAt = Time.time + variant.FxSeconds;
            if (fx.Animation != null && fx.Clip != null)
            {
                // Reused: from the first frame again, now.
                fx.Animation.Stop();
                fx.Animation.Play(fx.Clip.name);
                var state = fx.Animation[fx.Clip.name];
                if (state != null)
                {
                    state.time = 0f;
                }

                fx.Animation.Sample();
            }
        }

        /// <summary>A free shatter, a new one while fewer than three exist, else the one that ends first.</summary>
        private Fx TakeFx(string id)
        {
            Fx oldest = null;
            foreach (var fx in _fx)
            {
                if (!fx.Root.activeSelf)
                {
                    return fx;
                }

                if (oldest == null || fx.FreeAt < oldest.FreeAt)
                {
                    oldest = fx;
                }
            }

            if (_fx.Count >= FxPoolSize)
            {
                return oldest;
            }

            var prefab = AssetRegistry.Resolve(id, null)?.Prefab;
            if (prefab == null)
            {
                return null;
            }

            var root = Instantiate(prefab, transform);
            root.SetActive(false);
            Clean(root);
            var animation = root.GetComponentInChildren<Animation>(true);
            var made = new Fx { Root = root, Animation = animation, Clip = animation != null ? animation.clip : null };
            if (animation != null)
            {
                animation.playAutomatically = false;
            }

            _fx.Add(made);
            return made;
        }

        /// <summary>Looks never collide, stay out of the glass and level layers and draw no motion vectors.</summary>
        private static void Clean(GameObject look)
        {
            foreach (var collider in look.GetComponentsInChildren<Collider>(true))
            {
                collider.enabled = false; // Destroy waits for the frame's end; never collidable in between
                Destroy(collider);
            }

            foreach (var t in look.GetComponentsInChildren<Transform>(true))
            {
                t.gameObject.layer = 0;
            }

            foreach (var renderer in look.GetComponentsInChildren<Renderer>(true))
            {
                renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }

        private static GameObject Child(GameObject look, string name)
        {
            foreach (var t in look.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == name)
                {
                    return t.gameObject;
                }
            }

            return null;
        }

        private GameObject Quad(BreakableWindow window, WindowVariant variant, Material material)
        {
            if (material == null)
            {
                return null;
            }

            if (_quad == null)
            {
                _quad = new Mesh { name = "WindowPane" };
                _quad.SetVertices(new[]
                {
                    new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f), new Vector3(0.5f, 0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f),
                });
                _quad.SetUVs(0, new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) });
                _quad.SetColors(new[] { Color.white, Color.white, Color.white, Color.white });
                _quad.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
                _quad.RecalculateBounds();
            }

            var go = new GameObject(window.Id);
            go.transform.SetParent(transform, false);
            go.transform.SetPositionAndRotation(window.PaneCentre(variant), window.transform.rotation);
            go.transform.localScale = new Vector3(variant.Pane.Size.x, variant.Pane.Size.y, 1f);
            go.AddComponent<MeshFilter>().sharedMesh = _quad;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return go;
        }
    }

    /// <summary>
    /// A client's copy of the windows (ADR 024 W9, W10): the server's broken bits, the pane colliders of a pure client (so
    /// loot reach and every glass check agree with the server), and the views when there are any.
    /// </summary>
    public sealed class WindowClient
    {
        private readonly BreakableWindow[] _windows;
        private readonly WindowViews _views;
        private bool _ownsColliders = true;

        public WindowClient(BreakableWindow[] windows, WindowViews views)
        {
            _windows = windows ?? new BreakableWindow[0];
            _views = views;
        }

        public ulong Broken { get; private set; }

        /// <summary>False while a server runs in this process: then its service switches the colliders.</summary>
        public bool OwnsColliders
        {
            get => _ownsColliders;
            set => _ownsColliders = value;
        }

        /// <summary>A message from the server. False when it does not fit this map (another count).</summary>
        public bool Apply(int count, ulong broken, ulong fresh)
        {
            if (count != _windows.Length)
            {
                return false;
            }

            Broken = broken;
            if (_ownsColliders)
            {
                for (var i = 0; i < _windows.Length; i++)
                {
                    // Gone already when the game shuts down and the map went first.
                    if (_windows[i] != null && _windows[i].Pane != null)
                    {
                        _windows[i].Pane.enabled = (broken & (1UL << i)) == 0;
                    }
                }
            }

            if (_views != null)
            {
                _views.Show(broken, fresh);
            }

            return true;
        }

        /// <summary>No connection: as in the scene, every pane whole.</summary>
        public void Reset() => Apply(_windows.Length, 0, 0);
    }
}
