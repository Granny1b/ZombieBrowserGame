using Game.Core;
using Game.Net;
using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// Writes the stable Animator parameters (<see cref="CharacterAnimatorParameters"/>) of one character from gameplay
    /// state (ADR 003, "Animation"): never from root motion, never replicated. The netcode adapter calls
    /// <see cref="Drive"/> once per frame (owner and host: simulated state; remote view: interpolated poses). The
    /// velocity is made local to the yaw and smoothed here only (SmoothDamp,
    /// <see cref="CharacterAnimationSettings.MoveSmoothTime"/>); Jump and Land are edge-detected
    /// (<see cref="GroundedEdgeDetector"/>). Values come from <see cref="CharacterAnimationDefinition"/> (read every
    /// frame; code defaults without one). Purely visual: nothing here feeds back into the
    /// simulation or the hitboxes. Without an Animator (the committed capsule placeholder, the dedicated server) it
    /// does nothing.
    /// Upper-body aim pitch (ADR 003 D6, procedural): on a humanoid rig the aim pitch is spread over Spine, Chest and
    /// UpperChest (<see cref="CharacterAnimationSettings.SpinePitchWeight"/> etc.) with
    /// <see cref="Animator.SetBoneLocalRotation"/> in the IK pass (the generated controller has it on layer 0;
    /// <see cref="AnimatorIKRelay"/> on the Animator's object forwards the callback). Each bone turns about the
    /// character's right axis on top of this frame's animated pose (inside OnAnimatorIK the bone transforms hold the
    /// animated pose, not last frame's result, so nothing accumulates).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class PlayerAnimationDriver : MonoBehaviour
    {
        [Tooltip("Animation tuning (client-only). Without one the code defaults are used.")]
        [SerializeField] private CharacterAnimationDefinition _definition;

        private static readonly int MoveXId = Animator.StringToHash(CharacterAnimatorParameters.MoveX);
        private static readonly int MoveZId = Animator.StringToHash(CharacterAnimatorParameters.MoveZ);
        private static readonly int SpeedId = Animator.StringToHash(CharacterAnimatorParameters.Speed);
        private static readonly int GroundedId = Animator.StringToHash(CharacterAnimatorParameters.Grounded);
        private static readonly int JumpId = Animator.StringToHash(CharacterAnimatorParameters.Jump);
        private static readonly int LandId = Animator.StringToHash(CharacterAnimatorParameters.Land);
        private static readonly int PostureId = Animator.StringToHash(CharacterAnimatorParameters.Posture);
        private static readonly int CrouchBlendId = Animator.StringToHash(CharacterAnimatorParameters.CrouchBlend);
        private static readonly int AimPitchId = Animator.StringToHash(CharacterAnimatorParameters.AimPitch);
        private static readonly int AimingId = Animator.StringToHash(CharacterAnimatorParameters.Aiming);
        private static readonly int VaultingId = Animator.StringToHash(CharacterAnimatorParameters.Vaulting);
        private static readonly int SlopeId = Animator.StringToHash(CharacterAnimatorParameters.Slope);
        private static readonly int LandHardId = Animator.StringToHash(CharacterAnimatorParameters.LandHard);
        private static readonly int StoppingId = Animator.StringToHash(CharacterAnimatorParameters.Stopping);
        private static readonly int SlowId = Animator.StringToHash(CharacterAnimatorParameters.Slow);
        private static readonly int StopKindId = Animator.StringToHash(CharacterAnimatorParameters.StopKind);

        /// <summary>How long going down or up takes, roughly half of it.</summary>
        private const float CrouchSeconds = 0.15f;

        /// <summary>The back takes this share of a small look pitch and at most these degrees up and down.</summary>
        private const float BackShare = 0.7f, BackUp = 24f, BackDown = 50f, BackShareAimed = 0.95f, BackDownAimed = 80f;

        /// <summary>The head follows this much of the look pitch; the neck leans by this share of the head's tilt.</summary>
        private const float HeadShare = 0.9f, NeckTilt = 0.6f;

        /// <summary>The hips take this share of a back bent down by the look.</summary>
        private const float HipShare = 0.35f;

        /// <summary>Crouched, the back takes this share of a sideways lean out.</summary>
        private const float CrouchLevel = 0.7f;

        private const float CrouchStrafeRaise = 0.05f;

        /// <summary>The ground is felt with one ray in so many frames, by players this near the camera (metres) who moved since.</summary>
        private const int FeelEvery = 5;
        private const float FeelFar = 30f;

        /// <summary>On a hill the body rests on the edge of its round capsule (metres), and the hips come down for the lower foot (metres a metre of rise).</summary>
        private const float CapsuleRadius = 0.35f, HillHips = 0.12f;

        private static int _drivers;

        private readonly GroundedEdgeDetector _grounded = new GroundedEdgeDetector();
        private readonly StopDetector _stop = new StopDetector();
        private Animator _animator;
        private Vector2 _move;
        private Vector2 _moveVelocity;
        private bool _started;
        private bool _hasPosture;
        private bool _hasCrouchBlend;
        private float _crouch, _crouchSpeed;
        private bool _hasAimPitch;
        private bool _hasAiming;
        private bool _hasVaulting;
        private bool _hasSlope, _hasLandHard, _hasStop, _hasSlow;
        private float _slow;
        private Vector2 _rise, _ground; // metres a metre along X and Z: shown, and as last felt
        private Vector3 _feltAt;
        private int _feelIn;
        private bool _appears; // the first frame he is seen (again)
        private Camera _camera;
        private float _slope;
        private float _fall; // m/s, the fastest of the fall that is going on
        private float _stepSpeed; // m/s of the slow side and back steps, 0 = none
        private float _aimPitch;
        private float _aimed; // 0..1, the eye is at the sights
        private FootPlanter _feet;
        private Renderer _body;
        private bool _hasSpine;
        private Transform _spine, _chest, _upperChest, _neck, _head;
        private float _torsoYaw;
        private float _torsoPitch;
        private float _steady;
        private float _look; // the look pitch that is bent here
        private float _bodyPitch; // the part of the look pitch the back takes
        private float _hipYaw;
        private float _hipPitch; // degrees the hips tip forward, looking down
        private Vector3 _turnAxis = Vector3.up;
        private float _level; // degrees the back straightens sideways, crouched
        private Vector3 _hipShift;
        private Vector3 _step;
        private Transform[] _back = new Transform[0]; // spine to head, for a recorded motion
        private readonly Quaternion[] _backRest = new Quaternion[5], _backNow = new Quaternion[5];
        private float _sideways;
        private Quaternion _chestRest = Quaternion.identity; // the chest in the body's space, rest pose
        private float _headTilt;

        /// <summary>The Animator being driven (set by <see cref="CharacterVisual"/>); null = nothing to drive.</summary>
        public Animator Animator
        {
            get => _animator;
            set
            {
                _animator = value;
                _started = false; // snap on the next frame

                // The reserved parameters may be missing from an older controller; setting a missing one logs every frame.
                _hasPosture = HasParameter(value, CharacterAnimatorParameters.Posture);
                _hasCrouchBlend = HasParameter(value, CharacterAnimatorParameters.CrouchBlend);
                _hasAimPitch = HasParameter(value, CharacterAnimatorParameters.AimPitch);
                _hasAiming = HasParameter(value, CharacterAnimatorParameters.Aiming);
                _hasVaulting = HasParameter(value, CharacterAnimatorParameters.Vaulting);
                _hasSlope = HasParameter(value, CharacterAnimatorParameters.Slope);
                _hasLandHard = HasParameter(value, CharacterAnimatorParameters.LandHard);
                _hasSlow = HasParameter(value, CharacterAnimatorParameters.Slow);
                _hasStop = HasParameter(value, CharacterAnimatorParameters.Stopping);
                _stepSpeed = HasParameter(value, CharacterAnimatorParameters.StepSpeed) ? value.GetFloat(CharacterAnimatorParameters.StepSpeed) : 0f;

                // D6: the spine bones of a humanoid rig, and the relay that brings OnAnimatorIK here.
                _hasSpine = false;
                _feet = null;
                if (value != null && value.isHuman)
                {
                    _feet = new FootPlanter(value);
                    _body = value.GetComponentInChildren<SkinnedMeshRenderer>();
                    _spine = value.GetBoneTransform(HumanBodyBones.Spine);
                    _chest = value.GetBoneTransform(HumanBodyBones.Chest);
                    _upperChest = value.GetBoneTransform(HumanBodyBones.UpperChest);
                    _neck = value.GetBoneTransform(HumanBodyBones.Neck);
                    _head = value.GetBoneTransform(HumanBodyBones.Head);
                    var top = _upperChest != null ? _upperChest : _chest != null ? _chest : _spine;
                    _chestRest = top != null ? Quaternion.Inverse(value.transform.rotation) * top.rotation : Quaternion.identity;
                    _back = new[] { _spine, _chest, _upperChest, _neck, _head };
                    for (var i = 0; i < _back.Length; i++)
                    {
                        _backRest[i] = _back[i] != null ? Quaternion.Inverse(value.transform.rotation) * _back[i].rotation : Quaternion.identity;
                    }

                    _hasSpine = _spine != null || _chest != null || _upperChest != null;
                    if (_hasSpine)
                    {
                        var relay = value.GetComponent<AnimatorIKRelay>();
                        if (relay == null)
                        {
                            relay = value.gameObject.AddComponent<AnimatorIKRelay>();
                        }

                        relay.Driver = this;
                    }
                }
            }
        }

        /// <summary>
        /// The share of the look the back, neck and head take here, from the next frame on; the rest is somebody else's
        /// (<see cref="WeaponHandling"/>).
        /// </summary>
        public float LookShare { get; set; } = 1f;

        /// <summary>In the air with the landing clips the legs hang, also those of a crouched player: he sinks into the crouch as he lands.</summary>
        public bool LegsHang => _hasLandHard && !_grounded.Grounded;

        /// <summary>The aim pitch the spine bones follow (degrees, positive up), from the newest <see cref="Drive"/>.</summary>
        public float AimPitch => _aimPitch;

        /// <summary>The values in use: the definition's, or the code defaults.</summary>
        public CharacterAnimationSettings Settings =>
            _definition != null ? _definition.Settings : CharacterAnimationSettings.Default;

        /// <summary>Seconds since the character touched the ground again.</summary>
        public float SinceLanding { get; private set; } = 100f;

        /// <summary>Degrees the clip turns the chest to the right now, without what the stance holds back.</summary>
        public float ChestSwing { get; private set; }

        /// <summary>Smoothed local velocity (x = MoveX, y = MoveZ), m/s.</summary>
        public Vector2 Move => _move;

        private void Awake()
        {
            if (GameInfo.IsDedicatedServer)
            {
                enabled = false; // no visuals on the dedicated server
            }
        }

        /// <summary>One frame of animation input. Call from LateUpdate after the character was placed.</summary>
        public void Drive(in CharacterAnimInput input, float dt)
        {
            if (!isActiveAndEnabled || _animator == null || !_animator.isActiveAndEnabled)
            {
                return;
            }

            var settings = Settings;
            var target = CharacterAnimationMath.LocalPlanarVelocity(input.Velocity, input.Yaw);
            _grounded.UngroundedDelay = settings.UngroundedDelay;
            _grounded.JumpSpeed = settings.JumpDetectSpeed;
            if (!_started)
            {
                _move = target;
                _moveVelocity = Vector2.zero;
                _slow = CharacterAnimationMath.IsSlow(target.magnitude, 0f, settings) ? 1f : 0f;
                _grounded.Reset(input.Grounded);
                _feelIn = _drivers++ % FeelEvery; // not all in the same frame
                _feltAt = Vector3.positiveInfinity;
                _appears = true;
                _started = true;
            }
            else
            {
                _move = CharacterAnimationMath.Smooth(_move, target, ref _moveVelocity, settings.MoveSmoothTime, dt);
            }

            // A vault (step S12) is airborne in the simulation but is its own animation state: no Jump, Fall or Land
            // around it, and it ends on the ground.
            var edge = GroundedEdge.None;
            if (input.Vaulting)
            {
                _grounded.Reset(true);
                _animator.ResetTrigger(JumpId);
                _animator.ResetTrigger(LandId);
            }
            else
            {
                edge = _grounded.Update(input.Grounded, input.Velocity.y, dt);
            }

            SinceLanding = edge == GroundedEdge.Land ? 0f : SinceLanding + dt;
            var seen = _body == null || _body.isVisible;
            if (_hasSlope)
            {
                FeelGround(seen, _grounded.Grounded && !input.Vaulting && !input.Dead, input, dt);
            }

            if (_feet != null && seen)
            {
                // A crouched side step of the clip lays the knee on the ground: the hips stay a little higher in it.
                _sideways = Mathf.MoveTowards(_sideways, Mathf.Clamp01(Mathf.Abs(_move.x) - Mathf.Abs(_move.y)), 4f * dt);
                // A step into a blow only from a standing start; on the move the legs go on running.
                var still = Mathf.Clamp01(1f - _move.magnitude / 0.8f) * (1f - _crouch);
                _feet.LeftStep = still > 0.5f ? _step : Vector3.zero;
                var shift = _hipShift;
                shift.y *= 1f - 0.9f * _crouch; // crouched, the hips are down already
                _feet.MoveHips(shift + Vector3.up * (CrouchStrafeRaise * _crouch * _sideways * (1f - StepShare(_move, _stepSpeed))) - new Vector3(0f, 0.0018f, 0.005f) * _hipPitch,
                    _hipYaw, _hipPitch);
                _feet.Stand(_rise, Sink(0f), Sink(HillHips));
                _feet.Update(_grounded.Grounded && !input.Vaulting, _move.magnitude, dt); // on the pose the Animator just wrote
            }

            if (_hasLandHard && edge == GroundedEdge.Land)
            {
                _animator.SetFloat(LandHardId, Mathf.InverseLerp(settings.SoftLandingSpeed, settings.HardLandingSpeed, _fall));
            }

            _fall = input.Grounded ? 0f : Mathf.Max(_fall, -input.Velocity.y);
            if (_hasSlow && target.magnitude > 0.3f) // at rest it stays as it was: a stop goes back the way it came
            {
                _slow = Mathf.MoveTowards(_slow, CharacterAnimationMath.IsSlow(target.magnitude, _moveVelocity.magnitude, settings) ? 1f : 0f, dt / 0.15f);
                _animator.SetFloat(SlowId, _slow);
            }

            if (_hasStop)
            {
                if (_stop.Update(target.magnitude, settings.StopSpeed, _grounded.Grounded && !input.Vaulting && !input.Dead, dt, out var from))
                {
                    _animator.SetFloat(StopKindId, from >= settings.BrakeSpeed ? 2f : _feet != null && _feet.LeftIsUp ? 0f : 1f);
                }

                _animator.SetBool(StoppingId, _stop.Stopping);
            }

            switch (edge)
            {
                case GroundedEdge.Jump:
                    _animator.ResetTrigger(LandId);
                    _animator.SetTrigger(JumpId);
                    break;
                case GroundedEdge.Fall:
                    _animator.ResetTrigger(LandId);
                    break;
                case GroundedEdge.Land:
                    _animator.ResetTrigger(JumpId);
                    _animator.SetTrigger(LandId);
                    break;
            }

            _animator.SetFloat(MoveXId, _move.x);
            _animator.SetFloat(MoveZId, _move.y);
            _animator.SetFloat(SpeedId, _move.magnitude);
            _animator.SetBool(GroundedId, _grounded.Grounded);
            if (_hasPosture)
            {
                _animator.SetInteger(PostureId, (int)input.Posture);
            }

            if (_hasCrouchBlend)
            {
                _crouch = Mathf.SmoothDamp(_crouch, input.Posture == Posture.Crouch && !LegsHang ? 1f : 0f, ref _crouchSpeed, CrouchSeconds,
                    float.PositiveInfinity, Mathf.Max(dt, 1e-5f));
                _animator.SetFloat(CrouchBlendId, _crouch);
            }

            _aimPitch = float.IsNaN(input.AimPitch) ? 0f : input.AimPitch;
            _look = _aimPitch * LookShare;
            _bodyPitch = BackPitch(_look, _aimed);
            // Looking down the hips tip and go back, over bent knees: the back alone would fold.
            _hipPitch = Mathf.MoveTowards(_hipPitch, _grounded.Grounded && !input.Vaulting ? Mathf.Max(0f, -_bodyPitch) * HipShare * (1f - _crouch) : 0f, 240f * dt);
            if (_hasAimPitch)
            {
                _animator.SetFloat(AimPitchId, _aimPitch);
            }

            if (_hasAiming)
            {
                _animator.SetBool(AimingId, input.Aiming);
            }

            if (_hasVaulting)
            {
                _animator.SetBool(VaultingId, input.Vaulting);
            }
        }

        /// <summary>
        /// The hill under the feet, from the level's own surface. The capsule steps over kerbs and stairs, whose treads are level,
        /// so only the direction of the surface counts, not its height. Whoever comes into view stands on his hill at once.
        /// </summary>
        private void FeelGround(bool seen, bool stands, in CharacterAnimInput input, float dt)
        {
            var at = transform.position;
            if (!seen || !stands || !Near(at))
            {
                _ground = Vector2.zero;
                _feltAt = Vector3.positiveInfinity;
            }
            else if (--_feelIn <= 0 || _appears)
            {
                _feelIn = FeelEvery;
                if ((at - _feltAt).sqrMagnitude > 0.0025f)
                {
                    _feltAt = at;
                    _ground = Physics.Raycast(at + Vector3.up * 0.5f, Vector3.down, out var hit, 1.1f, GameLayers.LevelMask, QueryTriggerInteraction.Ignore)
                        ? CharacterAnimationMath.Rise(hit.normal) : Vector2.zero;
                }
            }

            var step = _appears ? 1f : 1f - Mathf.Exp(-12f * dt);
            _appears = !seen;
            _rise = (_rise - _ground).sqrMagnitude < 1e-6f ? _ground : Vector2.Lerp(_rise, _ground, step);
            var way = _move.sqrMagnitude > 0.04f ? input.Velocity : Quaternion.Euler(0f, input.Yaw, 0f) * Vector3.forward;
            _slope = Mathf.Lerp(_slope, CharacterAnimationMath.SlopeAlong(_rise, way), step);
            _animator.SetFloat(SlopeId, _slope);
        }

        private bool Near(Vector3 at)
        {
            if (_camera == null)
            {
                _camera = Camera.main;
            }

            var closer = CameraZoom.Apparent(1f); // in a scope what is far looks near
            return _camera == null || (_camera.transform.position - at).sqrMagnitude * closer * closer < FeelFar * FeelFar;
        }

        /// <summary>Metres down on a hill: from the feet of the capsule to the ground, and <paramref name="more"/> for each metre of rise.</summary>
        private float Sink(float more) => CapsuleRadius * (Mathf.Sqrt(1f + _rise.sqrMagnitude) - 1f) + more * _rise.magnitude;

        /// <summary>
        /// The weapon stance of the upper body (<see cref="PlayerWeaponView"/>, for the next frame): the chest turned
        /// <paramref name="torsoYaw"/> degrees to the right under a head that keeps looking ahead, the head leaning
        /// <paramref name="headTilt"/> degrees to the right, the back straightened by <paramref name="torsoPitch"/> degrees.
        /// <paramref name="steady"/> = how much of the clip's own turning of the chest is held back (0..1).
        /// </summary>
        /// <param name="hipShift">Metres the hips move in the body's space (weight over the front foot), the feet staying where they are.</param>
        /// <param name="hipYaw">Degrees the hips, and all above them but the head, turn to the right.</param>
        public void SetStance(float torsoYaw, float headTilt, float torsoPitch, float steady, Vector3 hipShift = default, float hipYaw = 0f, float aimed = 0f)
        {
            _aimed = aimed;
            _hipShift = hipShift;
            _hipYaw = hipYaw;
            _steady = steady;
            _torsoYaw = torsoYaw;
            _torsoPitch = torsoPitch;
            _headTilt = headTilt;
        }

        /// <summary>Metres the left foot stands ahead for a blow (the body's space), from the next frame on.</summary>
        public void SetStep(Vector3 step) => _step = step;

        /// <summary>
        /// The back, neck and head as a recorded motion has them, by <paramref name="weight"/> over what they do now, bent by the
        /// look <paramref name="pitch"/> (positive up). In LateUpdate, after the Animator and before the arms.
        /// </summary>
        public void Follow(in BodyMotion.Frame frame, float weight, float pitch)
        {
            if (_animator == null || !_hasSpine || weight <= 0f)
            {
                return;
            }

            var s = Settings;
            var body = _animator.transform;
            var bend = BackPitch(pitch);
            bend *= bend < 0f ? 0.42f : 1f; // a blow bends the back by itself
            for (var i = 0; i < _back.Length; i++)
            {
                _backNow[i] = _back[i] != null ? _back[i].rotation : Quaternion.identity;
            }

            for (var i = 0; i < _back.Length; i++)
            {
                if (_back[i] == null)
                {
                    continue;
                }

                var turn = i == 0 ? frame.Spine : i == 1 ? frame.Chest : i == 2 ? frame.UpperChest : i == 3 ? frame.Neck : frame.Head;
                var share = i == 0 ? bend * s.SpinePitchWeight : i == 1 ? bend * (s.SpinePitchWeight + s.ChestPitchWeight)
                    : i == 2 ? bend * s.TotalPitchWeight : i == 3 ? Mathf.Lerp(bend, pitch, 0.5f) : pitch * HeadShare;
                var wanted = Quaternion.AngleAxis(-share, body.right) * body.rotation * turn * _backRest[i];
                _back[i].rotation = Quaternion.Slerp(_backNow[i], wanted, weight);
            }
        }

        /// <summary>
        /// Called by <see cref="AnimatorIKRelay"/> in the IK pass of layer 0: turns Spine, Chest and UpperChest about
        /// the character's right axis by their share of the aim pitch, and about its up axis by the same share of the weapon
        /// stance's yaw, on top of this frame's animated pose. Neck and Head turn the yaw back. A missing UpperChest gives
        /// its share to Chest, a missing Chest to Spine.
        /// </summary>
        public void ApplyAimPitch(int layerIndex)
        {
            if (layerIndex != 0 || !_hasSpine || _animator == null || !isActiveAndEnabled)
            {
                return;
            }

            _look = _aimPitch * LookShare; // as the stance: said in the last frame's LateUpdate
            _bodyPitch = BackPitch(_look, _aimed);
            if (_look == 0f && _torsoYaw == 0f && _headTilt == 0f && _torsoPitch == 0f && _steady == 0f && _hipYaw == 0f && _hipPitch == 0f)
            {
                return;
            }

            var stance = _torsoYaw;
            var clip = ClipYaw();
            ChestSwing = clip * (1f - _steady);
            _torsoYaw -= _steady * clip;
            // Bent down, the chest turns about the back, not about the vertical: else a turned chest leans to the side.
            var top = _upperChest != null ? _upperChest : _chest != null ? _chest : _spine;
            _turnAxis = Vector3.Slerp(_animator.transform.up, top.rotation * Quaternion.Inverse(_chestRest) * Vector3.up, 0.85f * _crouch);
            Pose();
            _torsoYaw = stance;
        }

        /// <summary>0..1: how much of the slow side and back steps (their ring at <paramref name="stepSpeed"/>) the blend tree shows.</summary>
        public static float StepShare(Vector2 move, float stepSpeed)
        {
            var speed = move.magnitude;
            if (!(stepSpeed > 0f) || speed < 1e-3f)
            {
                return 0f;
            }

            return Mathf.Clamp01(Mathf.Min(speed / stepSpeed, 2f - speed / stepSpeed)) * Mathf.Clamp01(1f - move.y / speed);
        }

        /// <summary>
        /// The degrees the back bends for a look <paramref name="pitch"/> (positive up): most of a small one, and never more
        /// than a back with a pack on it can. The arms, the neck and the head do the rest.
        /// </summary>
        public static float BackPitch(float pitch, float aimed = 0f)
        {
            var most = pitch > 0f ? BackUp : Mathf.Lerp(BackDown, BackDownAimed, aimed); // with the eye at the sights the back has to come along
            var share = pitch > 0f ? BackShare : Mathf.Lerp(BackShare, BackShareAimed, aimed);
            return most * (float)System.Math.Tanh(pitch * share / most);
        }

        /// <summary>How far the clip turns the chest to the right of the body, degrees.</summary>
        private float ClipYaw()
        {
            var top = _upperChest != null ? _upperChest : _chest != null ? _chest : _spine;
            var forward = Quaternion.Inverse(_animator.transform.rotation) * top.rotation * Quaternion.Inverse(_chestRest) * Vector3.forward;
            return Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
        }

        private void Pose()
        {
            var s = Settings;
            var upper = s.UpperChestPitchWeight;
            var chest = s.ChestPitchWeight + (_upperChest == null ? upper : 0f);
            var spine = s.SpinePitchWeight + (_chest == null ? chest : 0f);
            var body = _animator.transform;
            var turned = Quaternion.identity;
            var pitch = 0f;
            var yaw = 0f;
            var total = Mathf.Max(0.01f, s.TotalPitchWeight);
            _level = 0f;
            if (_crouch > 0f)
            {
                // Crouched steps and a turned chest both lean to the side: the back takes most of that out again.
                var top = _upperChest != null ? _upperChest : _chest != null ? _chest : _spine;
                var up = BackTurn(s.TotalPitchWeight, 1f, body) * top.rotation * Quaternion.Inverse(_chestRest) * Vector3.up;
                _level = CrouchLevel * _crouch * LookShare * Mathf.Asin(Mathf.Clamp(Vector3.Dot(up, body.right), -1f, 1f)) * Mathf.Rad2Deg;
            }

            Turn(HumanBodyBones.Spine, _spine, spine, spine / total, body, ref turned, ref pitch, ref yaw);
            Turn(HumanBodyBones.Chest, _chest, chest, chest / total, body, ref turned, ref pitch, ref yaw);
            Turn(HumanBodyBones.UpperChest, _upperChest, upper, upper / total, body, ref turned, ref pitch, ref yaw);
            // The neck turns the yaw half way back, goes half way from the back's pitch to the look's, and all the way up with a
            // straightened back. Leaning onto a stock starts in the neck.
            if (_neck != null)
            {
                var neck = Quaternion.AngleAxis(-Mathf.Lerp(_bodyPitch * pitch, _look, 0.5f) - _hipPitch - _torsoPitch, body.right) *
                           Quaternion.AngleAxis(-_headTilt * NeckTilt, body.forward) * Quaternion.AngleAxis(_torsoYaw * 0.5f - _hipYaw * 0.5f, body.up);
                SetTurn(HumanBodyBones.Neck, _neck, neck, turned);
                turned = neck;
            }

            if (_head != null)
            {
                var world = Quaternion.AngleAxis(-_hipYaw, body.up) * Quaternion.AngleAxis(-_look * HeadShare - _hipPitch, body.right) *
                            Quaternion.AngleAxis(-_headTilt, body.forward);
                SetTurn(HumanBodyBones.Head, _head, world, turned);
            }
        }

        /// <summary>
        /// Adds a bone's shares to the running totals and turns it by them. <paramref name="turned"/> is the world turn its
        /// parent already has over its animated pose; afterwards it is this bone's.
        /// </summary>
        private void Turn(HumanBodyBones bone, Transform t, float pitchShare, float yawShare, Transform body,
            ref Quaternion turned, ref float pitch, ref float yaw)
        {
            if (t == null)
            {
                return;
            }

            pitch += pitchShare;
            yaw += yawShare;
            // Positive pitch = up = a negative angle about the right axis.
            var world = Quaternion.AngleAxis(_level * yaw, body.forward) * BackTurn(pitch, yaw, body);
            SetTurn(bone, t, world, turned);
            turned = world;
        }

        private Quaternion BackTurn(float pitch, float yaw, Transform body) =>
            Quaternion.AngleAxis(-(_bodyPitch + _hipPitch) * pitch - _torsoPitch * yaw, body.right) * Quaternion.AngleAxis(_torsoYaw * yaw, _turnAxis);

        /// <summary>Gives a bone the world turn <paramref name="world"/> over its animated pose, under a parent turned by <paramref name="parentTurn"/>.</summary>
        private void SetTurn(HumanBodyBones bone, Transform t, Quaternion world, Quaternion parentTurn)
        {
            var parent = t.parent != null ? t.parent.rotation : Quaternion.identity; // as animated: nothing is written yet
            _animator.SetBoneLocalRotation(bone,
                Quaternion.Inverse(parentTurn * parent) * world * parent * t.localRotation);
        }

        private static bool HasParameter(Animator animator, string name)
        {
            if (animator == null || animator.runtimeAnimatorController == null)
            {
                return false;
            }

            foreach (var p in animator.parameters)
            {
                if (p.name == name)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
