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

        private readonly GroundedEdgeDetector _grounded = new GroundedEdgeDetector();
        private Animator _animator;
        private Vector2 _move;
        private Vector2 _moveVelocity;
        private bool _started;
        private bool _hasPosture;
        private bool _hasAimPitch;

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
            }
        }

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

            switch (_grounded.Update(input.Grounded, input.Velocity.y, dt))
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

            if (_hasAimPitch)
            {
                _animator.SetFloat(AimPitchId, input.AimPitch);
            }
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
