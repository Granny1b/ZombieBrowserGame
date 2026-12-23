using Game.Net;
using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// The Animator parameter names every character controller uses (ADR 003, "Animation"). Stable: the generated
    /// controller (<c>CharacterAnimatorGenerator</c>), <see cref="PlayerAnimationDriver"/> and any later placeholder
    /// or Synty controller share them, so a controller can be swapped without touching code.
    /// </summary>
    public static class CharacterAnimatorParameters
    {
        /// <summary>Float, m/s: velocity to the character's right (local X), smoothed.</summary>
        public const string MoveX = "MoveX";

        /// <summary>Float, m/s: velocity forward (local Z), smoothed. MoveX/MoveZ drive the 2D locomotion blend tree.</summary>
        public const string MoveZ = "MoveZ";

        /// <summary>Float, m/s: horizontal speed, smoothed.</summary>
        public const string Speed = "Speed";

        /// <summary>Bool: on the ground (after the driver's short airborne grace period).</summary>
        public const string Grounded = "Grounded";

        /// <summary>Trigger: took off with upward speed (a jump).</summary>
        public const string Jump = "Jump";

        /// <summary>Trigger: landed after being airborne.</summary>
        public const string Land = "Land";

        /// <summary>Int: <see cref="Game.Net.Posture"/> (0 Stand, 1 Crouch); switches the generated controller's crouch state.</summary>
        public const string Posture = "Posture";

        /// <summary>Float 0..1: how far the body is down in a crouch, eased by the driver; blends the standing and the crouched locomotion.</summary>
        public const string CrouchBlend = "CrouchBlend";

        /// <summary>Float, reserved: aim pitch in degrees (positive up) for the procedural upper-body pitch (ADR 003 D6).</summary>
        public const string AimPitch = "AimPitch";

        /// <summary>Bool, reserved: the Aim button is held (owner and host: the simulated state; remote: the broadcast flag).</summary>
        public const string Aiming = "Aiming";

        /// <summary>
        /// Bool: a vault is running (ADR 003 step S12; owner and host: <c>MotorState.VaultTicksLeft</c> above 0, remote: the
        /// broadcast's vaulting flag). Drives the generated controller's Vault state; while it is set the driver reports
        /// Grounded and fires no Jump or Land.
        /// </summary>
        public const string Vaulting = "Vaulting";

        /// <summary>
        /// Float, never set: its default is the speed (m/s) of the ring of slow side and back steps in the generated controller,
        /// 0 without one. Those steps have their own knee clearance.
        /// </summary>
        public const string StepSpeed = "StepSpeed";

        /// <summary>Every name above, for generators and tests.</summary>
        public static readonly string[] All = { MoveX, MoveZ, Speed, Grounded, Jump, Land, Posture, CrouchBlend, AimPitch, Aiming, Vaulting, StepSpeed };
    }

    /// <summary>
    /// What the animation of one character is driven from in a frame: gameplay state, never root motion and never
    /// replicated Animator state. The owner and a host fill it from the simulated <see cref="MotorState"/>; a remote view
    /// from the interpolated poses (<see cref="CharacterAnimationMath.SampleRemote"/>).
    /// </summary>
    public struct CharacterAnimInput
    {
        /// <summary>World velocity, m/s (y = vertical).</summary>
        public Vector3 Velocity;

        /// <summary>Facing, degrees around +Y (0 = +Z); <see cref="Velocity"/> is made local to it.</summary>
        public float Yaw;

        /// <summary>False while airborne (owner/host: <see cref="MotorState.Grounded"/>; remote: the broadcast's airborne flag).</summary>
        public bool Grounded;

        public Posture Posture;

        /// <summary>Degrees, positive = looking up (the negated camera pitch). For the procedural upper-body pitch (D6).</summary>
        public float AimPitch;

        /// <summary>The Aim button is held.</summary>
        public bool Aiming;

        /// <summary>A vault is running (step S12).</summary>
        public bool Vaulting;
    }

    /// <summary>What <see cref="GroundedEdgeDetector.Update"/> saw this frame.</summary>
    public enum GroundedEdge : byte
    {
        None,

        /// <summary>Left the ground rising: set the Jump trigger.</summary>
        Jump,

        /// <summary>Airborne for longer than the grace period without rising (stepped off a ledge): Grounded false only.</summary>
        Fall,

        /// <summary>Back on the ground: set the Land trigger.</summary>
        Land,
    }

    /// <summary>
    /// Turns a raw grounded signal into the Animator's Grounded bool and Jump/Land edges. A short airborne spell without
    /// upward speed (walking down a step, a CharacterController flicker on a slope, a flag flicker of a remote player) is ignored
    /// for <see cref="UngroundedDelay"/> seconds; rising faster than <see cref="JumpSpeed"/> is a jump at once.
    /// Pure, one per character.
    /// </summary>
    public sealed class GroundedEdgeDetector
    {
        /// <summary>Seconds a character must be airborne without rising before Grounded turns false.</summary>
        public float UngroundedDelay = 0.12f;

        /// <summary>Upward speed (m/s) that marks a take-off as a jump.</summary>
        public float JumpSpeed = 1f;

        private float _airTime;

        /// <summary>The Animator's Grounded value.</summary>
        public bool Grounded { get; private set; } = true;

        public void Reset(bool grounded)
        {
            Grounded = grounded;
            _airTime = 0f;
        }

        public GroundedEdge Update(bool grounded, float verticalVelocity, float dt)
        {
            if (Grounded)
            {
                if (grounded)
                {
                    _airTime = 0f;
                    return GroundedEdge.None;
                }

                _airTime += Mathf.Max(0f, dt);
                if (verticalVelocity > JumpSpeed)
                {
                    Grounded = false;
                    return GroundedEdge.Jump;
                }

                if (_airTime >= UngroundedDelay)
                {
                    Grounded = false;
                    return GroundedEdge.Fall;
                }

                return GroundedEdge.None;
            }

            if (!grounded)
            {
                return GroundedEdge.None;
            }

            Grounded = true;
            _airTime = 0f;
            return GroundedEdge.Land;
        }
    }

    /// <summary>The animation maths, pure (tested in <c>Game.Tests.EditMode.CharacterAnimationTests</c>).</summary>
    public static class CharacterAnimationMath
    {
        /// <summary>
        /// The horizontal part of <paramref name="worldVelocity"/> in the frame of a character facing
        /// <paramref name="yawDegrees"/>: x = to its right (MoveX), y = forward (MoveZ).
        /// </summary>
        public static Vector2 LocalPlanarVelocity(Vector3 worldVelocity, float yawDegrees)
        {
            var local = Quaternion.Euler(0f, -yawDegrees, 0f) * new Vector3(worldVelocity.x, 0f, worldVelocity.z);
            return new Vector2(local.x, local.z);
        }

        /// <summary>
        /// One frame of parameter smoothing: <paramref name="current"/> follows <paramref name="target"/> with
        /// SmoothDamp over <paramref name="smoothTime"/> seconds (0 or less = snap).
        /// </summary>
        public static Vector2 Smooth(Vector2 current, Vector2 target, ref Vector2 velocity, float smoothTime, float dt)
        {
            if (!(smoothTime > 0f) || !(dt > 0f))
            {
                velocity = Vector2.zero;
                return target;
            }

            return Vector2.SmoothDamp(current, target, ref velocity, smoothTime, Mathf.Infinity, dt);
        }

        /// <summary>
        /// A remote player's motion at <paramref name="view"/>, from the interpolated poses it is drawn with:
        /// <paramref name="pose"/> = every field at the view time (<see cref="PoseBuffer.TrySample(ViewTime,out PoseSample,out bool)"/>:
        /// the airborne, posture and aiming flags by the shared discrete rule, pitch lerped), velocity =
        /// (feet(view) - feet(view - 1 tick)) x tick rate. Returns false when the buffer is empty.
        /// </summary>
        public static bool SampleRemote(PoseBuffer poses, ViewTime view, float tickRate, out Vector3 velocity,
            out PoseSample pose)
        {
            velocity = Vector3.zero;
            pose = default;
            if (poses == null || poses.Count == 0 || !poses.TrySample(view, out pose, out _))
            {
                return false;
            }

            if (view.Tick >= 1u && poses.TrySample(new ViewTime(view.Tick - 1u, view.Alpha), out PoseSample previous, out _) &&
                !PoseInterpolation.IsJump(previous.Feet, pose.Feet))
            {
                velocity = (pose.Feet - previous.Feet) * tickRate;
            }

            return true;
        }

        /// <summary>The animation input of a remote view: the broadcast's flags and pitch at the view time, and the velocity.</summary>
        public static CharacterAnimInput RemoteInput(Vector3 velocity, in PoseSample pose) => new CharacterAnimInput
        {
            Velocity = velocity,
            Yaw = pose.Yaw,
            Grounded = !pose.Airborne,
            Posture = pose.Posture,
            AimPitch = -pose.Pitch,
            Aiming = pose.Aiming,
            Vaulting = pose.Vaulting,
        };
    }
}
