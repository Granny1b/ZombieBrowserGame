using Game.Core;
using Game.Net;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Game.Zombies
{
    /// <summary>Draws a zombie with a registry prefab that has a <see cref="ModularZombie"/> (ADR 006 Z7).</summary>
    public sealed class ModularZombieView : IZombieView
    {
        /// <summary>Shadows are off beyond this distance (and back on a little nearer, so they do not flicker).</summary>
        public const float ShadowDistance = 20f;
        private const float ShadowHysteresis = 2f;

        private readonly ZombieCatalog _catalog;
        private readonly GameObject _root;
        private readonly ModularZombie _body;
        private readonly Renderer[] _renderers;
        private readonly ShadowCastingMode[] _shadows;
        private readonly Vector3 _offset;
        private readonly Quaternion _turn;
        private bool _castsShadows = true;

        private ModularZombieView(ZombieCatalog catalog, GameObject root, ModularZombie body, AssetRegistry.Entry entry)
        {
            _catalog = catalog;
            _root = root;
            _body = body;
            _offset = entry.Offset;
            _turn = Quaternion.Euler(entry.Rotation);
            root.transform.localScale = Vector3.one * entry.Scale;
            foreach (var child in root.GetComponentsInChildren<Transform>(true))
            {
                child.gameObject.layer = GameLayers.Zombie;
            }

            // The prefabs animate off-screen too; a crowd cannot afford that.
            root.GetComponent<Animator>().cullingMode = AnimatorCullingMode.CullUpdateTransforms;
            _renderers = root.GetComponentsInChildren<Renderer>(true);
            _shadows = new ShadowCastingMode[_renderers.Length];
            for (var i = 0; i < _renderers.Length; i++)
            {
                _shadows[i] = _renderers[i].shadowCastingMode;
            }
        }

        /// <summary>Null when the entry has no usable prefab.</summary>
        public static ModularZombieView TryBuild(ZombieCatalog catalog, AssetRegistry.Entry entry, Transform parent)
        {
            if (entry == null || entry.Prefab == null || !entry.Prefab.TryGetComponent<ModularZombie>(out _))
            {
                return null;
            }

            var root = Object.Instantiate(entry.Prefab, parent, false);
            var body = root.GetComponent<ModularZombie>();
            if (body.Ready)
            {
                return new ModularZombieView(catalog, root, body, entry);
            }

            Object.Destroy(root);
            return null;
        }

        public void Show(ZombieGhost ghost)
        {
            _root.SetActive(true);
            _body.FragmentSeconds = _catalog.Get(ghost.Definition).Settings.DebrisMs * 0.001f;
            Move(ghost);
            _body.Restore(ghost.Outfit, ghost.Loss, ghost.Dead, (ghost.Flags & ZombieKeyFlags.Moving) != 0,
                (ghost.Flags & ZombieKeyFlags.Running) != 0);
        }

        public void Place(ZombieGhost ghost, float cameraDistance)
        {
            Move(ghost);
            _body.SetMotion((ghost.Flags & ZombieKeyFlags.Moving) != 0, (ghost.Flags & ZombieKeyFlags.Running) != 0);
            var shadows = cameraDistance < (_castsShadows ? ShadowDistance + ShadowHysteresis : ShadowDistance);
            if (shadows != _castsShadows)
            {
                _castsShadows = shadows;
                for (var i = 0; i < _renderers.Length; i++)
                {
                    _renderers[i].shadowCastingMode = shadows ? _shadows[i] : ShadowCastingMode.Off;
                }
            }
        }

        public void Happened(ZombieGhost ghost, in ZombieEvent what)
        {
            switch (what.Kind)
            {
                case ZombieEventKind.Attack:
                    _body.TryAttackVariant((what.Data & 128) != 0, (uint)(what.Data & 127));
                    break;
                case ZombieEventKind.Sever:
                    _body.Sever(what.Part);
                    break;
                case ZombieEventKind.Death:
                    _body.Die();
                    break;
            }
        }

        public void Hide() => _root.SetActive(false);

        public void Destroy()
        {
            if (_root != null)
            {
                Object.Destroy(_root);
            }
        }

        private void Move(ZombieGhost ghost)
        {
            var turn = Quaternion.Euler(0f, ghost.Pose.Yaw, 0f);
            _root.transform.SetPositionAndRotation(ghost.Pose.Feet + turn * _offset, turn * _turn);
        }
    }
}
