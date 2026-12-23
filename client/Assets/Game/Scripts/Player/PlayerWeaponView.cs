using Game.Core;
using Game.Net;
using Game.Net.Combat;
using Game.Weapons;
using UnityEngine;
using UnityEngine.Rendering;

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
        public static readonly Vector3 CapsuleShoulder = new Vector3(0.28f, -0.22f, 0.12f);

        [Tooltip("The committed registry; the git-ignored local override wins over it.")]
        [SerializeField] private AssetRegistry _registry;

        [SerializeField] private WeaponVisualDefinition _visuals;

        [Tooltip("Material of the placeholder weapons.")]
        [SerializeField] private Material _placeholderMaterial;

        [SerializeField] private CharacterVisual _visual;
        [SerializeField] private PlayerAnimationDriver _driver;

        /// <summary>The child of a local weapon model that is the whole weapon in one mesh (<c>LocalWeaponSetup</c>).</summary>
        public const string WholeChild = "Whole";

        private sealed class Model
        {
            public string ModelId;
            public string PrefabName;
            public GameObject Root;
            public Transform Transform;
            public Renderer[] Renderers; // its parts
            public Renderer Whole; // the same in one piece, only with the local art
            public WeaponVisualDefinition.Entry Entry;
            public WeaponVisualDefinition.HoldProfile Hold;
            public WeaponAnimTimings Timings;
            public Transform Slide, Bolt, Magazine;
            public Vector3 SlideRest, BoltRest, MagazineRest;
            public Quaternion BoltRotation, MagazineRotation;
            public Transform StowedOn; // the bone it hangs on, put away
            public Vector3 StowShift; // beside another long gun
            public Transform Mount; // its place on the worn gear; null = the hold profile says where it hangs
            public HandRound Round;
            public BodyMotion Swing; // recorded, on the owner's PC only
        }

        /// <summary>The right hand on its way between two weapons rests here: in front of the body, below the shoulder.</summary>
        private static readonly Vector3 RightRest = new Vector3(0.07f, -0.1f, 0.25f);

        private static readonly Quaternion RightRestRotation = Quaternion.LookRotation(new Vector3(-0.2f, 0.35f, 1f), new Vector3(1f, 0.5f, 0f));

        /// <summary>Up over the shoulder or down from behind it the hand comes by here: in front of the shoulder, the elbow ahead.</summary>
        private static readonly Vector3 RightOver = new Vector3(0.05f, 0.08f, 0.14f);

        private static readonly Quaternion RightOverRotation = Quaternion.LookRotation(new Vector3(0f, 1f, -0.35f), new Vector3(0.75f, 0.2f, 0.6f));

        /// <summary>Seconds in which an arm that lets go of its last weapon falls back to the body's clip.</summary>
        private const float ReleaseSeconds = 0.3f;

        private readonly WeaponPoseModel _model = new WeaponPoseModel();
        private Model[] _models;
        private Model _current;
        private int _index = -1;
        private bool _hidden;
        private Camera _camera;
        private int _detail;
        private const float HipFar = 15f, CarriedFar = 35f; // metres from the camera
        private bool _bound;
        private Animator _animator;
        private Renderer _body; // the weapon is drawn exactly when the body is
        private WornGear _gear; // null without the art
        private int _mounts = -1; // the gear's version the weapons hang on
        private int _lane = -1; // the long gun that was in the hands last: the back has room for one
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
        private ArmIk.Joints _rightJoints, _rightFrom; // the right arm: last frame, and when it left the last grip
        private bool _rightKnown; // last frame's arm was posed
        private bool _rightHigh, _rightFromHigh; // the hand is up behind the shoulder
        private HandShape _rightShape = HandShape.Relaxed;
        private float _release; // 1..0: the right hand lets go of the last weapon
        private bool _rightFree = true; // it comes from the body's clip, not from another weapon
        private readonly int[] _carried = { -1, -1, -1, -1 }; // catalog index per slot, shown on the body while not in the hands
        private bool _hangCarried, _carryKnown;
        private Vector3 _sunk; // how far the weapon has slid down on the back without a hand on it, world
        private int _next = NoWeapon; // a remote player's next weapon, while the old one is put away
        private Transform _spine, _upperChest;
        private Quaternion _spineToBody = Quaternion.identity, _chestToBody = Quaternion.identity;
        private Vector3 _hipOnSpine, _shoulderOnChest;
        private const float AcrossTheBack = 10f; // degrees a long gun leans with its stock behind the head: beside it, it hides an aimed pistol
        private Transform _thigh;
        private const float LegSwing = 0.35f, HangsUpright = 0.7f; // shares: of the leg's swing to the front and back, of the hips' turn it does not follow
        private Quaternion _thighToBody = Quaternion.identity;
        private float _lastYaw, _lastPitch;
        private bool _looked;
        private Vector3 _muzzleFrame; // the hold frame of the last frame shown
        private Quaternion _muzzleLook = Quaternion.identity, _muzzleOrbit = Quaternion.identity;

        private const int NoWeapon = int.MinValue;

        /// <summary>From where the hand leaves a long gun to where it hangs, and from there to the second one (metres, the chest's space).</summary>
        private static readonly Vector3 AgainstThePack = new Vector3(-0.15f, -0.08f, -0.17f), BesideTheOther = new Vector3(0.055f, 0f, -0.02f);

        /// <summary>Looking down from the hip: the share of the pitch the arms do not follow. Looking far up or down: metres ahead.</summary>
        private const float ArmsStayUp = 0.22f, ArmsAhead = 0.08f;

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
        /// frame the shot is drawn in. A shot out of a sprint is drawn from where the weapon will be in a moment.
        /// </summary>
        public bool TryGetMuzzle(out Vector3 muzzle)
        {
            if (_current == null || _current.Entry.Hold == WeaponHold.TwoHandedMelee)
            {
                muzzle = default;
                return false;
            }

            var point = _current.Entry.MuzzlePosition;
            muzzle = _model.Fired ? _muzzleFrame + _muzzleOrbit * _model.Level.Position + _muzzleLook * (Quaternion.Euler(_model.Level.Euler) * point)
                : _current.Transform.TransformPoint(point);
            return true;
        }

        /// <summary>
        /// What the player carries, catalog indexes per slot (-1 = nothing): all of it hangs on the body while it is not in the
        /// hands. Call it when it changes, or every frame.
        /// </summary>
        public void Carry(int primary, int secondary, int sidearm, int melee)
        {
            _carryKnown = true;
            if (_carried[0] == primary && _carried[1] == secondary && _carried[2] == sidearm && _carried[3] == melee)
            {
                return;
            }

            (_carried[0], _carried[1], _carried[2], _carried[3]) = (primary, secondary, sidearm, melee);
            _hangCarried = true;
        }

        private void HangCarried()
        {
            var weapons = WeaponCatalog.Active != null ? WeaponCatalog.Active.Weapons : null;
            if (!_hangCarried || weapons == null)
            {
                return;
            }

            _hangCarried = false;
            Mounts(weapons);
            var lane = _gear != null ? LaneGun(weapons) : -1;
            foreach (var model in _models ?? System.Array.Empty<Model>())
            {
                if (model != null && model != _current)
                {
                    model.Root.SetActive(false); // what is no longer carried
                    model.StowedOn = null;
                }
            }

            for (var slot = 0; slot < _carried.Length; slot++)
            {
                var model = Find(weapons, _carried[slot]);
                if (model == null)
                {
                    continue;
                }

                model.StowShift = slot == 1 && Find(weapons, _carried[0]) is Model first && !first.Hold.StowOnHip && !model.Hold.StowOnHip
                    ? BesideTheOther : Vector3.zero;
                if (model != _current && (model.Mount == null || !IsLong(model) || _carried[slot] == lane))
                {
                    Hang(model);
                    model.Root.SetActive(true);
                }
            }

            Hide(_hidden, true);
        }

        /// <summary>The gear gets ready for what is carried, and each weapon learns its place on it.</summary>
        private void Mounts(WeaponDefinition[] weapons)
        {
            if (_gear == null)
            {
                return;
            }

            bool back = false, sidearm = false;
            for (var slot = 0; slot < _carried.Length; slot++)
            {
                Need(Find(weapons, _carried[slot]), ref back, ref sidearm);
            }

            Need(_current, ref back, ref sidearm);
            _gear.Carry(back, sidearm);
            _mounts = _gear.MountVersion;
            foreach (var model in _models ?? System.Array.Empty<Model>())
            {
                if (model != null)
                {
                    model.Mount = _gear.Mount(model.ModelId, IsSidearm(model));
                }
            }
        }

        private static void Need(Model model, ref bool back, ref bool sidearm)
        {
            sidearm |= model != null && IsSidearm(model);
            back |= model != null && !IsSidearm(model);
        }

        private static bool IsSidearm(Model model) => model.Hold.Hold == WeaponHold.Pistol;

        private static bool IsLong(Model model) => !model.Hold.StowOnHip;

        /// <summary>
        /// The long gun that hangs on the worn gear, which has room for one: none while a long gun is in the hands, else the one
        /// that was there last, else the first one carried.
        /// </summary>
        private int LaneGun(WeaponDefinition[] weapons)
        {
            if (_current != null && IsLong(_current))
            {
                return -1;
            }

            return _lane >= 0 && System.Array.IndexOf(_carried, _lane) >= 0 ? _lane
                : Find(weapons, _carried[0]) != null ? _carried[0] : _carried[1];
        }

        /// <summary>The model of a catalog weapon, built when it is first needed; null for no weapon.</summary>
        private Model Find(WeaponDefinition[] weapons, int index)
        {
            if (index < 0 || index >= weapons.Length || weapons[index] == null)
            {
                return null;
            }

            if (_models == null || _models.Length != weapons.Length)
            {
                _models = new Model[weapons.Length];
            }

            return _models[index] ?? (_models[index] = Build(weapons[index]));
        }

        /// <summary>A shot was shown: kick.</summary>
        public void Shot()
        {
            TakeNext();
            _model.Shot();
        }

        /// <summary>A remote player's melee swing started.</summary>
        public void Swing()
        {
            TakeNext();
            _model.Swing();
        }

        /// <summary>A remote player uses the weapon it changed to: it is in the hands now.</summary>
        private void TakeNext()
        {
            if (_next != NoWeapon)
            {
                Equip(_next, false);
            }
        }

        /// <summary>One frame, after the player and its body were placed.</summary>
        public void Show(in WeaponViewInput input, float dt)
        {
            if (GameInfo.IsDedicatedServer || _visuals == null)
            {
                return;
            }

            Bind();
            Change(input, dt);
            _hangCarried |= _gear != null && _gear.MountVersion != _mounts;
            HangCarried();
            Detail();
            FollowBody();
            if (_current == null)
            {
                SwingWithTheLeg();
                _driver?.SetStance(0f, 0f, 0f, 0f);
                LetGo(dt);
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
            _driver?.SetStance(pose.TorsoYaw, pose.HeadTilt, pose.TorsoPitch, pose.Steady, pose.HipShift, pose.HipYaw, pose.Aimed);
            _driver?.SetStep(pose.Step);
            var recorded = _upperChest != null && _driver != null ? pose.Recorded : 0f;
            if (recorded > 0f)
            {
                _driver.Follow(pose.Motion, recorded, input.AimPitch);
            }

            SwingWithTheLeg();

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

            // From the hip the weapon points where the player looks, but the arms go only part of the way down with it: else it
            // would end up inside the belly. Far up it moves ahead a little, the stock off the shoulder.
            var pitch = input.AimPitch * pose.PitchWeight;
            var free = 1f - pose.Aimed;
            var orbit = pitch < 0f ? body * Quaternion.Euler(-pitch * (1f - ArmsStayUp * free), 0f, 0f) : look;
            var ahead = Mathf.Sin(pitch * Mathf.Deg2Rad);
            _muzzleFrame = origin + look * new Vector3(0f, 0f, ArmsAhead * free * ahead * ahead);
            _muzzleLook = look;
            _muzzleOrbit = orbit;
            var place = _muzzleFrame + orbit * pose.Position;
            _sunk = Vector3.zero;
            var turn = look * pose.Rotation;
            if (pose.Stow > 0f)
            {
                StowPlace(_current, body, pose.RightGrip, out var stowed, out var stowedTurn);
                if (pose.RightGrip < 1f)
                {
                    StowPlace(_current, body, 1f, out var held, out _);
                    _sunk = (stowed - held) * pose.Stow;
                }

                place = Vector3.Lerp(place, stowed, pose.Stow) + body * (_current.Entry.OwnPoses ? _current.Entry.OwnStowArc : _current.Hold.StowArc) * (pose.Stow * (1f - pose.Stow));
                // Nearly half a turn: always the same way round, also while the weapon is not quite in the passing pose yet.
                turn *= Quaternion.Slerp(Quaternion.identity, Quaternion.Inverse(body * pose.PassingRotation) * stowedTurn, pose.Stow);
            }

            if (recorded > 0f)
            {
                var chest = _upperChest.rotation * _chestToBody;
                place = Vector3.Lerp(place, _upperChest.position + chest * pose.Motion.WeaponPosition, recorded);
                turn = Quaternion.Slerp(turn, chest * pose.Motion.WeaponRotation, recorded);
            }

            var weapon = _current.Transform;
            weapon.SetPositionAndRotation(InReach(place, turn, look, pose), turn);
            Move(_current, pose);
            if (_right == null || _hidden || !_body.isVisible)
            {
                _rightKnown = false;
                return; // nobody sees the arms; the weapon stays placed for the muzzle
            }

            PlaceRightHand(pose, body, look);
            PlaceLeftHand(pose, origin, body, look);
        }

        /// <summary>Puts the weapon of <paramref name="input"/> in the hands; a remote player's old one is put away first.</summary>
        private void Change(in WeaponViewInput input, float dt)
        {
            var wanted = input.WeaponIndex;
            if (_next != NoWeapon)
            {
                if (wanted == _index)
                {
                    _next = NoWeapon;
                    Equip(wanted, false); // back to the weapon that is still in the hands
                }
                else if (_model.PuttingAway(dt))
                {
                    _next = wanted;
                }
                else
                {
                    Equip(wanted, true);
                }

                return;
            }

            if (wanted == _index)
            {
                return;
            }

            var weapons = WeaponCatalog.Active != null ? WeaponCatalog.Active.Weapons : null;
            var next = weapons != null && wanted >= 0 && wanted < weapons.Length ? weapons[wanted] : null;
            if (input.Anim.StageSecondsLeft < 0f && _current != null && next != null)
            {
                _next = wanted;
                _model.PutAway(next.EquipMs / 1000f);
                return;
            }

            Equip(wanted, input.Anim.StageSecondsLeft < 0f);
        }

        /// <summary>
        /// Looking far up or down, or bent down, the shoulders stay behind: the weapon comes closer, so both hands stay on it.
        /// The shortest way from the hip, along the look while aiming: there the sights stay before the eye.
        /// </summary>
        private Vector3 InReach(Vector3 place, Quaternion turn, Quaternion look, in WeaponPose pose)
        {
            if (_left == null || !_current.Entry.HasSupportHand || pose.LeftArm <= 0f || pose.Passing >= 1f)
            {
                return place;
            }

            var wrist = place + turn * _left.Wrist(_current.Entry.SupportHandPosition, Quaternion.Euler(_current.Entry.SupportHandEuler)) - _left.Shoulder.position;
            var along = Vector3.Slerp(wrist.normalized, look * Vector3.forward, pose.Aimed);
            var forward = Vector3.Dot(wrist, along);
            var most = _left.Reach * 0.985f;
            var room = most * most - (wrist - along * forward).sqrMagnitude;
            var back = forward - Mathf.Sqrt(Mathf.Max(0f, room));
            const float soft = 0.03f; // it starts to come a little before the arm is at its end, not with a jerk there
            back = back > soft ? back : back > -soft ? (back + soft) * (back + soft) / (4f * soft) : 0f;
            var held = 1f - pose.Passing; // on its way to the body the left hand has let go
            held *= 1f - pose.Recorded; // a recorded motion is within reach as it is
            return back > 0f ? place - along * (Mathf.Min(back, 0.2f) * pose.LeftArm * held * held * held) : place;
        }

        // ------------------------------------------------------------------ put away

        /// <summary>
        /// Where a weapon hangs on the body, world. On the back it lies against the pack; a hand on it
        /// (<paramref name="grip"/> 1) holds it a little away, clear of the arm.
        /// </summary>
        private void StowPlace(Model model, Quaternion body, float grip, out Vector3 position, out Quaternion rotation)
        {
            if (model.Mount != null)
            {
                position = model.Mount.position;
                rotation = model.Mount.rotation;
                return;
            }

            var hold = model.Hold;
            var bone = StowBone(model);
            var offset = hold.StowPosition + model.Entry.StowOffset;
            var across = Quaternion.identity;
            if (!hold.StowOnHip)
            {
                var held = Mathf.SmoothStep(0f, 1f, grip * 1.8f - 0.8f);
                offset += model.StowShift + AgainstThePack * (1f - held);
                across = Quaternion.Euler(0f, 0f, AcrossTheBack * (1f - held));
            }

            if (bone == null)
            {
                position = transform.position + body * (CapsuleShoulder + Vector3.up * (hold.StowOnHip ? 0.9f : 1.5f) + offset); // the capsule of a clean clone
                rotation = body * Quaternion.Euler(hold.StowEuler);
                return;
            }

            var axes = bone.rotation * (hold.StowOnHip ? _spineToBody : _chestToBody);
            position = bone.TransformPoint(hold.StowOnHip ? _hipOnSpine : _shoulderOnChest) + axes * offset;
            if (BesideTheLeg(model))
            {
                axes = Quaternion.Slerp(axes, body, HangsUpright); // the hips turn and tip in side steps, the axe hangs down
                // Out with the leg as far as it goes, else a wide step puts the leg through the shaft; to the front and back only a little.
                var leg = Quaternion.Inverse(axes) * (_thigh.rotation * (_thighToBody * Vector3.down));
                var forward = Mathf.Atan2(leg.z, -leg.y) * Mathf.Rad2Deg;
                var outward = Mathf.Atan2(leg.x, new Vector2(leg.y, leg.z).magnitude) * Mathf.Rad2Deg;
                axes *= Quaternion.Euler(-forward * LegSwing, 0f, Mathf.Max(outward, -4f));
            }

            rotation = axes * across * Quaternion.Euler(hold.StowEuler);
        }

        private Transform StowBone(Model model) => model.Mount != null ? model.Mount : model.Hold.StowOnHip ? _spine : _upperChest;

        private bool BesideTheLeg(Model model) => _thigh != null && model.Mount == null && model.Hold.StowOnHip && model.Hold.Hold == WeaponHold.TwoHandedMelee;

        /// <summary>A long shaft on the hip gives way to the leg: placed again every frame, the rest hangs on its bone.</summary>
        private void SwingWithTheLeg()
        {
            if (_thigh == null || _models == null || _body == null || !_body.isVisible)
            {
                return;
            }

            foreach (var model in _models)
            {
                if (model != null && model.StowedOn != null && model != _current && BesideTheLeg(model))
                {
                    StowPlace(model, transform.rotation, 0f, out var position, out var rotation);
                    model.Transform.SetPositionAndRotation(position, rotation);
                }
            }
        }

        private static bool SamePlace(Model a, Model b) => a.Mount != null || b.Mount != null ? IsLong(a) && IsLong(b) || a.Mount == b.Mount : a.Hold.StowOnHip == b.Hold.StowOnHip &&
            (a.Hold.StowOnHip ? a.Hold.Hold == b.Hold.Hold : a.StowShift == b.StowShift);

        /// <summary>The weapon leaves the hands: it stays on the body, and nothing moves it there but the bone it hangs on.</summary>
        private void Hang(Model model)
        {
            StowPlace(model, transform.rotation, 0f, out var position, out var rotation);
            foreach (var other in _models)
            {
                if (other != null && other != model && other.StowedOn != null && SamePlace(other, model))
                {
                    other.Root.SetActive(false); // one weapon in a place
                    other.StowedOn = null;
                }
            }

            var bone = StowBone(model);
            model.StowedOn = bone != null ? bone : transform;
            model.Transform.SetPositionAndRotation(position, rotation);
            model.Transform.SetParent(model.StowedOn, true);
            Rest(model);
            Shadow(model, false);
            model.Round?.Show(false);
        }

        /// <summary>The right arm after its last weapon: back to the body's clip.</summary>
        private void LetGo(float dt)
        {
            if (_release <= 0f || _right == null || _body == null || !_body.isVisible)
            {
                _release = 0f;
                return;
            }

            _release -= dt / ReleaseSeconds;
            _right.Write(ArmIk.Joints.Mix(_right.Read(), _rightFrom, Mathf.SmoothStep(0f, 1f, _release)));
            _right.Shape(_rightShape, Mathf.SmoothStep(0f, 1f, _release));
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
                anim.ChestSwing = _driver.ChestSwing;
            }
        }

        // ------------------------------------------------------------------ hands

        private void PlaceRightHand(in WeaponPose pose, Quaternion body, Quaternion look)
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
            var contact = weapon.TransformPoint(position) - _sunk; // the hand lets go, and takes hold, up where it can reach
            var palm = weapon.rotation * rotation;
            var pole = look * new Vector3(1f, Mathf.Lerp(-1f, -0.45f, working), -0.1f); // the elbow off the stock
            if (_current.Hold.Hold == WeaponHold.Rifle && !e.OwnPoses)
            {
                pole += look * new Vector3(-2.5f, -3f, 0f) * (pose.Carry * (1f - pose.Carry)); // the stock swings past it on the way into the carry
            }

            if (pose.Passing > 0f && !_current.Hold.StowOnHip)
            {
                // Over the shoulder the elbow goes in front of the chest, then straight up.
                var elbow = e.OwnPoses ? e.OwnPassElbow : _current.Hold.PassElbow;
                pole = Vector3.Slerp(Vector3.Slerp(pole, body * elbow, pose.Passing), body * new Vector3(0.45f, 1f, 0.2f), pose.Stow);
            }
            else if (pose.Passing > 0f)
            {
                pole = Vector3.Slerp(pole, body * new Vector3(0.95f, -0.7f, -0.5f), pose.Passing); // at the hip the elbow goes back, not out
            }

            if (pose.Recorded > 0f)
            {
                pole = Vector3.Slerp(pole.normalized, _upperChest.rotation * _chestToBody * pose.Motion.RightElbow, pose.Recorded);
            }

            var shoulder = _right.Shoulder.position;
            var rest = _right.Read(); // the body's clip
            _right.Loose = 0f;
            _right.Solve(contact, palm, pole, 1f);
            var high = IsHigh(contact - shoulder, body);
            if (pose.RightGrip < 1f)
            {
                // On its way to the weapon, or away from it. Mixed joint by joint: no pose between two good ones is a bad one.
                var g = pose.RightGrip;
                var grip = _right.Read();
                var from = _rightFree ? rest : _rightFrom;
                var over = high || _rightFromHigh && !_rightFree;
                if (pose.RightLeaves)
                {
                    _right.Solve(shoulder + body * RightRest, body * RightRestRotation, body * new Vector3(0.8f, -1f, -0.2f), 1f);
                    from = _right.Read();
                    over = high;
                }

                if (over)
                {
                    _right.Loose = 1f;
                    _right.Solve(shoulder + body * RightOver, body * RightOverRotation, body * new Vector3(0.3f, -0.6f, 1f), 1f);
                    var middle = _right.Read();
                    _right.Write(ArmIk.Joints.Mix(ArmIk.Joints.Mix(from, middle, g), ArmIk.Joints.Mix(middle, grip, g), g));
                }
                else
                {
                    _right.Write(ArmIk.Joints.Mix(from, grip, g));
                }

                high = IsHigh(_right.PalmPosition - shoulder, body);
                shape = HandShape.Lerp(pose.RightLeaves ? HandShape.Relaxed : _rightShape, shape, g * g);
            }

            _rightJoints = _right.Read();
            _rightKnown = true;
            _rightHigh = high;
            _right.Shape(shape, 1f);
        }

        private static bool IsHigh(Vector3 fromShoulder, Quaternion body)
        {
            var local = Quaternion.Inverse(body) * fromShoulder;
            return local.y > -0.12f && local.z < 0.12f;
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
                else if (pose.Left.From == HandAnchor.Hold && pose.Left.To == HandAnchor.Magazine)
                {
                    var b = pose.Left.Blend;
                    position -= _current.Transform.right * (0.12f * b * (1f - b)); // the forearm goes round the magazine, not through it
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
            if (pose.Settled < 1f && pose.Recorded <= 0f) // a swing starts with both hands on the shaft, and they stay there
            {
                local = Vector3.Lerp(_leftFrom, local, pose.Settled);
                localRotation = Quaternion.Slerp(_leftFromRotation, localRotation, pose.Settled);
                shape = HandShape.Lerp(_leftShapeFrom, shape, pose.Settled);
                pole = Vector3.Lerp(_leftPoleFrom, pole, pose.Settled);
            }

            if (pose.LeftLeaves)
            {
                local = _leftLocal; // it stays where it let go and falls from there, the weapon goes without it
                localRotation = _leftLocalRotation;
                shape = _leftShape;
                pole = _leftPole;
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
            var elbow = Quaternion.Slerp(body, look, hold) * pole;
            if (pose.Recorded > 0f)
            {
                elbow = Vector3.Slerp(elbow.normalized, _upperChest.rotation * _chestToBody * pose.Motion.LeftElbow, pose.Recorded);
            }

            _left.Solve(position, rotation, elbow, pose.LeftArm);
            _left.Shape(shape, pose.LeftArm);
            if (pose.LeftArm < 1f && _current.Hold.Hold == WeaponHold.Pistol)
            {
                _left.Shape(Fist, 1f - pose.LeftArm); // a free hand beside a pistol: half closed, not spread
            }

            var round = _current.Round;
            if (round != null)
            {
                round.Show(pose.RoundInHand && !_hidden);
                if (pose.RoundInHand)
                {
                    // Between thumb and forefinger, along the bore once the hand is at the weapon.
                    round.Place(_left.PalmPosition + rotation * RoundInPalm, rotation * Quaternion.Inverse(Quaternion.Euler(_current.Entry.MagazineHandEuler)));
                }
            }
        }

        private static readonly Vector3 RoundInPalm = new Vector3(0.012f, -0.028f, 0.045f);

        private static readonly HandShape Fist = new HandShape { Thumb = new Vector3(20f, 25f, 30f), Index = new Vector3(50f, 60f, 35f), Fingers = new Vector3(60f, 65f, 40f) };

        /// <summary>Where the left elbow goes: down and out, and back while the hand is at the pouch.</summary>
        private Vector3 LeftPole(HandAnchor anchor) => anchor == HandAnchor.Pouch ? new Vector3(-1f, -0.1f, -0.9f)
            : anchor == HandAnchor.Hold && _current.Hold.Hold == WeaponHold.Pistol ? new Vector3(-1f, -0.8f, 0.1f) // out, not through the jacket
            : anchor == HandAnchor.Hold && _current.Hold.Hold == WeaponHold.TwoHandedMelee ? new Vector3(-1f, -0.35f, 0.5f) // clear of the belly
            : anchor == HandAnchor.Hold ? new Vector3(-0.85f, -1f, -0.1f) : new Vector3(-1f, -0.8f, -0.35f);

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

        /// <summary>Every part shut and in: a weapon put away.</summary>
        private static void Rest(Model m) => Move(m, default);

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
            _next = NoWeapon;
            _rightFree = _current == null || !_rightKnown;
            var old = _index;
            _index = index;
            if (_current != null)
            {
                _rightFrom = _rightJoints;
                _rightFromHigh = _rightHigh;
                _release = _rightKnown ? 1f : 0f;
                Hang(_current);
                if (_carryKnown && System.Array.IndexOf(_carried, old) < 0)
                {
                    _current.Root.SetActive(false); // it went into the backpack while it was put away
                    _current.StowedOn = null;
                }

                _current = null;
            }

            var catalog = WeaponCatalog.Active;
            var weapons = catalog != null ? catalog.Weapons : null;
            _current = weapons != null ? Find(weapons, index) : null;
            if (_current == null)
            {
                Hide(_hidden, true);
                return;
            }

            if (IsLong(_current))
            {
                _lane = index;
            }

            _hangCarried |= _gear != null; // another weapon has the place on the back now, and it may need a holster
            _current.StowedOn = null;
            _current.Transform.SetParent(transform, true);
            _current.Root.SetActive(true);
            Shadow(_current, true);
            Hide(_hidden, true);
            _model.SwingMotion = _current.Swing;
            _model.SetWeapon(_current.Hold, _current.Entry, _current.Timings, playDraw && !first);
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

            model.Swing = string.IsNullOrEmpty(model.Hold.SwingMotion) ? null : AssetRegistry.Resolve(model.Hold.SwingMotion, _registry)?.Data as BodyMotion;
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

            var whole = model.Transform.Find(WholeChild);
            model.Whole = whole != null ? whole.GetComponent<Renderer>() : null;
            model.Renderers = System.Array.FindAll(model.Root.GetComponentsInChildren<Renderer>(true), r => r != model.Whole);
            model.Slide = Part(model, model.Entry.SlideChild, out model.SlideRest);
            model.Bolt = Part(model, model.Entry.BoltChild, out model.BoltRest);
            model.BoltRotation = model.Bolt != null ? model.Bolt.localRotation : Quaternion.identity;
            model.Magazine = Part(model, model.Entry.MagazineChild, out model.MagazineRest);
            model.MagazineRotation = model.Magazine != null ? model.Magazine.localRotation : Quaternion.identity;
            if (_left != null && model.Entry.ReloadMotion != WeaponReloadMotion.Magazine)
            {
                model.Round = new HandRound(transform, model.Entry, _placeholderMaterial, gameObject.layer);
            }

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

        /// <summary>
        /// Each drawn player carries up to three more weapons of two or three parts: far off they are not drawn, the small ones on
        /// the hip first. 0 = all, 1 = not on the hip, 2 = only the one in the hands.
        /// </summary>
        private void Detail()
        {
            if (_camera == null)
            {
                _camera = Camera.main;
                if (_camera == null)
                {
                    return;
                }
            }

            var away = (_camera.transform.position - transform.position).sqrMagnitude;
            var detail = Beyond(away, CarriedFar, _detail > 1) ? 2 : Beyond(away, HipFar, _detail > 0) ? 1 : 0;
            if (detail != _detail)
            {
                _detail = detail;
                Hide(_hidden, true);
            }
        }

        /// <summary>A metre of slack, so nobody blinks at the border.</summary>
        private static bool Beyond(float sqr, float metres, bool was) => sqr > (was ? metres - 1f : metres) * (was ? metres - 1f : metres);

        /// <summary>Only the weapon in the hands has its own shadow; what is carried lies in the body's.</summary>
        private static void Shadow(Model model, bool on)
        {
            var mode = on ? ShadowCastingMode.On : ShadowCastingMode.Off;
            foreach (var r in model.Renderers)
            {
                r.shadowCastingMode = mode;
            }

            if (model.Whole != null)
            {
                model.Whole.shadowCastingMode = mode;
            }
        }

        /// <summary>
        /// Weapons and worn gear are drawn exactly when the body is: not before a remote player is drawn, nor while the camera is
        /// inside it. Every frame of <see cref="Show"/>, and by who switches the body off for longer.
        /// </summary>
        public void FollowBody()
        {
            if (_bound)
            {
                Hide(_body != null && (!_body.enabled || _body.forceRenderingOff));
            }
        }

        private void Hide(bool hidden, bool force = false)
        {
            if (hidden == _hidden && !force)
            {
                return;
            }

            _hidden = hidden;
            _gear?.Show(hidden, _detail);
            if (_models == null)
            {
                return;
            }

            foreach (var model in _models)
            {
                if (model == null || model != _current && model.StowedOn == null)
                {
                    continue;
                }

                var off = hidden || model != _current && (_detail == 2 || _detail == 1 && model.Hold.StowOnHip);
                var whole = model.Whole != null && (model != _current || _detail > 0); // nothing on it moves, or nobody sees it
                if (model.Whole != null)
                {
                    model.Whole.forceRenderingOff = off;
                    model.Whole.gameObject.SetActive(whole);
                }

                foreach (var r in model.Renderers)
                {
                    r.forceRenderingOff = off || whole;
                }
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
                _gear = _visual.Gear;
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
                    _spine = _animator.GetBoneTransform(HumanBodyBones.Spine); // some rigs keep their hips bone at the feet
                    _thigh = _animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
                    _thighToBody = Quaternion.Inverse(_thigh.rotation) * _animator.transform.rotation;
                    _hipOnSpine = _spine.InverseTransformPoint(_thigh.position);
                    _upperChest = _animator.GetBoneTransform(HumanBodyBones.UpperChest);
                    _upperChest = _upperChest != null ? _upperChest : _animator.GetBoneTransform(HumanBodyBones.Chest);
                    _upperChest = _upperChest != null ? _upperChest : _animator.GetBoneTransform(HumanBodyBones.Spine);
                    _spineToBody = Quaternion.Inverse(_spine.rotation) * _animator.transform.rotation;
                    _chestToBody = Quaternion.Inverse(_upperChest.rotation) * _animator.transform.rotation;
                    _shoulderOnChest = _upperChest.InverseTransformPoint(right.Shoulder.position);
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
