using System;
using Game.Net;
using UnityEngine;

namespace Game.Player
{
    /// <summary>Movement tuning. Serialised on the player prefab; server and clients must use the same values.</summary>
    [Serializable]
    public struct PlayerMotorSettings
    {
        [Tooltip("Metres per second.")] public float WalkSpeed;
        [Tooltip("Metres per second while Sprint is held.")] public float SprintSpeed;
        [Tooltip("Upward speed at take-off, m/s.")] public float JumpSpeed;
        [Tooltip("m/s², negative.")] public float Gravity;
        [Tooltip("Terminal falling speed, m/s (positive).")] public float MaxFallSpeed;

        /// <summary>Small downward speed while grounded so a CharacterController keeps touching the ground.</summary>
        [Tooltip("Downward speed while grounded (keeps the CharacterController grounded on slopes), m/s.")]
        public float GroundStickSpeed;

        public static PlayerMotorSettings Default => new PlayerMotorSettings
        {
            WalkSpeed = 4.5f,
            SprintSpeed = 7f,
            JumpSpeed = 5.5f,
            Gravity = -20f,
            MaxFallSpeed = 40f,
            GroundStickSpeed = 2f,
        };
    }

    /// <summary>
    /// Moves a body by a displacement and reports where it ended up. The CharacterController adapter collides with
    /// the level; <see cref="FlatGround"/> is an endless plane at y = 0 for tests and headless checks.
    /// </summary>
    public interface IMotorBody
    {
        Vector3 Move(Vector3 from, Vector3 displacement, out bool grounded);
    }

    /// <summary>
    /// The player movement rules, shared by the owner's prediction, the server's authoritative simulation and
    /// replays after a reconcile. Pure: the result depends only on the arguments (and the body's collisions),
    /// so the same inputs give the same state on every machine running the same build.
    /// </summary>
    public static class PlayerMotorSimulation
    {
        /// <summary>The buttons the simulation and the netcode know; anything else in a received input is dropped.</summary>
        public const PlayerButtons KnownButtons = PlayerButtons.Jump | PlayerButtons.Sprint | PlayerButtons.Fire;

        /// <summary>
        /// Advances <paramref name="state"/> by one tick of <paramref name="dt"/> seconds.
        /// The input is untrusted (on the server it comes from a client): see <see cref="Sanitize"/>.
        /// </summary>
        public static MotorState Step(in MotorState state, in PlayerInput input, float dt, in PlayerMotorSettings settings,
            IMotorBody body)
        {
            var safe = Sanitize(input, state.Yaw);
            var yaw = Mathf.Repeat(safe.Yaw, 360f);
            var move = Vector2.ClampMagnitude(safe.Move, 1f);
            var speed = safe.Has(PlayerButtons.Sprint) ? settings.SprintSpeed : settings.WalkSpeed;
            var horizontal = Quaternion.Euler(0f, yaw, 0f) * new Vector3(move.x, 0f, move.y) * speed;

            float verticalVelocity;
            if (state.Grounded)
            {
                verticalVelocity = safe.Has(PlayerButtons.Jump) ? settings.JumpSpeed : -settings.GroundStickSpeed;
            }
            else
            {
                verticalVelocity = Mathf.Max(state.VerticalVelocity + settings.Gravity * dt, -settings.MaxFallSpeed);
            }

            var displacement = (horizontal + Vector3.up * verticalVelocity) * dt;
            var position = (body ?? FlatGround.Instance).Move(state.Position, displacement, out var grounded);

            return new MotorState
            {
                Position = position,
                Yaw = yaw,
                // Landed (or standing): stop accumulating fall speed. Rising into a ceiling is left to gravity.
                VerticalVelocity = grounded && verticalVelocity < 0f ? 0f : verticalVelocity,
                Grounded = grounded,
            };
        }

        /// <summary>
        /// Makes a received input safe to simulate: a NaN or infinite yaw keeps <paramref name="currentYaw"/> (0 if
        /// that is not finite either), a non-finite move becomes zero (stand still), and unknown button bits are
        /// cleared. Without this a modified client could push NaN into the authoritative state.
        /// </summary>
        public static PlayerInput Sanitize(in PlayerInput input, float currentYaw)
        {
            var safe = input;
            if (!IsFinite(safe.Yaw))
            {
                safe.Yaw = IsFinite(currentYaw) ? currentYaw : 0f;
            }

            if (!IsFinite(safe.Move.x) || !IsFinite(safe.Move.y))
            {
                safe.Move = Vector2.zero;
            }

            safe.Buttons &= KnownButtons;
            return safe;
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        /// <summary><see cref="Step(in MotorState,in PlayerInput,float,in PlayerMotorSettings,IMotorBody)"/> with default settings on flat ground.</summary>
        public static MotorState Step(in MotorState state, in PlayerInput input, float dt) =>
            Step(state, input, dt, PlayerMotorSettings.Default, FlatGround.Instance);
    }

    /// <summary>An endless, obstacle-free plane at y = 0.</summary>
    public sealed class FlatGround : IMotorBody
    {
        public static readonly FlatGround Instance = new FlatGround();

        public Vector3 Move(Vector3 from, Vector3 displacement, out bool grounded)
        {
            var to = from + displacement;
            grounded = to.y <= 0f;
            if (grounded)
            {
                to.y = 0f;
            }

            return to;
        }
    }

    /// <summary>Applies motor steps with a <see cref="CharacterController"/>, so the player collides with the level.</summary>
    public sealed class CharacterControllerBody : IMotorBody
    {
        private readonly CharacterController _controller;

        public CharacterControllerBody(CharacterController controller) => _controller = controller;

        public Vector3 Move(Vector3 from, Vector3 displacement, out bool grounded)
        {
            var transform = _controller.transform;
            if (transform.position != from)
            {
                Teleport(from);
            }

            var flags = _controller.Move(displacement);
            grounded = (flags & CollisionFlags.Below) != 0;
            return transform.position;
        }

        /// <summary>Moves the body without collision. The controller must be disabled for that, or it snaps back.</summary>
        public void Teleport(Vector3 position)
        {
            _controller.enabled = false;
            _controller.transform.position = position;
            _controller.enabled = true;
        }
    }
}
