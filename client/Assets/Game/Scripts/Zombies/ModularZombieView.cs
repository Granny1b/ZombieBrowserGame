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

        /// <summary>Beyond this distance a body never moves at the full frame rate.</summary>
        public const float FullMotionDistance = 25f;
        private const float FarPosesPerSecond = 10f;

        /// <summary>Nearer, but not among the <see cref="ZombieViews.FullMotionCount"/> nearest.</summary>
        private const float CrowdedPosesPerSecond = 15f;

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
        private bool _far;
        private float _nextPose;
        private int _corpseFrames;
        private readonly ZombieAudio _audio;
        private readonly ZombieArmorLook _armor;
        private ZombieFlinch _flinch;
        private bool _alert;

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
            _animator.enabled = true;
            _corpseFrames = 0;
            SetFar(false);
            _body.SetFrozen(false);
            _armor.Show(_catalog.Get(ghost.Definition).Settings.HelmetHits > 0 && !ghost.HelmetLost);
            _nextPose = Time.time + Beat(ghost) / FarPosesPerSecond;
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

        /// <summary>0..1, different for neighbours, so that they do not all get their pose in the same frame.</summary>
        private static float Beat(ZombieGhost ghost) => Mathf.Repeat(ghost.Index * 0.618034f, 1f);

        public void Place(ZombieGhost ghost, float cameraDistance, bool fullMotion)
        {
            Move(ghost);
            _cameraDistance = cameraDistance;
            var alert = (ghost.Flags & ZombieKeyFlags.Alert) != 0;
            if (alert && !_alert && !ghost.Dead && _audio != null)
            {
                _audio.PlayAlert(ghost.Index % 4 == 0);
            }

            _alert = alert;
            _body.SetMotion((ghost.Flags & ZombieKeyFlags.Moving) != 0, (ghost.Flags & ZombieKeyFlags.Running) != 0);
            var shadows = cameraDistance < (_castsShadows ? ShadowDistance + ShadowHysteresis : ShadowDistance);
            if (shadows != _castsShadows)
            {
                _castsShadows = shadows;
                for (var i = 0; i < _renderers.Length; i++)
                {
                    _renderers[i].shadowCastingMode = shadows ? _shadows[i] : ShadowCastingMode.Off;
                }

                if (_body.Frozen)
                {
                    _body.Rebake(); // the copies take over the shadow setting
                }
            }

            if (_body.Settled)
            {
                KeepCorpse();
                return;
            }

            SetFar(cameraDistance > (_far ? FullMotionDistance : FullMotionDistance + ShadowHysteresis));
            _body.SetFrozen(_far || !fullMotion);
            if (_body.Frozen && Time.time >= _nextPose && _body.BakedInView)
            {
                var interval = 1f / (_far ? FarPosesPerSecond : CrowdedPosesPerSecond);
                _nextPose = Mathf.Max(_nextPose + interval, Time.time + interval * (0.5f + 0.5f * Beat(ghost)));
                _body.Rebake();
            }

            _armor.Follow(_body);
        }

        /// <summary>A corpse that lies still becomes plain meshes, once, and its Animator stops.</summary>
        private void KeepCorpse()
        {
            if (_corpseFrames > 2)
            {
                return;
            }

            _body.SetFrozen(true); // also makes the Animator write the final pose when the body is off screen
            if (++_corpseFrames > 2)
            {
                _body.Rebake();
                _animator.enabled = false;
                _armor.Release(); // the bones stay as they were baked
            }
            else
            {
                _armor.Follow(_body);
            }
        }

        private void SetFar(bool far)
        {
            if (far == _far && _skins[0].quality != SkinQuality.Auto)
            {
                return;
            }

            _far = far;
            _armor.SetDetail(!far);
            foreach (var skin in _skins)
            {
                skin.quality = far ? SkinQuality.Bone1 : SkinQuality.Bone2;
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
            CrowdDrawStats.PerDetail[0]++;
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

        private void Move(ZombieGhost ghost)
        {
            var turn = Quaternion.Euler(0f, ghost.Pose.Yaw, 0f);
            _root.transform.SetPositionAndRotation(ghost.Pose.Feet + turn * _offset, _flinch.Turn(Time.time) * turn * _turn);
        }
    }
}
