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
        /// <summary>From this detail level on (about 20 m away, farther when aiming) small gear is not drawn.</summary>
        private const int CoarseLevel = 2;

        private readonly ZombieCatalog _catalog;
        private readonly GameObject _root;
        private readonly ModularZombie _body;
        private readonly Renderer[] _renderers;
        private readonly ShadowCastingMode[] _shadows;
        private readonly SkinnedMeshRenderer[] _skins;
        private readonly Animator _animator;
        private readonly Vector3 _offset;
        private readonly Quaternion _turn;
        private bool _castsShadows = true;
        private float _cameraDistance;
        private readonly ZombieMeshBank _bank;
        private int _detail = -1;
        private readonly ZombieAudio _audio;
        private readonly ZombieArmorLook _armor;
        private ZombieFlinch _flinch;
        private bool _alert;

        private ModularZombieView(ZombieCatalog catalog, GameObject root, ModularZombie body, AssetRegistry.Entry entry)
        {
            _catalog = catalog;
            _root = root;
            _body = body;
            _bank = entry.Data as ZombieMeshBank;
            if (!body.Fits(_bank)) _bank = null; // no lighter meshes, or those of another prefab: the original at every distance
            _offset = entry.Offset;
            _turn = Quaternion.Euler(entry.Rotation);
            root.transform.localScale = Vector3.one * entry.Scale;
            foreach (var child in root.GetComponentsInChildren<Transform>(true))
            {
                child.gameObject.layer = GameLayers.Zombie;
            }

            _armor = new ZombieArmorLook(root.transform);
            // The prefabs animate off-screen too; a crowd cannot afford that.
            _animator = root.GetComponent<Animator>();
            _audio = Voice(root);
            _animator.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
            _skins = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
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

        /// <summary>Its voice, when this machine has the sounds (<see cref="ZombieAudio"/> stays silent without a bank).</summary>
        private static ZombieAudio Voice(GameObject root)
        {
            var bank = AssetRegistry.Resolve(SoundBankId, null)?.Data as ZombieSoundBank;
            if (bank == null || GameInfo.IsDedicatedServer)
            {
                return null;
            }

            if (!root.TryGetComponent<ZombieAudio>(out var audio)) audio = root.AddComponent<ZombieAudio>();
            audio.bank = bank;
            return audio;
        }

        /// <summary>The zombies' sounds and when each animation makes them, in the local registry.</summary>
        public const string SoundBankId = "sound.zombie.infected";

        public bool InView => _body.InView;
        public bool Settled => _body.Settled;
        public bool Low => _body.Low;

        public void Flinch(Vector3 direction, float strength)
        {
            if (!_body.Settled) _flinch.Hit(direction, _body.NeedsCrawl ? strength * 0.4f : strength);
        }

        public void Show(ZombieGhost ghost)
        {
            _alert = (ghost.Flags & ZombieKeyFlags.Alert) != 0; // one that was already after somebody does not shout now
            _cameraDistance = 0f;
            _flinch = default;
            _root.SetActive(true);
            _armor.Show(_catalog.Get(ghost.Definition).Settings.HelmetHits > 0 && !ghost.HelmetLost);
            _body.FragmentSeconds = _catalog.Get(ghost.Definition).Settings.DebrisMs * 0.001f;
            Move(ghost);

            // Take the pose now: a far body is baked in this frame, and must not show the pose of the last one to use it.
            _animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            _animator.Update(0f);
            _body.Restore(ghost.Outfit, ghost.Loss, ghost.Dead, (ghost.Flags & ZombieKeyFlags.Moving) != 0,
                (ghost.Flags & ZombieKeyFlags.Running) != 0);
            _animator.Update(0f);
            _animator.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
        }

        public void Place(ZombieGhost ghost, in ZombieDraw how)
        {
            Move(ghost);
            _cameraDistance = how.Distance;
            var alert = (ghost.Flags & ZombieKeyFlags.Alert) != 0;
            if (alert && !_alert && !ghost.Dead && _audio != null)
            {
                _audio.PlayAlert(ghost.Index % 4 == 0);
            }

            _alert = alert;
            _body.SetMotion((ghost.Flags & ZombieKeyFlags.Moving) != 0, (ghost.Flags & ZombieKeyFlags.Running) != 0);
            SetShadows(how.Shadow);
            var freezes = !how.FullMotion && !_body.Frozen;
            if (how.FullMotion || how.Pose || freezes)
            {
                SetDetail(how.Detail);
            }

            if (how.FullMotion || freezes)
            {
                _body.SetFrozen(!how.FullMotion); // bakes when it freezes
            }
            else if (how.Pose)
            {
                _body.Rebake();
            }
        }

        private void SetShadows(bool on)
        {
            if (on == _castsShadows)
            {
                return;
            }

            _castsShadows = on;
            for (var i = 0; i < _renderers.Length; i++)
            {
                _renderers[i].shadowCastingMode = on ? _shadows[i] : ShadowCastingMode.Off;
            }

            _body.CopyShadows();
        }

        private void SetDetail(int level)
        {
            if (level == _detail)
            {
                return;
            }

            _detail = level;
            _body.SetDetail(_bank, level);
            _armor.SetMeshes(_bank, level);
            _armor.SetDetail(level < CoarseLevel);
            foreach (var skin in _skins)
            {
                skin.quality = ZombieMeshBank.BonesPerVertex(level) == 1 ? SkinQuality.Bone1 : SkinQuality.Bone2;
            }
        }

        public void Happened(ZombieGhost ghost, in ZombieEvent what)
        {
            switch (what.Kind)
            {
                case ZombieEventKind.Attack:
                    _body.ConfirmedAttack((what.Data & 128) != 0, (uint)(what.Data & 127),
                        _catalog.Get(ghost.Definition).Settings.Attack(ghost.Loss).CommitMs * 0.001f);
                    break;
                case ZombieEventKind.Sever:
                    _body.Sever(what.Part, debris: _cameraDistance < BloodFx.MaxDistance);
                    break;
                case ZombieEventKind.Death:
                    _body.Die();
                    break;
                case ZombieEventKind.HelmetLost:
                    _armor.Drop(Quaternion.Euler(0f, ZombieKey.UnpackYaw(what.Direction), 0f) * Vector3.back,
                        _body.FragmentSeconds, _cameraDistance < BloodFx.MaxDistance);
                    break;
            }
        }

        public void Count()
        {
            if (_body.Frozen) CrowdDrawStats.Frozen++;
            else CrowdDrawStats.FullMotion++;
            if (_body.InView) CrowdDrawStats.Drawn++;
            if (_animator.enabled) CrowdDrawStats.AnimatorSteps++;
            CrowdDrawStats.PerDetail[Mathf.Clamp(_detail, 0, CrowdDrawStats.PerDetail.Length - 1)]++;
        }

        public void Hide()
        {
            if (_root != null)
            {
                _body.SetFrozen(false);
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

        private void Move(ZombieGhost ghost)
        {
            var turn = Quaternion.Euler(0f, ghost.Pose.Yaw, 0f);
            _root.transform.SetPositionAndRotation(ghost.Pose.Feet + turn * _offset, _flinch.Turn(Time.time) * turn * _turn);
        }
    }
}
