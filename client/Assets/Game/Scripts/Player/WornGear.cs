using System.Collections.Generic;
using Game.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Player
{
    /// <summary>
    /// Helmet, vest, backpack, harness and leg holster on one character (ADR 028; client only, a picture: protection and slots
    /// are the server's). Made by <see cref="CharacterVisual"/> when the character has a <see cref="WearSet"/>. Every piece is
    /// made the first time it is worn and then only switched on and off, and nothing here runs per frame.
    /// </summary>
    public sealed class WornGear
    {
        private sealed class Part
        {
            public GameObject Source, Root;
            public Renderer[] Renderers;
            public Renderer Fine; // webbing and rails: nobody sees them from afar
        }

        private readonly WearSet _set;
        private readonly Animator _animator;
        private readonly SkinnedMeshRenderer _body;
        private readonly Mesh _ownBody;
        private readonly int _layer;
        private readonly List<GameObject> _hats = new List<GameObject>();
        private readonly List<Renderer> _hatRenderers = new List<Renderer>();
        private readonly List<Part> _parts = new List<Part>();
        private WornLook _look;
        private Part _helmet, _back, _harness, _holster;
        private bool _hidden, _backWeapons, _sidearm;
        private int _detail;

        private WornGear(WearSet set, Animator animator, SkinnedMeshRenderer body, int layer)
        {
            _set = set;
            _animator = animator;
            _body = body;
            _ownBody = body.sharedMesh = set.OwnBody != null ? set.OwnBody : body.sharedMesh;
            _layer = layer;
        }

        /// <summary>What is worn now.</summary>
        public WornLook Look => _look;

        /// <summary>Goes up when a place where a weapon hangs may have moved: another backpack, the harness, the holster.</summary>
        public int MountVersion { get; private set; }

        /// <summary>The gear of a character that was just built, or null without a wear set or when it is made for another body.</summary>
        public static WornGear Create(string characterId, AssetRegistry registry, GameObject instance, Animator animator)
        {
            var set = AssetRegistry.Resolve(WearSet.IdOf(characterId), registry)?.Data as WearSet;
            var body = instance != null ? instance.GetComponentInChildren<SkinnedMeshRenderer>() : null;
            // Pieces, packs and holster fit one body only: another one keeps its own looks.
            if (set == null || body == null || body.sharedMesh != set.FitsBody || animator == null || !animator.isHuman)
            {
                return null;
            }

            var gear = new WornGear(set, animator, body, instance.layer);
            foreach (var t in instance.GetComponentsInChildren<Transform>(true))
            {
                if (System.Array.IndexOf(set.StockPack, t.name) >= 0)
                {
                    t.gameObject.SetActive(false);
                }
                else if (System.Array.IndexOf(set.StockHat, t.name) >= 0)
                {
                    gear._hats.Add(t.gameObject);
                    gear._hatRenderers.AddRange(t.GetComponentsInChildren<Renderer>(true));
                }
            }

            return gear;
        }

        /// <summary>Puts on what somebody wears. An item without a look of its own shows nothing.</summary>
        public void Wear(in WornLook look)
        {
            if (look.Equals(_look))
            {
                return;
            }

            _look = look;
            var helmet = _set.Find(look.Helmet);
            Put(ref _helmet, Source(helmet, look.HelmetBroken), helmet);
            foreach (var hat in _hats)
            {
                hat.SetActive(_helmet == null || !helmet.HidesHat);
            }

            var vest = _set.Find(look.Vest);
            var mesh = vest == null ? null : look.VestBroken && vest.BrokenBody != null ? vest.BrokenBody : vest.Body;
            var wanted = mesh != null ? mesh : _ownBody;
            if (_body.sharedMesh != wanted)
            {
                _body.sharedMesh = wanted;
            }

            var pack = _set.Find(look.Pack);
            Put(ref _back, Source(pack, false), pack);
            Mounts();
        }

        /// <summary>Which places the carried weapons need: the harness without a backpack, and the holster.</summary>
        public void Carry(bool onTheBack, bool sidearm)
        {
            if (_backWeapons != onTheBack || _sidearm != sidearm)
            {
                _backWeapons = onTheBack;
                _sidearm = sidearm;
                Mounts();
            }
        }

        /// <summary>
        /// Hidden with the body, and simpler far away: <paramref name="detail"/> 0 = all of it, 1 = without the webbing, 2 = only
        /// what changes the outline (helmet, vest, backpack).
        /// </summary>
        public void Show(bool hidden, int detail)
        {
            if (_hidden == hidden && _detail == detail)
            {
                return;
            }

            _hidden = hidden;
            _detail = detail;
            foreach (var part in _parts)
            {
                Draw(part);
            }

            // Also one that is under a helmet now: it may come off while the body is hidden (looking through a scope).
            foreach (var r in _hatRenderers)
            {
                r.forceRenderingOff = hidden;
            }
        }

        /// <summary>
        /// The place made for a weapon (<c>Stow_&lt;name&gt;</c> of <c>weapon.&lt;name&gt;</c>) on what is worn now, or null: then it
        /// hangs where the hold profile says.
        /// </summary>
        public Transform Mount(string weaponId, bool sidearm)
        {
            var part = sidearm ? _holster : _back ?? _harness;
            if (part == null || string.IsNullOrEmpty(weaponId))
            {
                return null;
            }

            // A first weapon with another model (ADR 030) sits around the same grip point, so its place is the first model's.
            var name = weaponId.Substring(weaponId.IndexOf('.') + 1);
            return part.Root.transform.Find(MountPrefix + (name.EndsWith(OwnModel, System.StringComparison.Ordinal) ? name.Substring(0, name.Length - OwnModel.Length) : name));
        }

        private const string MountPrefix = "Stow_", OwnModel = ".own"; // WeaponModelSetup.OwnModelId

        private void Mounts()
        {
            Put(ref _harness, _backWeapons && _back == null ? _set.Harness : null, HumanBodyBones.UpperChest);
            Put(ref _holster, _sidearm ? _set.Holster : null, HumanBodyBones.RightUpperLeg);
            MountVersion++;
        }

        private static GameObject Source(WearSet.Piece piece, bool broken) =>
            piece == null ? null : broken && piece.Broken != null ? piece.Broken : piece.Prefab;

        private void Put(ref Part worn, GameObject source, WearSet.Piece piece) =>
            Put(ref worn, source, piece != null ? piece.Bone : HumanBodyBones.LastBone);

        private void Put(ref Part worn, GameObject source, HumanBodyBones bone)
        {
            if (worn != null && worn.Source == source)
            {
                return;
            }

            if (worn != null)
            {
                worn.Root.SetActive(false);
                worn = null;
            }

            var place = source != null && bone < HumanBodyBones.LastBone ? _animator.GetBoneTransform(bone) : null;
            if (place == null)
            {
                return;
            }

            worn = _parts.Find(p => p.Source == source) ?? Make(source, place);
            worn.Root.SetActive(true);
            Draw(worn);
        }

        private Part Make(GameObject source, Transform place)
        {
            var root = Object.Instantiate(source, place, false);
            root.name = source.name;
            root.transform.localPosition = Vector3.zero;
            root.transform.localRotation = Quaternion.identity;
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                t.gameObject.layer = _layer;
            }

            foreach (var collider in root.GetComponentsInChildren<Collider>(true))
            {
                collider.enabled = false; // a picture
            }

            var part = new Part { Source = source, Root = root, Renderers = root.GetComponentsInChildren<Renderer>(true), Fine = root.GetComponent<Renderer>() };
            if (part.Fine != null)
            {
                part.Fine.shadowCastingMode = ShadowCastingMode.Off;
            }

            _parts.Add(part);
            return part;
        }

        private void Draw(Part part)
        {
            var all = _hidden || _detail >= 2 && part != _helmet && part != _back;
            foreach (var r in part.Renderers)
            {
                r.forceRenderingOff = all || _detail >= 1 && r == part.Fine;
            }
        }
    }
}
