using System.Collections.Generic;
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
        /// <summary>The player at this screen, not another one: only he looks through the scope.</summary>
        public bool Own;

        /// <summary>Catalog index of the weapon in the hands (-1 = none).</summary>
        public int WeaponIndex;

        /// <summary>The parts on it (ADR 034), packed like <see cref="Game.Net.Combat.FittedParts"/>; 0 = as it comes.</summary>
        public ulong Parts;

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
    public sealed partial class PlayerWeaponView : MonoBehaviour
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
            public Renderer[] Fitted; // attachments (ADR 031): on it in both cases
            public float LongerBy; // metres a part on the muzzle adds
            public Bounds Box; // its parts together, its own space
            public WeaponVisualDefinition.Entry Entry;
            public WeaponVisualDefinition.HoldProfile Hold;
            public WeaponFeel Feel;
            public WeaponAnimTimings Timings;
            public Transform Slide, Bolt, Magazine;
            public Vector3 SlideRest, BoltRest, MagazineRest;
            public Quaternion BoltRotation, MagazineRotation;
            public Transform StowedOn; // the bone it hangs on, put away
            public Vector3 StowShift; // beside another long gun
            public Transform Mount; // its place on the worn gear; null = the hold profile says where it hangs
            public HandRound Round;
            public BodyMotion Swing; // recorded, on the owner's PC only
            public TransferSet.Moves Moves; // how it is drawn and put away, on the owner's PC only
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
        /// <summary>A weapon with its parts: each has a model of its own, so two equal guns can look different.</summary>
        private struct Look
        {
            public int Weapon; // catalog index, -1 = this place is free
            public ulong Parts;
        }

        // Which weapon with which parts, by number: what is in the hands, carried or next is one of these numbers.
        private readonly List<Look> _looks = new List<Look>();
        private readonly List<Model> _models = new List<Model>(); // the same numbers; null = not built yet
        private readonly Dictionary<string, HandRound> _rounds = new Dictionary<string, HandRound>(); // by model id: only the hands show one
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
        private readonly int[] _carried = { -1, -1, -1, -1 }; // number of the look per slot, shown on the body while not in the hands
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

        private WeaponTransfer _transfer; // null without the art
        private WeaponHandling _handling; // the same
        private ReloadPart _lastPart; // what it did in the last frame, and how far
        private float _lastProgress;
        private bool _handles; // last frame the arms were posed by it
        private float _sprinting, _sprintingSpeed; // 0..1: in the carry of a sprint
        private float _lowCarry; // 0..1: that carry is the handling's, not the pose model's
        private float _handled = 1f; // 0..1: posed by the handling, not by the pose model
        private float _breath;
        private TransferSet _moves;
        private bool _moving; // last frame the weapon was between the body and the hands
        private byte _movingStage;
        private float _stance = 1f; // the share of the hold's stance the back has now
        private Vector3 _shownStance; // what it was given last: torso yaw, head tilt, torso pitch
        private float _crouch; // 0..1, smooth
        private Seam _weaponSeam, _rightSeam, _leftSeam;
        private ArmIk.Joints _leftJoints, _leftReleaseFrom;
        private bool _releaseLeft;

        /// <summary>
        /// What was shown last of the weapon or of a hand, in the body's space: another way to pose it starts from there,
        /// whatever was going on.
        /// </summary>
        private struct Seam
        {
            public Vector3 Position, Elbow;
            public Quaternion Rotation;
            public bool Known;
            private Vector3 _position, _elbow;
            private Quaternion _rotation;
            private Vector3 _speed, _glide; // it does not stop dead where it was cut
            private float _left, _seconds, _dt;
            private bool _onWeapon, _fresh;

            /// <summary>
            /// The hand holds nothing yet: the arm comes from these joints. Both ends are arms as they can be, so all between
            /// is too; a palm turned round in space from behind the back to the holster bends the wrist past what it can.
            /// </summary>
            public bool Free;

            public ArmIk.Joints From;

            /// <summary>1 right after a change, 0 when it is over.</summary>
            public float Share => _left > 0f ? Mathf.SmoothStep(0f, 1f, _left / _seconds) : 0f;

            public bool Open => _left > 0f;

            public void Cut(float seconds)
            {
                if (Known)
                {
                    _left = _seconds = seconds;
                    _glide = Vector3.ClampMagnitude(_speed, 4f);
                    _fresh = true; // the frame of the cut glides too, in Sew
                    (_position, _rotation, _elbow, _onWeapon) = (Position, Rotation, Elbow, false);
                }
            }

            /// <summary>The same for a hand that stays on the <paramref name="weapon"/>: it goes with it meanwhile.</summary>
            public void CutOn(in Seam weapon, float seconds)
            {
                Cut(seconds);
                if (Known && weapon.Known)
                {
                    var inverse = Quaternion.Inverse(weapon.Rotation);
                    _position = inverse * (Position - weapon.Position);
                    _rotation = inverse * Rotation;
                    _glide = Vector3.zero; // it has the weapon's speed
                    _onWeapon = true;
                }
            }

            public void Sew(Vector3 position, Quaternion rotation, Vector3 elbow, in Seam weapon)
            {
                if (_onWeapon && _left > 0f)
                {
                    var (at, turned) = (_position, _rotation);
                    _position = weapon.Position + weapon.Rotation * at;
                    _rotation = weapon.Rotation * turned;
                    Sew(position, rotation, elbow);
                    (_position, _rotation) = (at, turned);
                    return;
                }

                Sew(position, rotation, elbow);
            }

            public void Step(float dt)
            {
                _dt = dt;
                _left = Mathf.Max(0f, _left - dt);
                if (!_fresh)
                {
                    Glide();
                }
            }

            private void Glide()
            {
                if (_glide != Vector3.zero && _left > 0f)
                {
                    _position += _glide * _dt;
                    _glide *= Mathf.Exp(-_dt / 0.04f);
                }
            }

            /// <summary>What is posed now, with what is left of the last way; that is what counts as shown.</summary>
            public void Sew(Vector3 position, Quaternion rotation, Vector3 elbow)
            {
                if (_fresh)
                {
                    _fresh = false;
                    Glide();
                }

                var share = Share;
                var last = Position;
                Position = share > 0f ? Vector3.Lerp(position, _position, share) : position;
                Rotation = share > 0f ? Quaternion.Slerp(rotation, _rotation, share) : rotation;
                Elbow = share > 0f ? Vector3.Slerp(elbow, _elbow, share) : elbow;
                _speed = Known && _dt > 0f ? (Position - last) / _dt : Vector3.zero;
                Known = true;
            }
        }

        private const float SeamIn = 0.1f, SeamOut = 0.18f, HandDown = 0.3f, HandOver = 0.16f; // seconds: into a move, out of it, for a hand that has let go, and for one that goes straight to the next weapon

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

        /// <summary>
        /// Whether a hand is on the weapon as it is meant to be (on its way between body and hands it may not be yet), and
        /// where, in the weapon's space. For the animation review.
        /// </summary>
        public bool Holds(bool left, out Vector3 position, out Quaternion rotation)
        {
            var e = ShownEntry;
            (position, rotation) = left ? (e.SupportHandPosition, Quaternion.Euler(e.SupportHandEuler)) : (e.GripPosition, Quaternion.Euler(e.GripEuler));
            var holds = !_moving || _transfer.Holds(left, out position, out rotation);
            if (_handles && !_moving)
            {
                holds &= left ? _handling.HoldsLeft : _handling.HoldsRight;
                (position, rotation) = left ? (_handling.LeftPalm, _handling.LeftTurn) : (position, rotation);
            }

            return holds && !_weaponSeam.Open && !(left ? _leftSeam : _rightSeam).Open;
        }

        /// <summary>The arms that hold the weapon; null without a humanoid model.</summary>
        public ArmIk LeftArm => _left;

        public ArmIk RightArm => _right;

        /// <summary>Catalog index of the weapon shown now (-1 = none).</summary>
        public int WeaponIndex => _index < 0 ? -1 : _looks[_index].Weapon;

        /// <summary>The parts on the weapon shown now.</summary>
        public ulong Parts => _index < 0 ? 0UL : _looks[_index].Parts;

        /// <summary>
        /// The muzzle of the weapon in the hands; false without one (unarmed, melee). Read it after <see cref="Show"/> of the
        /// frame the shot is drawn in. A shot out of a sprint, or before a wall, is drawn from where the weapon will be in a moment.
        /// </summary>
        public bool TryGetMuzzle(out Vector3 muzzle)
        {
            if (_current == null || _current.Entry.Hold == WeaponHold.TwoHandedMelee)
            {
                muzzle = default;
                return false;
            }

            var point = _current.Entry.MuzzlePosition + Vector3.forward * _current.LongerBy;
            muzzle = PutAside ? _muzzleFrame + _muzzleOrbit * _model.Level.Position + _muzzleLook * (Quaternion.Euler(_model.Level.Euler) * point)
                : _current.Transform.TransformPoint(point);
            return true;
        }

        /// <summary>
        /// What the player carries, catalog indexes per slot (-1 = nothing): all of it hangs on the body while it is not in the
        /// hands. Call it when it changes, or every frame.
        /// </summary>
        public void Carry(int primary, int secondary, int sidearm, int melee) =>
            Carry(primary, 0UL, secondary, 0UL, sidearm, 0UL, melee, 0UL);

        /// <summary>The same, with the parts on each.</summary>
        public void Carry(int primary, ulong onPrimary, int secondary, ulong onSecondary, int sidearm, ulong onSidearm, int melee, ulong onMelee)
        {
            _carryKnown = true;
            (primary, secondary, sidearm, melee) = (LookOf(primary, onPrimary), LookOf(secondary, onSecondary), LookOf(sidearm, onSidearm),
                LookOf(melee, onMelee));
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
            Forget();
            Mounts(weapons);
            var lane = _gear != null ? LaneGun(weapons) : -1;
            foreach (var model in _models)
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
            _weaponOnTheBack = back;
            _gear.Carry(back, sidearm);
            _mounts = _gear.MountVersion;
            foreach (var model in _models)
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

        /// <summary>The number of a catalog weapon with these parts, -1 for no weapon.</summary>
        private int LookOf(int weapon, ulong parts)
        {
            if (weapon < 0)
            {
                return -1;
            }

            var free = -1;
            for (var i = 0; i < _looks.Count; i++)
            {
                if (_looks[i].Weapon == weapon && _looks[i].Parts == parts)
                {
                    return i;
                }

                free = _looks[i].Weapon < 0 ? i : free;
            }

            var look = new Look { Weapon = weapon, Parts = parts };
            if (free >= 0)
            {
                _looks[free] = look;
                return free;
            }

            _looks.Add(look);
            _models.Add(null);
            return _looks.Count - 1;
        }

        /// <summary>Models with parts that are no longer carried go: there are too many combinations to keep them all.</summary>
        private void Forget()
        {
            for (var i = 0; i < _looks.Count; i++)
            {
                if (_looks[i].Weapon < 0 || _looks[i].Parts == 0UL || i == _index || i == _next || System.Array.IndexOf(_carried, i) >= 0)
                {
                    continue;
                }

                if (_models[i] != null)
                {
                    Destroy(_models[i].Root);
                    _models[i] = null;
                }

                _looks[i] = new Look { Weapon = -1 };
                _lane = _lane == i ? -1 : _lane;
            }
        }

        /// <summary>The model of a weapon with its parts, built when it is first needed; null for no weapon.</summary>
        private Model Find(WeaponDefinition[] weapons, int look)
        {
            var index = look >= 0 ? _looks[look].Weapon : -1;
            if (index < 0 || index >= weapons.Length || weapons[index] == null)
            {
                return null;
            }

            return _models[look] ?? (_models[look] = Build(weapons[index], _looks[look].Parts));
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
            if (_fallen)
            {
                StandUp();
            }

            Change(input, dt);
            _hangCarried |= _gear != null && _gear.MountVersion != _mounts;
            HangCarried();
            Detail();
            FollowBody();
            if (_current == null)
            {
                AtRest(input, false, dt);
                SwingWithTheLeg();
                _shownStance = Vector3.zero;
                _driver?.SetStance(0f, 0f, 0f, 0f);
                LetGo(dt);
                return;
            }

#if UNITY_EDITOR
            Refresh(_current); // numbers edited in play mode show at once
            _model.SetVisual(_current.Hold, _current.Entry);
#endif
            var anim = input.Anim;
            anim.Crouching = input.Posture == Posture.Crouch && !(_driver != null && _driver.LegsHang); // back and hands go with the legs
            Motion(ref anim, input.AimPitch, dt);
            _model.Transfers = _transfer != null && _current.Moves != null && _current.Mount != null;
            var pose = _model.Update(anim, dt);
            _crouch = Mathf.MoveTowards(_crouch, anim.Crouching ? 1f : 0f, dt / 0.25f);
            var moving = _model.Transfers && _model.ShownPhase == WeaponPhase.Switching;
            var key = moving ? TransferSet.At(_model.ShownStage == WeaponState.StageHolster ? _current.Moves.Holster : _current.Moves.Draw, _model.StageProgress, _current.Moves.Ease) : default;
            if (moving != _moving || moving && _movingStage != _model.ShownStage)
            {
                var draws = moving && _model.ShownStage == WeaponState.StageEquip;
                var rightLeads = !IsLong(_current);
                _weaponSeam.Cut(moving ? SeamIn : SeamOut);
                if (moving && (draws || _moving))
                {
                    _rightSeam.Cut(draws ? rightLeads ? HandOver : HandDown : SeamIn); // it may still come from the last weapon
                    _leftSeam.Cut(draws ? rightLeads ? HandDown : HandOver : SeamIn);
                }
                else
                {
                    _rightSeam.CutOn(_weaponSeam, moving ? SeamIn : SeamOut);
                    _leftSeam.CutOn(_weaponSeam, moving ? SeamIn : SeamOut);
                }

                (_rightSeam.Free, _rightSeam.From) = (draws, _rightJoints);
                (_leftSeam.Free, _leftSeam.From) = (draws, _leftJoints);
                _moving = moving;
                _movingStage = _model.ShownStage;
            }

            AtRest(input, moving, dt);
            _weaponSeam.Step(dt);
            _rightSeam.Step(dt);
            _leftSeam.Step(dt);
            var ready = moving ? key.ready : 1f;
            var seen = _transfer != null && _body.isVisible && !_hidden;
            // The pose model has a swing, a draw without a place on the body to draw from, and players too far away to see fingers.
            var others = _model.ShownPhase == WeaponPhase.Swing || _model.ShownPhase == WeaponPhase.Switching && !_model.Transfers || _detail == 2;
            _handled = Mathf.MoveTowards(_handled, others ? 0f : 1f, dt / 0.12f);
            var handles = seen && _handling != null && _current.Moves != null && _handled > 0f; // unseen the pose model is enough for the muzzle
            // Carried in a sprint the pose model has it. The way between is longer than its own, so it takes a little longer.
            _sprinting = dt <= 0f ? _sprinting
                : Mathf.SmoothDamp(_sprinting, _model.SprintWeight, ref _sprintingSpeed, _model.ShotIsDue ? 0.015f : 0.055f, float.PositiveInfinity, dt);
            // Only the axe is carried as the artist has it: a gun that low bends the wrists too far and is in the vest (ADR 046).
            var low = _current.Entry.Hold == WeaponHold.TwoHandedMelee && _current.Feel.SettleSeconds > 0f && !input.Anim.Vaulting;
            _lowCarry = Mathf.MoveTowards(_lowCarry, low ? 1f : 0f, dt / 0.1f);
            var handled = handles ? _handled * (1f - _sprinting * (1f - _lowCarry)) : 0f;
            var lent = _driver != null ? 1f - _driver.LookShare : 0f; // what the driver left out of this frame's back
            if (handles)
            {
                _breath = Mathf.Repeat(_breath + dt / (IsLong(_current) || IsSidearm(_current) ? 2.4f : 2f), 1f);
                Sway(dt);
                _handling.Turn(_current.Entry, _current.Hold, _current.Moves, Handled(input), lent, transform.rotation, _current.Feel);
            }

            if (moving && seen)
            {
                _transfer.Turn(key, _crouch, transform.rotation, pose.TorsoYaw * _stance + (handles ? _handling.Yaw * lent : 0f), Mathf.Clamp01(_stance + lent));
            }

            // The driver turns the back with its share from the next frame on.
            _stance = ready * (1f - handled);
            if (_driver != null)
            {
                _driver.LookShare = 1f - ready * handled;
            }

            _shownStance = new Vector3(pose.TorsoYaw, pose.HeadTilt, pose.TorsoPitch) * _stance;
            // The handling's kick has the shoulder give way, not the hips. (What an axe does with them is its blow.)
            var hips = _current.Entry.Hold == WeaponHold.TwoHandedMelee ? pose.HipShift : pose.HipShift * (1f - handled);
            _driver?.SetStance(_shownStance.x, _shownStance.y, _shownStance.z, pose.Steady, hips, pose.HipYaw, pose.Aimed * _stance);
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
            place = InReach(place, turn, look, pose);
            var feet = transform.position;
            var hands = handled >= 0.5f;
            if (handled > 0f)
            {
                var worked = pose;
                _handling.Place(feet, body, _current.BoltRest, ref worked, out var handPlace, out var handTurn);
                handPlace += orbit * _model.CarryPath * (_sprinting * (1f - _sprinting) * (1f - _lowCarry));
                place = Vector3.Lerp(place, handPlace, handled);
                turn = Quaternion.Slerp(turn, handTurn, handled);
                pose = hands ? worked : pose;
            }

            if (hands != _handles)
            {
                if (!moving)
                {
                    _rightSeam.CutOn(_weaponSeam, SeamOut);
                    if (IsSidearm(_current))
                    {
                        _leftSeam.Cut(HandDown); // it is not on a pistol in a sprint
                    }
                    else
                    {
                        _leftSeam.CutOn(_weaponSeam, SeamOut);
                    }
                }

                _handles = hands;
            }

            if (handles)
            {
                // A reload that does not run to its end: the hand goes on from where it is, with what comes instead.
                // Another player's model does not know the closing stage of a shell reload: it goes from a shell straight to ready.
                var over = _handling.Part == ReloadPart.None;
                var broken = _handling.Part != _lastPart && _lastPart != ReloadPart.None &&
                             (_lastProgress < (over ? 0.98f : 0.9f) || over && (_lastPart == ReloadPart.ShellStart || _lastPart == ReloadPart.ShellRound));
                if (broken && !moving)
                {
                    _weaponSeam.Cut(SeamOut);
                    _rightSeam.CutOn(_weaponSeam, SeamOut);
                    _leftSeam.Cut(HandDown);
                }

                (_lastPart, _lastProgress) = (_handling.Part, _model.StageProgress);
            }

            if (moving && seen)
            {
                _transfer.Place(key, new WeaponTransfer.Hold { Entry = _current.Entry, Position = place, Rotation = turn, Crouch = _crouch, SupportBack = handled },
                    _current.Moves, _current.Mount, feet, body, out place, out turn);
            }

            if (_transfer != null)
            {
                _weaponSeam.Sew(Quaternion.Inverse(body) * (place - feet), Quaternion.Inverse(body) * turn, Vector3.zero);
                place = feet + body * _weaponSeam.Position;
                turn = body * _weaponSeam.Rotation;
            }

            weapon.SetPositionAndRotation(place, turn);
            Move(_current, pose);
            if (_right == null || _hidden || !_body.isVisible)
            {
                _rightKnown = false;
                _rightSeam = _leftSeam = default;
                DropMagazine(pose);
                return; // nobody sees the arms; the weapon stays placed for the muzzle
            }

            if (moving)
            {
                _transfer.Arms(key, _current.Entry, feet, body);
                _current.Round?.Show(false); // a reload that was broken off
                KeepHands(pose, origin, body);
            }
            else if (hands)
            {
                _handling.Arms(weapon, body);
                KeepHands(pose, origin, body);
            }
            else
            {
                PlaceRightHand(pose, body, look);
                PlaceLeftHand(pose, origin, body, look);
            }

            if (_transfer != null)
            {
                Sew(_right, ref _rightSeam, _weaponSeam, feet, body);
                Sew(_left, ref _leftSeam, _weaponSeam, feet, body);
                _rightJoints = _right.Read();
                _leftJoints = _left.Read();
                if (hands && !moving)
                {
                    Feed(pose);
                }
            }

            DropMagazine(pose);
        }

        /// <summary>
        /// Where the left hand holds the weapon now, in its space: the support point, or on a long gun a little behind it, where
        /// the Hunter's arm reaches at every look angle.
        /// </summary>
        public Vector3 SupportPoint => _handles ? _handling.LeftPalm : _current?.Entry.SupportHandPosition ?? Vector3.zero;

        /// <summary>The frame for <see cref="WeaponHandling"/>: the stages and times are the pose model's, and those the server's.</summary>
        private HandlingInput Handled(in WeaponViewInput input)
        {
            var part = ReloadPart.None;
            if (_model.ShownPhase == WeaponPhase.Reloading)
            {
                part = _model.ShownStage == WeaponState.StageShellStart ? ReloadPart.ShellStart : _model.ShownStage == WeaponState.StageShellRound ? ReloadPart.ShellRound
                    : _model.ShownStage == WeaponState.StageShellEnd ? ReloadPart.ShellEnd : _model.ReloadsEmpty ? ReloadPart.Empty : ReloadPart.Tactical;
            }

            return new HandlingInput
            {
                Aim = _model.AimWeight, Crouch = _crouch, Pitch = input.AimPitch, Breath = _breath, SinceShot = _model.SinceShot,
                ShotInterval = _current.Timings.ShotInterval, Reload = part, Progress = _model.StageProgress,
                MagazineEmpty = input.Anim.MagazineEmpty, Carry = _sprinting * (1f - _lowCarry), Run = _sprinting * _lowCarry, Fold = Fold, Inspect = _inspected,
                InspectWeight = Mathf.SmoothStep(0f, 1f, _inspecting), Sway = _sway,
            };
        }

        /// <summary>The magazine or the round in the left hand, after the arm was posed.</summary>
        private void Feed(in WeaponPose pose)
        {
            var e = _current.Entry;
            var palm = _left.PalmPosition;
            var turn = _left.PalmRotation * Quaternion.Inverse(Quaternion.Euler(e.MagazineHandEuler));
            if (_current.Magazine != null && pose.MagazineInHand)
            {
                _current.Magazine.SetPositionAndRotation(palm + turn * (_current.MagazineRest - e.MagazinePosition), turn * _current.MagazineRotation);
            }

            var round = _current.Round;
            if (round != null)
            {
                round.Show(pose.RoundInHand && !_hidden);
                if (pose.RoundInHand)
                {
                    round.Place(palm + _left.PalmRotation * RoundInPalm, turn);
                }
            }
        }

        /// <summary>What the hands' own motions start from when the weapon is in them.</summary>
        private void KeepHands(in WeaponPose pose, Vector3 origin, Quaternion body)
        {
            var inverse = Quaternion.Inverse(body);
            _leftLocal = inverse * (_left.PalmPosition - origin);
            _leftLocalRotation = inverse * _left.PalmRotation;
            _leftShape = _current.Entry.SupportShape;
            _leftPole = LeftPole(HandAnchor.Hold);
            _lastSettled = pose.Settled;
            _rightJoints = _right.Read();
            _rightKnown = true;
            _rightHigh = false;
            _rightShape = _current.Entry.GripShape;
        }

        /// <summary>Right after a change an arm is still partly where it was.</summary>
        private static void Sew(ArmIk arm, ref Seam seam, in Seam weapon, Vector3 feet, Quaternion body)
        {
            var inverse = Quaternion.Inverse(body);
            seam.Sew(inverse * (arm.PalmPosition - feet), inverse * arm.PalmRotation, inverse * arm.ElbowDirection, weapon);
            if (seam.Open && seam.Free)
            {
                arm.Write(ArmIk.Joints.Mix(arm.Read(), seam.From, seam.Share));
                (seam.Position, seam.Rotation, seam.Elbow) = (inverse * (arm.PalmPosition - feet), inverse * arm.PalmRotation, inverse * arm.ElbowDirection);
            }
            else if (seam.Open)
            {
                arm.Pushed = 0f;
                arm.Loose = 0f;
                arm.Solve(feet + body * seam.Position, body * seam.Rotation, body * seam.Elbow, 1f);
                arm.Steer(body * seam.Elbow, 1f);
            }
        }

        /// <summary>Puts the weapon of <paramref name="input"/> in the hands; a remote player's old one is put away first.</summary>
        private void Change(in WeaponViewInput input, float dt)
        {
            var wanted = LookOf(input.WeaponIndex, input.Parts);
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
            if (weapons != null && wanted >= 0 && _current != null && _looks[wanted].Weapon == _looks[_index].Weapon &&
                System.Array.IndexOf(_carried, _index) < 0 && Find(weapons, wanted) is Model same)
            {
                Refit(wanted, same);
                return;
            }

            var next = weapons != null && input.WeaponIndex >= 0 && input.WeaponIndex < weapons.Length ? weapons[input.WeaponIndex] : null;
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
            if (_thigh == null || _body == null || !_body.isVisible)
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
            var rest = Mathf.SmoothStep(0f, 1f, _release);
            _right.Write(ArmIk.Joints.Mix(_right.Read(), _rightFrom, rest));
            _right.Shape(_rightShape, rest);
            if (_releaseLeft)
            {
                _left.Write(ArmIk.Joints.Mix(_left.Read(), _leftReleaseFrom, rest));
            }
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
                m.Magazine.localRotation = pose.Spin != 0f ? Quaternion.AngleAxis(pose.Spin, Vector3.forward) * m.MagazineRotation : m.MagazineRotation;
                m.Magazine.localPosition = m.MagazineRest +
                                           (e.ReloadMotion == WeaponReloadMotion.SwingOut ? new Vector3(-0.05f, -0.012f, 0f) * pose.MagazineOut : Vector3.zero);
                var show = !pose.MagazineHidden;
                if (m.Magazine.gameObject.activeSelf != show)
                {
                    m.Magazine.gameObject.SetActive(show);
                }
            }
        }

        /// <summary>A part went on or came off the weapon in the hands: it stays there, only its model is another one.</summary>
        private void Refit(int look, Model now)
        {
            var old = _current;
            old.Transform.GetPositionAndRotation(out var position, out var rotation);
            now.StowedOn = null;
            now.Mount = old.Mount;
            now.Transform.SetParent(transform, true);
            now.Transform.SetPositionAndRotation(position, rotation);
            now.Root.SetActive(true);
            old.Root.SetActive(false);
            old.StowedOn = null;
            old.Round?.Show(false);
            _lane = _lane == _index ? look : _lane;
            _index = look;
            _current = now;
            _hangCarried = true; // the old model is no longer needed
            Shadow(now, true);
            Hide(_hidden, true);
            _model.SetWeapon(now.Hold, now.Entry, now.Timings, false);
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
                _releaseLeft = _model.Transfers && _rightKnown;
                _leftReleaseFrom = _leftJoints;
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
                _moving = false;
                _handles = false;
                _stance = 1f;
                if (_driver != null)
                {
                    _driver.LookShare = 1f;
                }

                _weaponSeam = _rightSeam = _leftSeam = default;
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
            if (_gear != null)
            {
                Mounts(weapons); // it is drawn from its place in this very frame
                if (_current.Mount != null)
                {
                    // Another weapon: it does not come from where the last one was.
                    var inverse = Quaternion.Inverse(transform.rotation);
                    _weaponSeam.Position = inverse * (_current.Mount.position - transform.position);
                    _weaponSeam.Rotation = inverse * _current.Mount.rotation;
                }
                else
                {
                    _weaponSeam = default;
                }

                _moving = false;
            }

            Shadow(_current, true);
            Hide(_hidden, true);
            _model.SwingMotion = _current.Swing;
            _model.SetWeapon(_current.Hold, _current.Entry, _current.Timings, playDraw && !first);
        }

        private Model Build(WeaponDefinition weapon, ulong parts)
        {
            var asset = AssetRegistry.Resolve(weapon.ModelId, _registry);
            var prefab = asset != null ? asset.Prefab : null;
            var model = new Model
            {
                ModelId = weapon.ModelId, PrefabName = prefab != null ? prefab.name : string.Empty,
                Timings = AttachmentLooks.TimingsOf(weapon, parts),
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
            model.Moves = _moves != null ? _moves.Find(weapon.ModelId) : null;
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
            model.Box = BoxOf(model.Transform, model.Renderers);
            model.Slide = Part(model, model.Entry.SlideChild, out model.SlideRest);
            model.Bolt = Part(model, model.Entry.BoltChild, out model.BoltRest);
            model.BoltRotation = model.Bolt != null ? model.Bolt.localRotation : Quaternion.identity;
            model.Magazine = Part(model, model.Entry.MagazineChild, out model.MagazineRest);
            model.MagazineRotation = model.Magazine != null ? model.Magazine.localRotation : Quaternion.identity;
            model.Fitted = prefab != null ? AttachmentLooks.Fit(model.Transform, weapon, parts, _registry) : System.Array.Empty<Renderer>();
            TakeOver(model, weapon, parts);
            if (_left != null && model.Entry.ReloadMotion != WeaponReloadMotion.Magazine && !_rounds.TryGetValue(model.ModelId, out model.Round))
            {
                model.Round = new HandRound(transform, model.Entry, _placeholderMaterial, gameObject.layer);
                _rounds.Add(model.ModelId, model.Round);
            }

            return model;
        }

        /// <summary>
        /// A part on the muzzle makes the weapon longer. A fitted magazine takes the place of the weapon's own and moves with
        /// it in a reload; the model in one piece shows the old one, so it is not used.
        /// </summary>
        private static void TakeOver(Model model, WeaponDefinition weapon, ulong parts)
        {
            if (AttachmentLooks.Find(model.Transform, weapon, parts, AttachmentSlotFlags.Muzzle) is Transform muzzle)
            {
                var box = BoxOf(model.Transform, muzzle.GetComponentsInChildren<Renderer>(true));
                model.LongerBy = Mathf.Max(0f, box.max.z - model.Entry.MuzzlePosition.z);
            }

            if (model.Magazine != null && AttachmentLooks.Find(model.Transform, weapon, parts, AttachmentSlotFlags.Magazine) is Transform magazine)
            {
                var own = model.Magazine.GetComponentsInChildren<Renderer>(true);
                magazine.SetParent(model.Magazine, true);
                model.Renderers = System.Array.FindAll(model.Renderers, r => System.Array.IndexOf(own, r) < 0);
                foreach (var r in own)
                {
                    r.enabled = false;
                }

                if (model.Whole != null)
                {
                    model.Whole.gameObject.SetActive(false);
                    model.Whole = null;
                }
            }
        }

        private bool Refresh(Model model)
        {
            if (!_visuals.TryFind(model.ModelId, model.PrefabName, out var entry))
            {
                return false;
            }

            model.Entry = entry;
            model.Hold = _visuals.FindHold(entry.Hold);
            _visuals.TryFindFeel(model.ModelId, entry.Hold, out model.Feel);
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

            var closer = CameraZoom.Apparent(1f); // in a scope what is far looks near
            var away = (_camera.transform.position - transform.position).sqrMagnitude * closer * closer;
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

            foreach (var r in model.Fitted)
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

                foreach (var r in model.Fitted)
                {
                    r.forceRenderingOff = off || _detail == 2;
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
                    _moves = _gear != null ? AssetRegistry.Resolve(TransferSet.IdOf(_visual.CharacterId), _registry)?.Data as TransferSet : null;
                    _transfer = _moves != null ? WeaponTransfer.Create(_animator, right, left) : null;
                    _handling = _transfer?.Handling(_animator);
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
