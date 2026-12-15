using Game.Core;
using Game.Net;
using Game.Net.Combat;
using Game.Weapons;
using UnityEngine;

namespace Game.Player
{
    /// <summary>What <see cref="PlayerWeaponView.Show"/> needs each frame.</summary>
    public struct WeaponViewInput
    {
        /// <summary>Catalog index of the weapon in the hands (-1 = none).</summary>
        public int WeaponIndex;

        public WeaponAnimInput Anim;

        /// <summary>Degrees, positive = looking up.</summary>
        public float AimPitch;

        public Posture Posture;
    }

    /// <summary>
    /// The weapon in a player's hands (ADR 005 round 4, W14, W18, W19; client only, purely visual). Resolves the weapon's
    /// model by asset id (the owner's local art, else a <see cref="PlaceholderWeapon"/>), places it in front of the right
    /// shoulder along the look as <see cref="WeaponPoseModel"/> says, and puts both hands on it (<see cref="ArmIk"/>). Runs
    /// in LateUpdate, after the Animator wrote the frame and the motor placed the player, so the hands never lag behind the
    /// gun. Without a humanoid model (the capsule of a clean clone) only the weapon is shown. Every number comes from
    /// <see cref="WeaponVisualDefinition"/>. Models are kept per weapon, so switching back creates nothing, and no frame or
    /// shot allocates.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class PlayerWeaponView : MonoBehaviour
    {
        /// <summary>Without a model: the shoulder below the eye, and to its right.</summary>
        private static readonly Vector3 CapsuleShoulder = new Vector3(0.28f, -0.22f, 0.12f);

        [Tooltip("The committed registry; the git-ignored local override wins over it.")]
        [SerializeField] private AssetRegistry _registry;

        [SerializeField] private WeaponVisualDefinition _visuals;

        [Tooltip("Material of the placeholder weapons.")]
        [SerializeField] private Material _placeholderMaterial;

        [SerializeField] private CharacterVisual _visual;
        [SerializeField] private PlayerAnimationDriver _driver;

        private sealed class Model
        {
            public string ModelId;
            public string PrefabName;
            public GameObject Root;
            public Transform Transform;
            public Renderer[] Renderers;
            public WeaponVisualDefinition.Entry Entry;
            public WeaponVisualDefinition.HoldProfile Hold;
            public WeaponAnimTimings Timings;
            public Transform Slide, Bolt, Magazine;
            public Vector3 SlideRest, BoltRest, MagazineRest;
            public Quaternion BoltRotation, MagazineRotation;
        }

        private readonly WeaponPoseModel _model = new WeaponPoseModel();
        private Model[] _models;
        private Model _current;
        private int _index = -1;
        private bool _hidden;
        private bool _bound;
        private Animator _animator;
        private Renderer _body; // the weapon is drawn exactly when the body is
        private ArmIk _left, _right;
        private Transform _head;
        private Vector3 _headToShoulder; // rest pose, body space
        private Vector3 _leftLocal; // the left palm in the hold frame, last frame and when the phase changed
        private Quaternion _leftLocalRotation = Quaternion.identity;
        private Vector3 _leftFrom;
        private Quaternion _leftFromRotation = Quaternion.identity;
        private HandShape _leftShape = HandShape.Relaxed;
        private HandShape _leftShapeFrom = HandShape.Relaxed;
        private Vector3 _leftPole = Vector3.down, _leftPoleFrom = Vector3.down;
        private float _lastSettled = 1f;
        private float _lastYaw, _lastPitch;
        private bool _looked;

        /// <summary>The weapon model shown now, or null.</summary>
        public Transform Weapon => _current != null ? _current.Transform : null;

        public WeaponPoseModel PoseModel => _model;

        /// <summary>The numbers of the weapon shown now (for the animation review).</summary>
        public WeaponVisualDefinition.Entry ShownEntry => _current != null ? _current.Entry : default;

        /// <summary>The arms that hold the weapon; null without a humanoid model.</summary>
        public ArmIk LeftArm => _left;

        public ArmIk RightArm => _right;

        /// <summary>Catalog index of the weapon shown now (-1 = none).</summary>
        public int WeaponIndex => _index;

        /// <summary>
        /// The muzzle of the weapon in the hands; false without one (unarmed, melee). Read it after <see cref="Show"/> of the
        /// frame the shot is drawn in: a shot out of a sprint turns the weapon by about a metre at the muzzle.
        /// </summary>
        public bool TryGetMuzzle(out Vector3 muzzle)
        {
            if (_current == null || _current.Entry.Hold == WeaponHold.TwoHandedMelee)
            {
                muzzle = default;
                return false;
            }

            muzzle = _current.Transform.TransformPoint(_current.Entry.MuzzlePosition);
            return true;
        }

        /// <summary>A shot was shown: kick.</summary>
        public void Shot() => _model.Shot();

        /// <summary>A remote player's melee swing started.</summary>
        public void Swing() => _model.Swing();

        /// <summary>One frame, after the player and its body were placed.</summary>
        public void Show(in WeaponViewInput input, float dt)
        {
            if (GameInfo.IsDedicatedServer || _visuals == null)
            {
                return;
            }

            Bind();
            if (input.WeaponIndex != _index)
            {
                Equip(input.WeaponIndex, input.Anim.StageSecondsLeft < 0f);
            }

            if (_current == null)
            {
                _driver?.SetStance(0f, 0f, 0f, 0f);
                return;
            }

#if UNITY_EDITOR
            Refresh(_current); // numbers edited in play mode show at once
            _model.SetVisual(_current.Hold, _current.Entry);
#endif
            var anim = input.Anim;
            anim.Crouching = input.Posture == Posture.Crouch;
            Motion(ref anim, input.AimPitch, dt);
            var pose = _model.Update(anim, dt);
            _driver?.SetStance(pose.TorsoYaw, pose.HeadTilt, pose.TorsoPitch, pose.Steady);
            Hide(_body != null && (!_body.enabled || _body.forceRenderingOff));

            // The hold frame: at the right shoulder, along the look.
            var body = transform.rotation;
            var origin = _right != null ? _right.Shoulder.position
                : transform.position + body * (CapsuleShoulder + Vector3.up * HitboxLayout.Active.EyeHeight(input.Posture));
            if (_right != null && pose.Carry > 0f)
            {
                var half = _right.ShoulderHalf;
                var middle = (_right.Shoulder.position + _left.Shoulder.position) * 0.5f;
                origin = Vector3.Lerp(origin, middle + body * new Vector3(half, 0f, 0f), pose.Carry);
            }

            var look = body * Quaternion.Euler(-input.AimPitch * pose.PitchWeight, 0f, 0f);
            if (_head != null && pose.Aimed > 0f)
            {
                var turned = Quaternion.Euler(0f, _current.Hold.Aim.TorsoYaw, 0f) * _headToShoulder;
                origin = Vector3.Lerp(origin, _head.position + look * turned, pose.Aimed);
            }

            var weapon = _current.Transform;
            weapon.SetPositionAndRotation(origin + look * pose.Position, look * pose.Rotation);
            Move(_current, pose);
            if (_right == null || _hidden || !_body.isVisible)
            {
                return; // nobody sees the arms; the weapon stays placed for the muzzle
            }

            PlaceRightHand(pose, look);
            PlaceLeftHand(pose, origin, body, look);
        }

        /// <summary>How the body moves and turns, for the weapon's own weight.</summary>
        private void Motion(ref WeaponAnimInput anim, float pitch, float dt)
        {
            var yaw = transform.eulerAngles.y;
            if (_looked && dt > 0f)
            {
                anim.YawRate = Mathf.DeltaAngle(_lastYaw, yaw) / dt;
                anim.PitchRate = (pitch - _lastPitch) / dt;
            }

            _looked = true;
            _lastYaw = yaw;
            _lastPitch = pitch;
            if (_driver != null)
            {
                anim.Move = _driver.Move;
                anim.Landed = _driver.SinceLanding <= 0f;
            }
        }

        // ------------------------------------------------------------------ hands

        private void PlaceRightHand(in WeaponPose pose, Quaternion look)
        {
            var e = _current.Entry;
            var position = e.GripPosition;
            var rotation = Quaternion.Euler(e.GripEuler);
            var shape = e.GripShape;
            if (pose.Right.To != HandAnchor.Hold && pose.Right.Blend > 0f)
            {
                ActionPalm(pose, rotation, out var actionPosition, out var actionRotation);
                position = Vector3.Lerp(position, actionPosition, pose.Right.Blend);
                rotation = Quaternion.Slerp(rotation, actionRotation, pose.Right.Blend);
                if (e.Cycle == WeaponCycle.Bolt)
                {
                    shape = HandShape.Lerp(shape, HandShape.Pinch, pose.Right.Blend);
                }
            }

            var weapon = _current.Transform;
            _right.Pushed = pose.Push;
            var working = pose.Right.To == HandAnchor.Hold ? 0f : pose.Right.Blend;
            _right.Loose = 0f;
            _right.Solve(weapon.TransformPoint(position), weapon.rotation * rotation, look * new Vector3(1f, Mathf.Lerp(-1f, -0.45f, working), -0.1f), 1f); // the elbow off the stock
            _right.Shape(shape, 1f);
        }

        private void PlaceLeftHand(in WeaponPose pose, Vector3 origin, Quaternion body, Quaternion look)
        {
            LeftPalm(pose.Left.From, pose, origin, body, out var position, out var rotation);
            var moving = pose.Left.From == pose.Left.To ? 1f : pose.Left.Blend;
            var shape = LeftShape(pose.Left.From);
            var pole = LeftPole(pose.Left.From);
            if (pose.Left.To != pose.Left.From)
            {
                LeftPalm(pose.Left.To, pose, origin, body, out var toPosition, out var toRotation);
                position = Vector3.Lerp(position, toPosition, pose.Left.Blend);
                rotation = Quaternion.Slerp(rotation, toRotation, pose.Left.Blend);
                shape = HandShape.Lerp(shape, LeftShape(pose.Left.To), pose.Left.Blend);
                // The elbow is back before the hand goes down to the pouch, and stays back until it is up again.
                var back = pose.Left.To == HandAnchor.Pouch ? Mathf.Clamp01(pose.Left.Blend * 1.8f)
                    : pose.Left.From == HandAnchor.Pouch ? Mathf.Clamp01(pose.Left.Blend * 1.8f - 0.8f) : pose.Left.Blend;
                pole = Vector3.Slerp(pole, LeftPole(pose.Left.To), back);
                if (pose.MagazineInHand)
                {
                    // Straight out of the magazine well and straight in again, not across the other hand.
                    var b = pose.Left.Blend;
                    position -= _current.Transform.up * (0.28f * b * (1f - b));
                }
            }

            // Eased over a phase change, in the body's space.
            var inverse = Quaternion.Inverse(body);
            var local = inverse * (position - origin);
            var localRotation = inverse * rotation;
            if (pose.Settled < _lastSettled)
            {
                _leftFrom = _leftLocal;
                _leftFromRotation = _leftLocalRotation;
                _leftShapeFrom = _leftShape;
                _leftPoleFrom = _leftPole;
            }

            _lastSettled = pose.Settled;
            if (pose.Settled < 1f)
            {
                local = Vector3.Lerp(_leftFrom, local, pose.Settled);
                localRotation = Quaternion.Slerp(_leftFromRotation, localRotation, pose.Settled);
                shape = HandShape.Lerp(_leftShapeFrom, shape, pose.Settled);
                pole = Vector3.Lerp(_leftPoleFrom, pole, pose.Settled);
            }

            _leftLocal = local;
            _leftLocalRotation = localRotation;
            _leftShape = shape;
            _leftPole = pole;
            position = origin + body * local;
            rotation = body * localRotation;

            if (_current.Magazine != null && pose.MagazineInHand)
            {
                // The magazine goes where the hand goes, and turns with it.
                var weapon = _current.Transform;
                var turn = rotation * Quaternion.Inverse(weapon.rotation * Quaternion.Euler(_current.Entry.MagazineHandEuler));
                var rest = weapon.rotation * _current.MagazineRotation;
                var arm = weapon.TransformVector(_current.MagazineRest - _current.Entry.MagazinePosition);
                _current.Magazine.SetPositionAndRotation(position + turn * arm, turn * rest);
            }

            // Holding, the arm goes with the weapon; on its way with nothing in it the hand hangs loosely from the forearm.
            var hold = (pose.Left.From == HandAnchor.Hold ? 1f - moving : 0f) + (pose.Left.To == HandAnchor.Hold ? moving : 0f);
            var blend = pose.Left.From == pose.Left.To ? 0f : pose.Left.Blend;
            _left.Loose = pose.MagazineInHand ? 0f : 14f * blend * blend * (1f - blend) * (1f - blend);
            _left.Solve(position, rotation, Quaternion.Slerp(body, look, hold) * pole, pose.LeftArm);
            _left.Shape(shape, pose.LeftArm);
        }

        /// <summary>Where the left elbow goes: down and out, and back while the hand is at the pouch.</summary>
        private static Vector3 LeftPole(HandAnchor anchor) => anchor == HandAnchor.Pouch ? new Vector3(-1f, -0.1f, -0.9f)
            : anchor == HandAnchor.Hold ? new Vector3(-0.7f, -1f, -0.1f) : new Vector3(-1f, -0.8f, -0.35f);

        private HandShape LeftShape(HandAnchor anchor) => anchor == HandAnchor.Hold ? _current.Entry.SupportShape
            : anchor == HandAnchor.Pouch ? HandShape.Relaxed : HandShape.Pinch;

        private void LeftPalm(HandAnchor anchor, in WeaponPose pose, Vector3 origin, Quaternion body, out Vector3 position,
            out Quaternion rotation)
        {
            var e = _current.Entry;
            var weapon = _current.Transform;
            switch (anchor)
            {
                case HandAnchor.Magazine:
                    position = weapon.TransformPoint(e.MagazinePosition +
                                                     (e.ReloadMotion == WeaponReloadMotion.SwingOut ? Vector3.left * (0.05f * pose.MagazineOut) : Vector3.zero));
                    rotation = weapon.rotation * Quaternion.Euler(e.MagazineHandEuler);
                    return;
                case HandAnchor.Pouch:
                    position = origin + body * _current.Hold.Pouch;
                    rotation = body * Quaternion.Euler(54f, 8f, 87f);
                    return;
                case HandAnchor.Action:
                    position = weapon.TransformPoint(e.ActionPosition + Vector3.back * (e.SlideTravel * pose.Slide));
                    rotation = weapon.rotation * Quaternion.Euler(e.ActionHandEuler); // over the top of the slide
                    return;
                default:
                    position = weapon.TransformPoint(e.SupportHandPosition);
                    rotation = weapon.rotation * Quaternion.Euler(e.SupportHandEuler);
                    return;
            }
        }

        /// <summary>The right palm on the bolt or in the lever, in the weapon's space.</summary>
        private void ActionPalm(in WeaponPose pose, Quaternion grip, out Vector3 position, out Quaternion rotation)
        {
            var e = _current.Entry;
            if (e.Cycle == WeaponCycle.Lever)
            {
                var turn = Quaternion.Euler(e.ActionTravel * pose.Action, 0f, 0f);
                position = _current.BoltRest + turn * (e.ActionPosition - _current.BoltRest);
                rotation = Quaternion.Euler(e.ActionTravel * 0.3f * pose.Action, 0f, 0f) * grip; // the arm does the rest
                return;
            }

            position = e.ActionPosition + Vector3.back * (e.ActionTravel * pose.Action);
            rotation = Quaternion.Euler(-10f, -25f, -60f);
        }

        // ------------------------------------------------------------------ the model

        private static void Move(Model m, in WeaponPose pose)
        {
            var e = m.Entry;
            if (m.Slide != null)
            {
                m.Slide.localPosition = m.SlideRest + Vector3.back * (e.SlideTravel * pose.Slide);
            }

            if (m.Bolt != null)
            {
                if (e.Cycle == WeaponCycle.Lever)
                {
                    m.Bolt.localRotation = Quaternion.Euler(e.ActionTravel * pose.Action, 0f, 0f) * m.BoltRotation;
                }
                else
                {
                    m.Bolt.localPosition = m.BoltRest + Vector3.back * (e.ActionTravel * pose.Action);
                }
            }

            if (m.Magazine != null)
            {
                m.Magazine.localRotation = m.MagazineRotation;
                m.Magazine.localPosition = m.MagazineRest +
                                           (e.ReloadMotion == WeaponReloadMotion.SwingOut ? new Vector3(-0.05f, -0.012f, 0f) * pose.MagazineOut : Vector3.zero);
                var show = !pose.MagazineHidden;
                if (m.Magazine.gameObject.activeSelf != show)
                {
                    m.Magazine.gameObject.SetActive(show);
                }
            }
        }

        private void Equip(int index, bool playDraw)
        {
            var first = _index < 0;
            var held = _current != null;
            var palm = held ? _model.Pose.Position + _model.Pose.Rotation * _current.Entry.GripPosition : Vector3.zero;
            var palmRotation = held ? _model.Pose.Rotation * Quaternion.Euler(_current.Entry.GripEuler) : Quaternion.identity;
            _index = index;
            if (_current != null)
            {
                _current.Root.SetActive(false);
                _current = null;
            }

            var catalog = WeaponCatalog.Active;
            var weapons = catalog != null ? catalog.Weapons : null;
            if (weapons == null || index < 0 || index >= weapons.Length || weapons[index] == null)
            {
                return;
            }

            if (_models == null || _models.Length != weapons.Length)
            {
                _models = new Model[weapons.Length];
            }

            _current = _models[index] ?? (_models[index] = Build(weapons[index]));
            if (_current == null)
            {
                return;
            }

            _current.Root.SetActive(true);
            Hide(_hidden, true);
            _model.SetWeapon(_current.Hold, _current.Entry, _current.Timings, playDraw && !first);
            if (held)
            {
                _model.TakeFrom(palm, palmRotation);
            }
        }

        private Model Build(WeaponDefinition weapon)
        {
            var asset = AssetRegistry.Resolve(weapon.ModelId, _registry);
            var prefab = asset != null ? asset.Prefab : null;
            var model = new Model
            {
                ModelId = weapon.ModelId, PrefabName = prefab != null ? prefab.name : string.Empty,
                Timings = WeaponAnimTimings.Of(weapon),
            };
            if (!Refresh(model))
            {
                Debug.LogWarning($"[Weapon View] no visual entry for {weapon.ModelId}: it is not shown (WeaponVisuals.asset).");
                return null;
            }

            if (prefab != null && model.Entry.PrefabName != model.PrefabName)
            {
                Debug.LogWarning($"[Weapon View] {weapon.ModelId}: no hold values for the model '{model.PrefabName}'; using the placeholder.");
                prefab = null;
                model.PrefabName = string.Empty;
            }

            model.Root = prefab != null ? Instantiate(prefab) : PlaceholderWeapon.Create(model.Entry.Hold, _placeholderMaterial);
            model.Root.name = weapon.ModelId;
            model.Transform = model.Root.transform;
            model.Transform.SetParent(transform, false);
            foreach (var part in model.Root.GetComponentsInChildren<Transform>(true))
            {
                part.gameObject.layer = gameObject.layer;
            }

            foreach (var part in model.Root.GetComponentsInChildren<Collider>(true))
            {
                Destroy(part); // visual only
            }

            model.Renderers = model.Root.GetComponentsInChildren<Renderer>(true);
            model.Slide = Part(model, model.Entry.SlideChild, out model.SlideRest);
            model.Bolt = Part(model, model.Entry.BoltChild, out model.BoltRest);
            model.BoltRotation = model.Bolt != null ? model.Bolt.localRotation : Quaternion.identity;
            model.Magazine = Part(model, model.Entry.MagazineChild, out model.MagazineRest);
            model.MagazineRotation = model.Magazine != null ? model.Magazine.localRotation : Quaternion.identity;
            return model;
        }

        private bool Refresh(Model model)
        {
            if (!_visuals.TryFind(model.ModelId, model.PrefabName, out var entry))
            {
                return false;
            }

            model.Entry = entry;
            model.Hold = _visuals.FindHold(entry.Hold);
            return model.Hold != null;
        }

        private static Transform Part(Model model, string name, out Vector3 rest)
        {
            var part = string.IsNullOrEmpty(name) ? null : model.Transform.Find(name);
            if (part == null && !string.IsNullOrEmpty(name))
            {
                Debug.LogWarning($"[Weapon View] {model.ModelId}: the model has no part '{name}'.");
            }

            rest = part != null ? part.localPosition : Vector3.zero;
            return part;
        }

        /// <summary>Follows the body: hidden with it before a remote player is drawn and while the camera is inside it.</summary>
        private void Hide(bool hidden, bool force = false)
        {
            if (hidden == _hidden && !force)
            {
                return;
            }

            _hidden = hidden;
            foreach (var r in _current.Renderers)
            {
                r.forceRenderingOff = hidden;
            }
        }

        /// <summary>The body's bones, read once while the model still stands in its rest pose.</summary>
        private void Bind()
        {
            if (_bound)
            {
                return;
            }

            _bound = true;
            if (_visual != null)
            {
                _visual.EnsureBuilt();
                _animator = _visual.Animator;
                _body = _visual.Instance != null ? _visual.Instance.GetComponentInChildren<SkinnedMeshRenderer>() : null;
            }

            if (_body == null)
            {
                _body = GetComponentInChildren<MeshRenderer>();
            }

            if (_animator != null && _animator.isHuman)
            {
                var left = new ArmIk(_animator, true);
                var right = new ArmIk(_animator, false);
                if (left.Valid && right.Valid)
                {
                    _left = left;
                    _right = right;
                    _head = _animator.GetBoneTransform(HumanBodyBones.Head);
                    _headToShoulder = _head != null ? _animator.transform.InverseTransformVector(right.Shoulder.position - _head.position) : Vector3.zero;
                }
            }
        }

        private void Awake()
        {
            if (!GameInfo.IsDedicatedServer)
            {
                Bind(); // before the Animator's first frame moves the bones
            }
        }
    }
}
