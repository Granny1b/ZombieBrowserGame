using Game.Core;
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
        private static readonly int AimPitchId = Animator.StringToHash(CharacterAnimatorParameters.AimPitch);
        private static readonly int AimingId = Animator.StringToHash(CharacterAnimatorParameters.Aiming);
        private static readonly int VaultingId = Animator.StringToHash(CharacterAnimatorParameters.Vaulting);

        private readonly GroundedEdgeDetector _grounded = new GroundedEdgeDetector();
        private Animator _animator;
        private Vector2 _move;
        private Vector2 _moveVelocity;
        private bool _started;
        private bool _hasPosture;
        private bool _hasAimPitch;
        private bool _hasAiming;
        private bool _hasVaulting;
        private float _aimPitch;
        private bool _hasSpine;
        private Transform _spine, _chest, _upperChest;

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
                _hasAimPitch = HasParameter(value, CharacterAnimatorParameters.AimPitch);
                _hasAiming = HasParameter(value, CharacterAnimatorParameters.Aiming);
                _hasVaulting = HasParameter(value, CharacterAnimatorParameters.Vaulting);

                // D6: the spine bones of a humanoid rig, and the relay that brings OnAnimatorIK here.
                _hasSpine = false;
                if (value != null && value.isHuman)
                {
                    _spine = value.GetBoneTransform(HumanBodyBones.Spine);
                    _chest = value.GetBoneTransform(HumanBodyBones.Chest);
                    _upperChest = value.GetBoneTransform(HumanBodyBones.UpperChest);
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

        /// <summary>The aim pitch the spine bones follow (degrees, positive up), from the newest <see cref="Drive"/>.</summary>
        public float AimPitch => _aimPitch;

        /// <summary>The values in use: the definition's, or the code defaults.</summary>
        public CharacterAnimationSettings Settings =>
            _definition != null ? _definition.Settings : CharacterAnimationSettings.Default;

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
                _grounded.Reset(input.Grounded);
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

            _aimPitch = float.IsNaN(input.AimPitch) ? 0f : input.AimPitch;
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
        /// Called by <see cref="AnimatorIKRelay"/> in the IK pass of layer 0: turns Spine, Chest and UpperChest about
        /// the character's right axis by their share of the aim pitch, on top of this frame's animated pose. A missing
        /// UpperChest gives its share to Chest, a missing Chest to Spine.
        /// </summary>
        public void ApplyAimPitch(int layerIndex)
        {
            if (layerIndex != 0 || !_hasSpine || _animator == null || !isActiveAndEnabled)
            {
                return;
            }

            var s = Settings;
            var upper = s.UpperChestPitchWeight;
            var chest = s.ChestPitchWeight + (_upperChest == null ? upper : 0f);
            var spine = s.SpinePitchWeight + (_chest == null ? chest : 0f);
            var right = _animator.transform.right;
            Turn(HumanBodyBones.Spine, _spine, spine, right);
            Turn(HumanBodyBones.Chest, _chest, chest, right);
            Turn(HumanBodyBones.UpperChest, _upperChest, upper, right);
        }

        private void Turn(HumanBodyBones bone, Transform t, float weight, Vector3 right)
        {
            if (t == null || weight == 0f || _aimPitch == 0f)
            {
                return;
            }

            // The world rotation about the character's right axis (positive pitch = up = negative angle about +X),
            // expressed in the bone's parent space. Parents turned by the same axis do not change it, so each bone's
            // share can be computed from the animated pose.
            var parent = t.parent != null ? t.parent.rotation : Quaternion.identity;
            var world = Quaternion.AngleAxis(-_aimPitch * weight, right);
            _animator.SetBoneLocalRotation(bone, Quaternion.Inverse(parent) * world * parent * t.localRotation);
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
