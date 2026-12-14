using System;
using System.Collections.Generic;
using Game.Net;
using UnityEngine;

namespace Game.Player
{
    /// <summary>A vertical CharacterController capsule. The root (transform position) is at the feet.</summary>
    [Serializable]
    public struct CapsuleShape
    {
        [Tooltip("Total height, metres (at least twice the radius).")] public float Height;
        [Tooltip("Metres.")] public float Radius;

        public CapsuleShape(float height, float radius)
        {
            Height = height;
            Radius = radius;
        }
    }

    /// <summary>CharacterController values that are the same in every posture.</summary>
    [Serializable]
    public struct CharacterControllerValues
    {
        [Tooltip("Highest step the controller climbs without jumping, metres.")] public float StepOffset;
        [Tooltip("Steepest walkable slope, degrees.")] public float SlopeLimit;
        [Tooltip("Collision skin, metres.")] public float SkinWidth;

        [Tooltip("Moves shorter than this are dropped, metres. Keep 0: prediction replays make tiny per-tick moves.")]
        public float MinMoveDistance;
    }

    /// <summary>
    /// How a player character moves (static content data, rule 5): motor tuning (gaits, acceleration, sprint rules,
    /// integer stamina, jump and gravity, the vault (step S12), the server's lost-input repeat limit), the controller
    /// capsule per posture, the CharacterController values, the soft-separation push (ADR 004) and the pitch limits per posture (the camera
    /// rig and the server's input sanitizing clamp to the same values). Server and clients must load the same
    /// values (the owner predicts with them, the server simulates with them), so the asset is part of the character
    /// settings hash logged at server start and client connect. The player prefab references it, and every spawned
    /// player applies it at start-up: <see cref="Bake"/> gives the plain <see cref="PlayerMotorSettings"/> the
    /// simulation uses, <see cref="Apply"/> sets up the CharacterController (so the hash always describes what is
    /// simulated, whatever the prefab was saved with). Only the placeholder body mesh is sized when
    /// <c>NetSceneSetup</c> generates the prefab. Prone is reserved (ADR 003, D4) and has no shape yet.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Characters/Movement", fileName = "PlayerMovement")]
    public sealed class CharacterMovementDefinition : ScriptableObject
    {
        /// <summary>The Phase 1 grey-box capsule.</summary>
        public static readonly CapsuleShape DefaultStandCapsule = new CapsuleShape(1.8f, 0.35f);

        /// <summary>Starting value for crouch (ADR 003): 1.2 m fits under the grey box's 1.3 m crouch tunnel.</summary>
        public static readonly CapsuleShape DefaultCrouchCapsule = new CapsuleShape(1.2f, 0.35f);

        public static readonly CharacterControllerValues DefaultController = new CharacterControllerValues
        {
            StepOffset = 0.35f,
            SlopeLimit = 45f,
            SkinWidth = 0.04f,
            MinMoveDistance = 0f,
        };

        [Tooltip("Gaits, acceleration, sprint rules, stamina, jump, gravity, the soft-separation push and the pitch limits per posture.")]
        public PlayerMotorSettings Motor = PlayerMotorSettings.Default;

        public CapsuleShape StandCapsule = DefaultStandCapsule;

        [Tooltip("Controller capsule while crouched (ADR 003 step S8). Standing up needs the standing capsule to fit.")]
        public CapsuleShape CrouchCapsule = DefaultCrouchCapsule;

        public CharacterControllerValues Controller = DefaultController;

        /// <summary>The motor settings the simulation runs with, including the capsule per posture (step S8).</summary>
        public PlayerMotorSettings Bake()
        {
            var motor = Motor;
            motor.StandCapsule = StandCapsule;
            motor.CrouchCapsule = CrouchCapsule;
            return motor;
        }

        /// <summary>The controller capsule of <paramref name="posture"/> (Prone is reserved and falls back to Stand).</summary>
        public CapsuleShape Capsule(Posture posture) => posture == Posture.Crouch ? CrouchCapsule : StandCapsule;

        /// <summary>Sets up <paramref name="controller"/> for <paramref name="posture"/>, feet at the root.</summary>
        public void ApplyTo(CharacterController controller, Posture posture) =>
            Apply(controller, Capsule(posture), Controller);

        /// <summary>
        /// Sets up <paramref name="controller"/> from <paramref name="definition"/> for <paramref name="posture"/>, or
        /// from the code defaults when it is null (the values <see cref="CharacterSettingsHash"/> then describes).
        /// </summary>
        public static void Apply(CharacterMovementDefinition definition, CharacterController controller, Posture posture)
        {
            if (definition != null)
            {
                definition.ApplyTo(controller, posture);
            }
            else
            {
                Apply(controller, posture == Posture.Crouch ? DefaultCrouchCapsule : DefaultStandCapsule, DefaultController);
            }
        }

        private static void Apply(CharacterController controller, in CapsuleShape shape, in CharacterControllerValues values)
        {
            controller.height = shape.Height;
            controller.radius = shape.Radius;
            controller.center = new Vector3(0f, shape.Height / 2f, 0f);
            controller.stepOffset = values.StepOffset;
            controller.slopeLimit = values.SlopeLimit;
            controller.skinWidth = values.SkinWidth;
            controller.minMoveDistance = values.MinMoveDistance;
        }

        /// <summary>
        /// The CharacterController values of <paramref name="controller"/> that differ from what <see cref="Apply"/>
        /// would set for <paramref name="posture"/> (empty when they match), e.g. "radius 0.35 (asset 0.4)".
        /// </summary>
        public static List<string> Differences(CharacterMovementDefinition definition, CharacterController controller,
            Posture posture)
        {
            var shape = definition != null
                ? definition.Capsule(posture)
                : posture == Posture.Crouch ? DefaultCrouchCapsule : DefaultStandCapsule;
            var values = definition != null ? definition.Controller : DefaultController;
            var differences = new List<string>();
            Compare(differences, "height", controller.height, shape.Height);
            Compare(differences, "radius", controller.radius, shape.Radius);
            Compare(differences, "center.y", controller.center.y, shape.Height / 2f);
            Compare(differences, "step offset", controller.stepOffset, values.StepOffset);
            Compare(differences, "slope limit", controller.slopeLimit, values.SlopeLimit);
            Compare(differences, "skin width", controller.skinWidth, values.SkinWidth);
            Compare(differences, "min move distance", controller.minMoveDistance, values.MinMoveDistance);
            return differences;
        }

        private static void Compare(List<string> differences, string name, float actual, float expected)
        {
            if (Mathf.Abs(actual - expected) > 1e-4f)
            {
                differences.Add($"{name} {actual:0.###} (asset {expected:0.###})");
            }
        }

        /// <summary>Stable hash of every value the simulation or the controller uses.</summary>
        public uint ComputeHash() => ComputeHash(Motor, StandCapsule, CrouchCapsule, Controller);

        public static uint ComputeHash(in PlayerMotorSettings motor, in CapsuleShape stand, in CapsuleShape crouch,
            in CharacterControllerValues controller)
        {
            var h = StableHash.Begin();
            h = StableHash.Add(h, motor.WalkSpeed);
            h = StableHash.Add(h, motor.RunSpeed);
            h = StableHash.Add(h, motor.SprintSpeed);
            h = StableHash.Add(h, motor.CrouchSpeed);
            h = StableHash.Add(h, motor.AimSpeedMultiplier);
            h = StableHash.Add(h, motor.BackStrafeMultiplier);
            h = StableHash.Add(h, motor.AccelerationTime);
            h = StableHash.Add(h, motor.DecelerationTime);
            h = StableHash.Add(h, motor.SprintMinForward);
            h = StableHash.Add(h, motor.SprintMaxAngle);
            h = StableHash.Add(h, motor.StaminaMax);
            h = StableHash.Add(h, motor.SprintDrainPerTick);
            h = StableHash.Add(h, motor.JumpStaminaCost);
            h = StableHash.Add(h, motor.StaminaRegenPerTick);
            h = StableHash.Add(h, motor.StaminaRegenDelayTicks);
            h = StableHash.Add(h, motor.SprintRestartStamina);
            h = StableHash.Add(h, motor.JumpSpeed);
            h = StableHash.Add(h, motor.Gravity);
            h = StableHash.Add(h, motor.MaxFallSpeed);
            h = StableHash.Add(h, motor.GroundStickSpeed);
            h = StableHash.Add(h, motor.PushRadius);
            h = StableHash.Add(h, motor.MaxPushSpeed);
            h = StableHash.Add(h, motor.PushHeightRange);
            h = StableHash.Add(h, motor.InputRepeatTicks);
            h = StableHash.Add(h, motor.StandPitch.Min);
            h = StableHash.Add(h, motor.StandPitch.Max);
            h = StableHash.Add(h, motor.CrouchPitch.Min);
            h = StableHash.Add(h, motor.CrouchPitch.Max);
            var v = motor.Vault;
            h = StableHash.Add(h, v.MinForward);
            h = StableHash.Add(h, v.ProbeDistance);
            h = StableHash.Add(h, v.KneeHeight);
            h = StableHash.Add(h, v.ChestHeight);
            h = StableHash.Add(h, v.MinHeight);
            h = StableHash.Add(h, v.MaxHeight);
            h = StableHash.Add(h, v.MaxDepth);
            h = StableHash.Add(h, v.LandingOffset);
            h = StableHash.Add(h, v.Clearance);
            h = StableHash.Add(h, v.DurationTicks);
            h = StableHash.Add(h, v.StaminaCost);
            h = StableHash.Add(h, stand.Height);
            h = StableHash.Add(h, stand.Radius);
            h = StableHash.Add(h, crouch.Height);
            h = StableHash.Add(h, crouch.Radius);
            h = StableHash.Add(h, controller.StepOffset);
            h = StableHash.Add(h, controller.SlopeLimit);
            h = StableHash.Add(h, controller.SkinWidth);
            return StableHash.Add(h, controller.MinMoveDistance);
        }

        /// <summary>Problems that make the values unusable or suspicious (empty when fine).</summary>
        public List<string> Validate()
        {
            var problems = new List<string>();
            var m = Motor;
            if (!(m.WalkSpeed > 0f)) problems.Add("Walk speed must be positive.");
            if (!(m.RunSpeed >= m.WalkSpeed)) problems.Add("Run speed is below walk speed.");
            if (!(m.SprintSpeed >= m.RunSpeed)) problems.Add("Sprint speed is below run speed.");
            if (!(m.CrouchSpeed > 0f)) problems.Add("Crouch speed must be positive.");
            if (m.CrouchSpeed > m.RunSpeed) problems.Add("Crouch speed is above run speed.");
            if (!(m.AimSpeedMultiplier > 0f && m.AimSpeedMultiplier <= 1f)) problems.Add("Aim speed multiplier must be above 0 and at most 1.");
            if (!(m.BackStrafeMultiplier > 0f && m.BackStrafeMultiplier <= 1f)) problems.Add("Back/strafe multiplier must be above 0 and at most 1.");
            if (!(m.AccelerationTime >= 0f && m.AccelerationTime <= 1f) || !(m.DecelerationTime >= 0f && m.DecelerationTime <= 1f))
            {
                problems.Add("Acceleration and deceleration times must lie within 0..1 s (0 = instant).");
            }

            if (!(m.SprintMinForward >= 0f && m.SprintMinForward < 1f)) problems.Add("Sprint min forward must lie within 0..1 (below 1).");
            if (!(m.SprintMaxAngle > 0f && m.SprintMaxAngle < 90f)) problems.Add("Sprint max angle must lie between 0 and 90 degrees.");
            if (m.StaminaMax < 1 || m.StaminaMax > ushort.MaxValue) problems.Add($"Stamina max must lie within 1..{ushort.MaxValue} (a ushort in the motor state).");
            if (m.SprintDrainPerTick < 1) problems.Add("Sprint drain per tick must be at least 1 (sprint would never run out).");
            if (m.JumpStaminaCost < 0 || m.JumpStaminaCost > m.StaminaMax) problems.Add("Jump stamina cost must lie within 0..stamina max.");
            if (m.StaminaRegenPerTick < 1) problems.Add("Stamina regen per tick must be at least 1 (stamina would never come back).");
            if (m.StaminaRegenDelayTicks < 0 || m.StaminaRegenDelayTicks > byte.MaxValue) problems.Add($"Stamina regen delay must lie within 0..{byte.MaxValue} ticks.");
            if (m.SprintRestartStamina < 1 || m.SprintRestartStamina > m.StaminaMax)
            {
                problems.Add("Sprint restart stamina must lie within 1..stamina max (the hysteresis after exhaustion).");
            }

            if (m.Gravity >= 0f) problems.Add("Gravity must be negative.");
            if (m.MaxFallSpeed <= 0f) problems.Add("Max fall speed must be positive.");
            if (m.GroundStickSpeed < 0f) problems.Add("Ground stick speed must not be negative.");
            if (m.PushRadius < 0f || m.MaxPushSpeed < 0f || m.PushHeightRange < 0f) problems.Add("Push values must not be negative.");
            if (m.PushRadius > 0f && m.PushRadius < 2f * StandCapsule.Radius)
            {
                problems.Add($"Push radius {m.PushRadius} m is smaller than two capsule radii ({2f * StandCapsule.Radius} m): touching players would not be pushed.");
            }

            if (m.InputRepeatTicks < 0 || m.InputRepeatTicks > 30)
            {
                problems.Add("Input repeat ticks must lie within 0..30 (missing inputs in a row the server fills before it stops the player).");
            }

            CheckVault(problems, m.Vault, m.StaminaMax, StandCapsule, Controller.StepOffset);
            CheckPitch(problems, "Stand", m.StandPitch);
            CheckPitch(problems, "Crouch", m.CrouchPitch);
            CheckShape(problems, "Stand", StandCapsule);
            CheckShape(problems, "Crouch", CrouchCapsule);
            if (CrouchCapsule.Height > StandCapsule.Height) problems.Add("Crouch capsule is taller than the standing one.");
            if (CrouchCapsule.Radius > StandCapsule.Radius)
            {
                problems.Add("Crouch capsule is wider than the standing one (crouching is never fit-checked, so it could start a move inside a wall).");
            }

            if (Controller.StepOffset > CrouchCapsule.Height) problems.Add("Step offset is higher than the crouched capsule.");
            if (Controller.SkinWidth <= 0f) problems.Add("Skin width must be positive.");
            return problems;
        }

        /// <summary>The vault values (ADR 003 step S12) make sense together and with the capsules.</summary>
        private static void CheckVault(List<string> problems, in VaultSettings v, int staminaMax, in CapsuleShape stand,
            float stepOffset)
        {
            if (!(v.MinForward >= 0f && v.MinForward < 1f)) problems.Add("Vault min forward must lie within 0..1 (below 1).");
            if (!(v.ProbeDistance > stand.Radius)) problems.Add($"Vault probe distance must be longer than the capsule radius ({stand.Radius} m).");
            if (!(v.KneeHeight > 0f && v.KneeHeight <= v.MinHeight))
            {
                problems.Add("Vault knee height must lie above 0 and at most the min height (else the lowest vaultable obstacle is missed).");
            }

            if (!(v.MinHeight > stepOffset)) problems.Add($"Vault min height must be above the step offset ({stepOffset} m): lower ledges are walked up.");
            if (!(v.MaxHeight > v.MinHeight)) problems.Add("Vault max height must be above the min height.");
            if (!(v.ChestHeight > v.MaxHeight)) problems.Add("Vault chest height must be above the max height (the chest probe must pass over a vaultable top).");
            if (!(v.ChestHeight <= stand.Height)) problems.Add("Vault chest height must not be above the standing capsule.");
            if (!(v.MaxDepth > 0f)) problems.Add("Vault max depth must be positive.");
            if (!(v.LandingOffset >= 0f) || !(v.Clearance >= 0f)) problems.Add("Vault landing offset and clearance must not be negative.");
            if (v.DurationTicks < 2 || v.DurationTicks > byte.MaxValue) problems.Add($"Vault duration must lie within 2..{byte.MaxValue} ticks.");
            if (v.StaminaCost < 0 || v.StaminaCost > staminaMax) problems.Add("Vault stamina cost must lie within 0..stamina max.");
        }

        private static void CheckPitch(List<string> problems, string name, in PitchLimits limits)
        {
            if (!(limits.Min >= -89f) || !(limits.Max <= 89f) || !(limits.Min < limits.Max))
            {
                problems.Add($"{name} pitch limits {limits.Min}..{limits.Max} must lie within -89..89 with min below max.");
            }
        }

        private static void CheckShape(List<string> problems, string name, in CapsuleShape shape)
        {
            if (shape.Radius <= 0f || shape.Height < 2f * shape.Radius)
            {
                problems.Add($"{name} capsule: height ({shape.Height} m) must be at least twice the radius ({shape.Radius} m).");
            }
        }
    }
}
