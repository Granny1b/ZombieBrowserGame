using System;
using System.Collections.Generic;
using Game.Core;
using Game.Net;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Zombies
{
    /// <summary>What draws one zombie. Pooled; purely visual.</summary>
    public interface IZombieView
    {
        /// <summary>It appears as it is now: the right limbs, no effects.</summary>
        void Show(ZombieGhost ghost);

        /// <summary>Every frame: where it stands, how it moves, and what it may cost.</summary>
        void Place(ZombieGhost ghost, in ZombieDraw how);

        /// <summary>A camera saw it in the last frame.</summary>
        bool InView { get; }

        /// <summary>Dead, and lies still.</summary>
        bool Settled { get; }

        /// <summary>Flat on the ground by now: lies dead, or crawls.</summary>
        bool Low { get; }

        void Happened(ZombieGhost ghost, in ZombieEvent what);

        /// <summary>A shot from <paramref name="direction"/> (it flies that way) knocks it back for a moment. Looks only.</summary>
        void Flinch(Vector3 direction, float strength);

        /// <summary>Adds what it is now to <see cref="CrowdDrawStats"/>.</summary>
        void Count();
        void Hide();
        void Destroy();
    }

    /// <summary>
    /// Client only: gives every drawn zombie a body (ADR 006 Z7). The registry's prefab for the definition's asset id when
    /// this machine has one, else the grey-box body. Also turns what happens to them into blood (Z8).
    /// </summary>
    public sealed class ZombieViews : IZombieCrowdListener, IDisposable
    {
        private const float OwnPuffSeconds = 1f;
        private const float DribbleSeconds = 0.35f;
        private const float DribbleDistance = 15f;

        private readonly ZombieCatalog _catalog;
        private readonly Transform _root;
        private readonly Dictionary<int, Stack<IZombieView>> _pool = new Dictionary<int, Stack<IZombieView>>();
        private readonly List<IZombieView> _all = new List<IZombieView>();
        private readonly Dictionary<int, (float When, bool Sparks)> _ownPuffs = new Dictionary<int, (float, bool)>();
        private readonly Dictionary<int, ZombieDrawPlan.Body> _drawn = new Dictionary<int, ZombieDrawPlan.Body>();
        private readonly Stack<ZombieDrawPlan.Body> _spare = new Stack<ZombieDrawPlan.Body>();
        private readonly List<ZombieDrawPlan.Body> _bodies = new List<ZombieDrawPlan.Body>();
        private readonly ZombieDrawPlan _plan = new ZombieDrawPlan();
        private readonly BloodFx _blood;
        private readonly bool _forceGreyBox;
        /// <summary>From this zoom on the picture shows so little that what is beside it must not take the places. Aiming is below.</summary>
        private const float ScopeFrom = 2f;

        /// <summary>So long one that this player hit, or that began an attack, goes before the others. Longer than a fall.</summary>
        private const float FocusSeconds = 2.5f;

        private Camera _camera;
        private float _nextDribble;
        private int _dribbler;
        private int _hits;

        /// <param name="forceGreyBox">Tests: the same bodies on every machine.</param>
        public ZombieViews(ZombieCatalog catalog, bool forceGreyBox = false)
        {
            _forceGreyBox = forceGreyBox;
            _catalog = catalog;
            _root = new GameObject("Zombies").transform;
            if (Application.isPlaying) Object.DontDestroyOnLoad(_root.gameObject);
            _blood = new BloodFx(_root, catalog.Assets);
            DetachedZombiePart.Landed += OnDebrisLanded;
        }

        public BloodFx Blood => _blood;

        /// <summary>Bodies built so far (never more than were visible at once).</summary>
        public int Built => _all.Count;

        public void Entered(ZombieGhost ghost)
        {
            if (!_pool.TryGetValue(ghost.Definition, out var free))
            {
                _pool[ghost.Definition] = free = new Stack<IZombieView>();
            }

            IZombieView view;
            if (free.Count > 0)
            {
                view = free.Pop();
            }
            else
            {
                view = Build(ghost.Definition);
                _all.Add(view);
            }

            ghost.View = view;
            var body = _spare.Count > 0 ? _spare.Pop() : new ZombieDrawPlan.Body();
            body.Reset();
            body.Beat = Mathf.Repeat(ghost.Index * 0.618034f, 1f);
            _drawn[ghost.Index] = body;
            view.Show(ghost);
        }

        public void Left(ZombieGhost ghost)
        {
            _ownPuffs.Remove(ghost.Index);
            if (_drawn.TryGetValue(ghost.Index, out var body))
            {
                _drawn.Remove(ghost.Index);
                _spare.Push(body);
            }

            if (ghost.View is IZombieView view)
            {
                view.Hide();
                _pool[ghost.Definition].Push(view);
            }
        }

        public void Happened(ZombieGhost ghost, in ZombieEvent what)
        {
            (ghost.View as IZombieView)?.Happened(ghost, what);
            _drawn.TryGetValue(ghost.Index, out var body);
            if (what.Kind == ZombieEventKind.Attack)
            {
                if (body != null) body.AttackedAt = Time.time;
                return;
            }

            if (what.Own && body != null) body.ShotAt = Time.time;
            var at = PartCentre(ghost, what.Part);
            var toShooter = Quaternion.Euler(0f, ZombieKey.UnpackYaw(what.Direction), 0f) * Vector3.forward;
            var seconds = _catalog.Get(ghost.Definition).Settings.StainMs * 0.001f;
            switch (what.Kind)
            {
                case ZombieEventKind.HelmetLost:
                case ZombieEventKind.Hit when what.Data != 0:
                    // The shooter already saw sparks, unless only the side pellets of a blast met the helmet.
                    if (!what.Own || !TakeOwnPuff(ghost.Index, true))
                    {
                        Clang(ghost, at + toShooter * 0.15f, -toShooter);
                    }

                    break;
                case ZombieEventKind.Hit:
                    // The shooter already saw a puff where the shot met the body.
                    if (!what.Own || !TakeOwnPuff(ghost.Index, false))
                    {
                        _blood.Play(BloodBurst.Burst, at + toShooter * 0.1f, toShooter + Vector3.up * 0.2f, _camera);
                        (ghost.View as IZombieView)?.Flinch(-toShooter, 1f);
                        GameAudio.Play("sfx.impact.flesh", at, 0.8f);
                    }

                    if (_hits++ % 3 == 0)
                    {
                        _blood.Mark(BloodStain.CastOff, at, Vector3.down * 0.6f - toShooter, 3f, seconds, 0.7f, _camera);
                    }

                    break;
                case ZombieEventKind.Sever:
                    _blood.Play(BloodBurst.Sever, at, Vector3.up * 0.6f - toShooter, _camera);
                    // The body's own sounds have the tearing (ZombieAudio); a head that bursts gets its own crack on top.
                    if (what.Part == ZombiePart.Head) GameAudio.Play("sfx.impact.head", at);
                    _blood.Mark(BloodStain.Starburst, at, Vector3.down, 3f, seconds, 1f, _camera);
                    break;
                case ZombieEventKind.Death:
                    _blood.Mark(BloodStain.Pool, ghost.Pose.Feet + Vector3.up * 0.5f - toShooter * 0.4f, Vector3.down, 2f, seconds, 1f, _camera);
                    break;
            }
        }

        public void OwnShot(ZombieGhost ghost, Vector3 point, Vector3 direction)
        {
            if (_drawn.TryGetValue(ghost.Index, out var body)) body.ShotAt = Time.time;
            var sparks = HelmetAt(ghost, point, direction);
            _ownPuffs[ghost.Index] = (Time.time, sparks);
            if (sparks)
            {
                Clang(ghost, point, direction);
                return;
            }

            _blood.Play(BloodBurst.Graze, point, -direction, _camera);
            (ghost.View as IZombieView)?.Flinch(direction, 1f);
            GameAudio.Play("sfx.impact.flesh", point);
        }

        private void Clang(ZombieGhost ghost, Vector3 at, Vector3 direction)
        {
            _blood.Play(BloodBurst.Sparks, at, Vector3.up * 0.4f - direction, _camera);
            (ghost.View as IZombieView)?.Flinch(direction, 0.6f);
            ZombieArmorLook.Clang(at, 1f);
        }

        /// <summary>Whether a shot that met the body at this point met its helmet, as far as this client knows.</summary>
        private bool HelmetAt(ZombieGhost ghost, Vector3 point, Vector3 direction) =>
            !ghost.HelmetLost && _catalog.Get(ghost.Definition).Settings.HelmetHits > 0 &&
            HitboxLayout.Raycast(ghost.Pose, point - direction * 0.5f, direction, 1f, out HitboxHit hit) &&
            hit.Part == (byte)ZombiePart.Head;

        private bool TakeOwnPuff(int index, bool sparks) =>
            _ownPuffs.TryGetValue(index, out var puff) && puff.Sparks == sparks && Time.time - puff.When < OwnPuffSeconds;

        private static Vector3 PartCentre(ZombieGhost ghost, ZombiePart part)
        {
            var shapes = HitBodies.Get(ghost.Pose.Body);
            for (var i = 0; shapes != null && i < shapes.Count; i++)
            {
                if (shapes[i].Part == (int)part)
                {
                    return ghost.Pose.Feet + Quaternion.Euler(0f, ghost.Pose.Yaw, 0f) * shapes[i].Centre;
                }
            }

            return ghost.Pose.Feet + Vector3.up;
        }

        private void OnDebrisLanded(Vector3 at)
        {
            _blood.Play(BloodBurst.Splash, at, Vector3.up, _camera);
            _blood.Mark(BloodStain.Drips, at + Vector3.up * 0.2f, Vector3.down, 1f, _catalog.Get(0).Settings.StainMs * 0.001f, 1f, _camera);
        }

        /// <summary>Wounded ones near the camera drip in turn: one at a time, however many there are.</summary>
        private void Dribble(IReadOnlyList<ZombieGhost> ghosts)
        {
            if (Time.time < _nextDribble || ghosts.Count == 0)
            {
                return;
            }

            _nextDribble = Time.time + DribbleSeconds;
            for (var i = 0; i < ghosts.Count; i++)
            {
                var ghost = ghosts[_dribbler++ % ghosts.Count];
                if (!ghost.Drawn || ghost.Dead || ghost.Loss == LimbLoss.None ||
                    (_camera != null && (ghost.Pose.Feet - _camera.transform.position).sqrMagnitude > DribbleDistance * DribbleDistance))
                {
                    continue;
                }

                for (var part = 0; part < ZombieAnatomy.Count; part++)
                {
                    if (ZombieAnatomy.Missing(ghost.Loss, (ZombiePart)part))
                    {
                        _blood.Play(BloodBurst.Dribble, PartCentre(ghost, (ZombiePart)part), Vector3.down, _camera);
                        return;
                    }
                }
            }
        }

        /// <summary>Once per frame after <see cref="ZombieCrowd.Advance"/>.</summary>
        public void Update(ZombieCrowd crowd)
        {
            var ghosts = crowd.Ghosts;
            if (_camera == null || !_camera.isActiveAndEnabled)
            {
                _camera = Camera.main;
            }

            var eye = Vector3.zero;
            var ahead = Vector3.forward;
            var zoom = 1f;
            if (_camera != null)
            {
                eye = _camera.transform.position;
                ahead = _camera.transform.forward;
                zoom = Mathf.Tan(_camera.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Tan(25f * Mathf.Deg2Rad);
            }

            _bodies.Clear();
            for (var i = 0; i < ghosts.Count; i++)
            {
                var ghost = ghosts[i];
                if (!ghost.Drawn || !(ghost.View is IZombieView view) || !_drawn.TryGetValue(ghost.Index, out var body)) continue;
                var to = ghost.Pose.Feet - eye;
                body.InView = view.InView;
                body.Distance = CameraZoom.Apparent(to.magnitude);
                // Those behind the camera count as farther: nobody sees them move. Through a scope, all outside its picture.
                var unseen = Vector3.Dot(to, ahead) < -1f || (CameraZoom.Factor > ScopeFrom && !body.InView);
                body.Rank = body.Distance * (unseen ? CameraZoom.Factor * 3f : 1f);
                body.Shot = Time.time - body.ShotAt < FocusSeconds;
                if (body.Shot) body.Rank = 0f;
                else if (Time.time - body.AttackedAt < FocusSeconds) body.Rank *= 0.5f;
                body.Depth = Vector3.Dot(to + Vector3.up, ahead) * zoom; // has the zoom from the field of view already
                body.Dead = ghost.Dead;
                body.Settled = view.Settled;
                body.Low = view.Low;
                _bodies.Add(body);
            }

            _plan.Step(_bodies, Time.time, ZombieLookSettings.Active);
            for (int i = 0, at = 0; i < ghosts.Count; i++)
            {
                var ghost = ghosts[i];
                if (ghost.Drawn && ghost.View is IZombieView view && _drawn.TryGetValue(ghost.Index, out var body) && _bodies[at] == body)
                {
                    at++;
                    view.Place(ghost, body.Draw);
                }
            }

            Dribble(ghosts);
            _blood.Update();
            CountFrame(ghosts);
        }

        private static void ClearCount()
        {
            CrowdDrawStats.Bodies = CrowdDrawStats.Drawn = CrowdDrawStats.FullMotion = CrowdDrawStats.Frozen = 0;
            CrowdDrawStats.Cut = CrowdDrawStats.Bakes = CrowdDrawStats.AnimatorSteps = 0;
            Array.Clear(CrowdDrawStats.PerDetail, 0, CrowdDrawStats.PerDetail.Length);
        }

        private static void CountFrame(IReadOnlyList<ZombieGhost> ghosts)
        {
            ClearCount();
            for (var i = 0; i < ghosts.Count; i++)
            {
                if (!ghosts[i].Drawn || !(ghosts[i].View is IZombieView view)) continue;
                CrowdDrawStats.Bodies++;
                if (ghosts[i].Loss != LimbLoss.None) CrowdDrawStats.Cut++;
                view.Count();
            }

            // Also what an event did between two frames (a cut or a death bakes at once).
            CrowdDrawStats.Bakes = ModularZombie.BakesOfFrame;
            CrowdDrawStats.AnimatorSteps += ModularZombie.StepsOfFrame;
            ModularZombie.BakesOfFrame = ModularZombie.StepsOfFrame = 0;
        }

        /// <summary>A new connection starts on clean ground.</summary>
        public void Clear()
        {
            _blood.Clear();
            DetachedZombiePart.DestroyAll();
        }

        public void Dispose()
        {
            DetachedZombiePart.Landed -= OnDebrisLanded;
            foreach (var view in _all)
            {
                view.Destroy();
            }

            _all.Clear();
            _pool.Clear();
            _drawn.Clear();
            ClearCount();
            if (_root != null)
            {
                Remove(_root.gameObject);
            }
        }

        /// <summary>Destroy, or its edit-mode form in tests.</summary>
        internal static void Remove(GameObject gone)
        {
            if (Application.isPlaying) Object.Destroy(gone);
            else Object.DestroyImmediate(gone);
        }

        private IZombieView Build(int definition)
        {
            if (_forceGreyBox)
            {
                return GreyBox(definition);
            }

            var entry = AssetRegistry.Resolve(_catalog.Get(definition).AssetId, _catalog.Assets);
            return ModularZombieView.TryBuild(_catalog, entry, _root) ?? (IZombieView)GreyBox(definition);
        }

        private GreyBoxZombieView GreyBox(int definition)
        {
            var settings = _catalog.Get(definition).Settings;
            return new GreyBoxZombieView(_root, _catalog.Placeholder, settings.HelmetHits > 0, settings.BodyArmorPermille > 0);
        }
    }

    /// <summary>The jolt of a hit body: it tips back along the shot about its feet and comes back. Looks only.</summary>
    public struct ZombieFlinch
    {
        private const float Seconds = 0.26f;
        private const float Degrees = 10f;

        private Vector3 _axis;
        private float _at;
        private float _degrees;

        public void Hit(Vector3 direction, float strength)
        {
            direction.y = 0f;
            if (direction.sqrMagnitude < 1e-6f)
            {
                return;
            }

            _axis = Vector3.Cross(Vector3.up, direction.normalized);
            _at = Time.time;
            _degrees = Degrees * strength;
        }

        /// <summary>To put in front of the body's own rotation. At once at its most, so the hit is felt in the same frame.</summary>
        public Quaternion Turn(float now)
        {
            var t = (now - _at) / Seconds;
            return _degrees <= 0f || t < 0f || t >= 1f ? Quaternion.identity : Quaternion.AngleAxis(_degrees * (1f - t) * (1f - t), _axis);
        }
    }

    /// <summary>
    /// The body of a clean clone: one box per hit capsule, so it shows exactly what can be hit. Missing parts are gone, a
    /// crawler lies down, an attack leans forward and the dead fall over. A helmet and a vest are darker boxes around them.
    /// </summary>
    public sealed class GreyBoxZombieView : IZombieView
    {
        private const float AttackSeconds = 0.7f;
        private const float FallSeconds = 0.45f;
        private static Mesh _box;
        private static Material _armor; // one for all, so they draw together

        private readonly GameObject _root;
        private readonly Transform[] _parts = new Transform[ZombieAnatomy.Count];
        private byte _body;
        private LimbLoss _loss;
        private readonly Transform _helmet;
        private readonly Transform _vest;
        private bool _bare;
        private float _attackAt;
        private float _diedAt;
        private ZombieFlinch _flinch;

        public GreyBoxZombieView(Transform parent, Material material, bool helmet = false, bool vest = false)
        {
            _root = new GameObject("Zombie (grey box)") { layer = GameLayers.Zombie };
            _root.transform.SetParent(parent, false);
            for (var i = 0; i < _parts.Length; i++)
            {
                _parts[i] = Box(((ZombiePart)i).ToString(), material);
            }

            if (helmet) _helmet = Box("Helmet", Armor(material));
            if (vest) _vest = Box("Vest", Armor(material));
        }

        private Transform Box(string name, Material material)
        {
            var part = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer)) { layer = GameLayers.Zombie };
            part.GetComponent<MeshFilter>().sharedMesh = Box();
            part.GetComponent<MeshRenderer>().sharedMaterial = material;
            part.transform.SetParent(_root.transform, false);
            return part.transform;
        }

        private static Material Armor(Material material)
        {
            if (_armor == null && material != null)
            {
                _armor = new Material(material) { name = "Grey box armor", hideFlags = HideFlags.HideAndDontSave };
                _armor.color = new Color(0.16f, 0.2f, 0.14f);
            }

            return _armor;
        }

        public void Show(ZombieGhost ghost)
        {
            _flinch = default;
            _attackAt = float.NegativeInfinity;
            _diedAt = ghost.Dead ? float.NegativeInfinity : float.PositiveInfinity;
            _root.SetActive(true);
            Shape(ghost.Pose.Body, ghost.Loss, ghost.HelmetLost);
            Place(ghost, default);
        }

        public void Happened(ZombieGhost ghost, in ZombieEvent what)
        {
            if (what.Kind == ZombieEventKind.Attack) _attackAt = Time.time;
            else if (what.Kind == ZombieEventKind.Death) _diedAt = Time.time;
        }

        public void Flinch(Vector3 direction, float strength) => _flinch.Hit(direction, strength);

        /// <summary>It costs the same however it is drawn, so nothing waits for these.</summary>
        public bool InView => false;
        public bool Settled => false;
        public bool Low => false;

        public void Place(ZombieGhost ghost, in ZombieDraw how)
        {
            if (ghost.Pose.Body != _body || ghost.Loss != _loss || ghost.HelmetLost != _bare)
            {
                Shape(ghost.Pose.Body, ghost.Loss, ghost.HelmetLost);
            }

            var fallen = Mathf.Clamp01((Time.time - _diedAt) / FallSeconds);
            var lean = Mathf.Clamp01((Time.time - _attackAt) / AttackSeconds);
            var pitch = ZombieAnatomy.Crawling(ghost.Loss) ? 0f : -88f * fallen + 25f * Mathf.Sin(lean * Mathf.PI) * (1f - fallen);
            _root.transform.SetPositionAndRotation(ghost.Pose.Feet + Vector3.up * (0.15f * fallen), _flinch.Turn(Time.time) * Quaternion.Euler(pitch, ghost.Pose.Yaw, 0f));
            // A crawler already lies down: dead, it sinks flat.
            _root.transform.localScale = new Vector3(1f, ZombieAnatomy.Crawling(ghost.Loss) ? 1f - 0.6f * fallen : 1f, 1f);
        }

        /// <summary>Moves by its transform alone: always in full, nothing to skin or bake.</summary>
        public void Count()
        {
            CrowdDrawStats.FullMotion++;
            CrowdDrawStats.PerDetail[0]++;
            if (_parts[0].TryGetComponent<Renderer>(out var torso) && torso.isVisible) CrowdDrawStats.Drawn++;
        }

        public void Hide()
        {
            if (_root != null)
            {
                _root.SetActive(false);
            }
        }

        public void Destroy()
        {
            if (_root != null)
            {
                ZombieViews.Remove(_root);
            }
        }

        private void Shape(byte body, LimbLoss loss, bool bare)
        {
            _body = body;
            _loss = loss;
            _bare = bare;
            var shapes = HitBodies.Get(body);
            for (var i = 0; i < _parts.Length; i++)
            {
                _parts[i].gameObject.SetActive(false);
            }

            for (var i = 0; shapes != null && i < shapes.Count; i++)
            {
                var capsule = shapes[i];
                if (HitBodyShapes.IsMissing((ushort)loss, capsule.Part))
                {
                    continue;
                }

                var part = _parts[capsule.Part];
                var axis = capsule.B - capsule.A;
                var width = capsule.Radius * 1.8f;
                part.localPosition = capsule.Centre;
                part.localRotation = axis.sqrMagnitude > 1e-6f ? Quaternion.FromToRotation(Vector3.up, axis) : Quaternion.identity;
                part.localScale = new Vector3(width, axis.magnitude + width, width);
                part.gameObject.SetActive(true);
            }

            Around(_helmet, _parts[(int)ZombiePart.Head], !bare, new Vector3(1.2f, 0.65f, 1.2f), 0.25f);
            Around(_vest, _parts[(int)ZombiePart.Torso], true, new Vector3(1.12f, 0.6f, 1.25f), 0.12f);
        }

        /// <summary>A bigger box around a part, moved towards its upper end.</summary>
        private static void Around(Transform armor, Transform part, bool worn, Vector3 size, float up)
        {
            if (armor == null)
            {
                return;
            }

            armor.localRotation = part.localRotation;
            armor.localScale = Vector3.Scale(part.localScale, size);
            armor.localPosition = part.localPosition + part.localRotation * Vector3.up * (part.localScale.y * up);
            armor.gameObject.SetActive(worn && part.gameObject.activeSelf);
        }

        /// <summary>A unit cube with flat normals, built in code (no primitive, so no collider module is needed).</summary>
        private static Mesh Box()
        {
            if (_box != null)
            {
                return _box;
            }

            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var triangles = new List<int>();
            foreach (var normal in new[] { Vector3.up, Vector3.down, Vector3.left, Vector3.right, Vector3.forward, Vector3.back })
            {
                var side = Mathf.Abs(normal.y) > 0.5f ? Vector3.right : Vector3.up;
                var other = Vector3.Cross(normal, side);
                var first = vertices.Count;
                foreach (var (u, v) in new[] { (-1f, -1f), (1f, -1f), (1f, 1f), (-1f, 1f) })
                {
                    vertices.Add((normal + side * u + other * v) * 0.5f);
                    normals.Add(normal);
                }

                triangles.AddRange(new[] { first, first + 1, first + 2, first, first + 2, first + 3 });
            }

            _box = new Mesh { name = "Grey box" };
            _box.SetVertices(vertices);
            _box.SetNormals(normals);
            _box.SetTriangles(triangles, 0);
            _box.RecalculateBounds();
            return _box;
        }
    }
}
