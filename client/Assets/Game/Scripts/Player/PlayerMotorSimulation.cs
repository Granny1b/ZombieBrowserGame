using System;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Player
{
    /// <summary>Lowest and highest pitch of one posture, degrees (negative looks up, positive down: the camera's convention).</summary>
    [Serializable]
    public struct PitchLimits : IEquatable<PitchLimits>
    {
        [Tooltip("Highest the player looks (negative = up), degrees.")] public float Min;
        [Tooltip("Lowest the player looks (positive = down), degrees.")] public float Max;

        public PitchLimits(float min, float max)
        {
            Min = min;
            Max = max;
        }

        /// <summary><paramref name="pitch"/> within the limits (assumed finite).</summary>
        public float Clamp(float pitch) => Mathf.Clamp(pitch, Min, Mathf.Max(Min, Max));

        public bool Equals(PitchLimits other) => Min.Equals(other.Min) && Max.Equals(other.Max);
        public override bool Equals(object obj) => obj is PitchLimits other && Equals(other);
        public override int GetHashCode() => Min.GetHashCode() * 397 ^ Max.GetHashCode();
        public override string ToString() => $"{Min}..{Max}";
    }

    /// <summary>
    /// Movement tuning, baked from the <see cref="CharacterMovementDefinition"/> asset the player prefab references.
    /// Server and clients must use the same values (the asset is part of the logged character settings hash).
    /// </summary>
    [Serializable]
    public struct PlayerMotorSettings
    {
        [Header("Gait (ADR 003 step S7)")]
        [Tooltip("Walk gait (the Walk toggle), m/s.")] public float WalkSpeed;
        [Tooltip("Default gait, m/s.")] public float RunSpeed;
        [Tooltip("Sprint, m/s (forward only, standing, not aiming, costs stamina).")] public float SprintSpeed;
        [Tooltip("Crouched gait, m/s (the Walk toggle can still slow it down).")]
        public float CrouchSpeed;

        [Tooltip("Speed multiplier while aiming (never sprints).")] public float AimSpeedMultiplier;

        [Tooltip("Speed multiplier moving straight backwards or sideways; blends to 1 towards straight forward.")]
        public float BackStrafeMultiplier;

        [Tooltip("Seconds from standing to run speed; the same rate (run speed / time) for every speed-up. 0 = instant.")]
        public float AccelerationTime;

        [Tooltip("Seconds from run speed to standing; the same rate for every slow-down. 0 = instant.")]
        public float DecelerationTime;

        [Header("Sprint rules")]
        [Tooltip("Sprint needs the forward stick above this (0..1, after the move is clamped to length 1).")]
        public float SprintMinForward;

        [Tooltip("Sprint needs the move within this many degrees of straight forward (a keyboard diagonal is 45).")]
        public float SprintMaxAngle;

        [Header("Stamina (integers: milli-units and ticks, 30 ticks per second)")]
        [Tooltip("Full stamina, milli-units (1..65535; MotorState.Stamina is a ushort). A player spawns full.")]
        public int StaminaMax;

        [Tooltip("Drained every tick spent sprinting, milli-units.")] public int SprintDrainPerTick;
        [Tooltip("Flat cost of a jump, milli-units (a jump is never refused; stamina stops at 0).")] public int JumpStaminaCost;
        [Tooltip("Regained every tick once the regen delay has run out, milli-units.")] public int StaminaRegenPerTick;

        [Tooltip("Ticks without regen after the last sprint tick or jump (0..255).")]
        public int StaminaRegenDelayTicks;

        [Tooltip("Stamina a sprint needs to start, milli-units (hysteresis: a running sprint goes on to 0, then " +
                 "the player has to recover to this before sprinting again).")]
        public int SprintRestartStamina;

        [Header("Jump and gravity")]
        [Tooltip("Upward speed at take-off, m/s.")] public float JumpSpeed;
        [Tooltip("m/s², negative.")] public float Gravity;
        [Tooltip("Terminal falling speed, m/s (positive).")] public float MaxFallSpeed;

        /// <summary>Small downward speed while grounded so a CharacterController keeps touching the ground.</summary>
        [Tooltip("Downward speed while grounded (keeps the CharacterController grounded on slopes), m/s.")]
        public float GroundStickSpeed;

        [Header("Soft separation (ADR 004, server only)")]
        [Tooltip("Players whose feet are closer than this (horizontally) push each other apart, metres.")]
        public float PushRadius;

        [Tooltip("Highest push speed, reached at full overlap, m/s. 0 turns the push off.")]
        public float MaxPushSpeed;

        [Tooltip("Players whose feet differ by this much or more in height do not push each other, metres.")]
        public float PushHeightRange;

        [Header("Lost input (ADR 003 D8, server only)")]
        [Tooltip("Missing input ticks in a row the server fills with the -inputFallback mode (repeat, stand or hold); " +
                 "from the next one on the player stops (move zero, no sprint; facing, pitch, posture and aim kept), so " +
                 "a client that stops sending while connected does not keep walking. About the jitter window (0..30; " +
                 "0 = always stop).")]
        public int InputRepeatTicks;

        [Header("Look (pitch limits per posture; the camera rig and the server clamp to the same values)")]
        [Tooltip("Pitch limits while standing, degrees.")]
        public PitchLimits StandPitch;

        [Tooltip("Pitch limits while crouched, degrees.")]
        public PitchLimits CrouchPitch;

        [Header("Vault (ADR 003 step S12)")]
        [Tooltip("A Jump press next to a low obstacle vaults over it (thin) or onto it (deep) instead of jumping.")]
        public VaultSettings Vault;

        /// <summary>
        /// The controller capsule while standing. Not serialized here: <see cref="CharacterMovementDefinition.Bake"/>
        /// copies it from the definition's <c>StandCapsule</c> (one source, already in the settings hash).
        /// </summary>
        [NonSerialized] public CapsuleShape StandCapsule;

        /// <summary>The controller capsule while crouched (copied from the definition like <see cref="StandCapsule"/>).</summary>
        [NonSerialized] public CapsuleShape CrouchCapsule;

        /// <summary>The pitch limits of <paramref name="posture"/> (Prone is reserved, D4, and uses Stand's).</summary>
        public PitchLimits Pitch(Posture posture) => posture == Posture.Crouch ? CrouchPitch : StandPitch;

        /// <summary>The controller capsule of <paramref name="posture"/> (Prone is reserved, D4, and uses Stand's).</summary>
        public CapsuleShape Capsule(Posture posture) => posture == Posture.Crouch ? CrouchCapsule : StandCapsule;

        /// <summary>The ADR 003 starting values (round 3, step S7); jump, gravity and push are the Phase 1 values.</summary>
        public static PlayerMotorSettings Default => new PlayerMotorSettings
        {
            WalkSpeed = 2f,
            RunSpeed = 4.5f,
            SprintSpeed = 7f,
            CrouchSpeed = 2.2f,
            AimSpeedMultiplier = 0.6f,
            BackStrafeMultiplier = 0.75f,
            AccelerationTime = 0.12f,
            DecelerationTime = 0.12f,
            SprintMinForward = 0.5f,
            SprintMaxAngle = 45f,
            StaminaMax = 10000,
            SprintDrainPerTick = 50,
            JumpStaminaCost = 1000,
            StaminaRegenPerTick = 40,
            StaminaRegenDelayTicks = 30,
            SprintRestartStamina = 2000,
            JumpSpeed = 5.5f,
            Gravity = -20f,
            MaxFallSpeed = 40f,
            GroundStickSpeed = 2f,
            PushRadius = 0.9f,
            MaxPushSpeed = 1.2f,
            PushHeightRange = 1.8f,
            InputRepeatTicks = 4,
            StandPitch = new PitchLimits(-60f, 70f),
            CrouchPitch = new PitchLimits(-60f, 70f),
            Vault = VaultSettings.Default,
            StandCapsule = CharacterMovementDefinition.DefaultStandCapsule,
            CrouchCapsule = CharacterMovementDefinition.DefaultCrouchCapsule,
        };
    }

    /// <summary>
    /// The simple vault (ADR 003 step S12): when to vault instead of jumping, where the probes look, and how long the
    /// vault takes. Heights and distances are metres from the feet (distances along the facing from the capsule's
    /// centre line). Shared and hashed like the rest of <see cref="PlayerMotorSettings"/>.
    /// </summary>
    [Serializable]
    public struct VaultSettings : IEquatable<VaultSettings>
    {
        [Tooltip("The forward stick must be above this (0..1, after the move is clamped to length 1) for a Jump to vault.")]
        public float MinForward;

        [Tooltip("The knee probe looks this far ahead of the capsule's centre line, metres (the obstacle's near face must be closer).")]
        public float ProbeDistance;

        [Tooltip("Height of the knee probe above the feet, metres (at most MinHeight, so the lowest vaultable obstacle is seen).")]
        public float KneeHeight;

        [Tooltip("Height of the chest probe above the feet, metres (above MaxHeight): it must be clear all the way to the landing.")]
        public float ChestHeight;

        [Tooltip("Lowest obstacle top that is vaulted, metres above the feet (lower: a normal jump).")]
        public float MinHeight;

        [Tooltip("Highest obstacle top that is vaulted, metres above the feet (higher: a normal jump).")]
        public float MaxHeight;

        [Tooltip("Obstacles up to this deep are vaulted over (landing on the far side); deeper ones are mantled onto (landing on top), metres.")]
        public float MaxDepth;

        [Tooltip("Gap between the obstacle and the landing capsule, metres.")]
        public float LandingOffset;

        [Tooltip("The arc's highest point is this far above the obstacle top (feet), metres.")]
        public float Clearance;

        [Tooltip("Ticks a vault takes (2..255; 30 ticks per second). The position is a pure function of the progress.")]
        public int DurationTicks;

        [Tooltip("Flat stamina cost of a vault, milli-units (never refused, like a jump; stamina stops at 0).")]
        public int StaminaCost;

        /// <summary>The ADR 003 starting values (round 4, step S12).</summary>
        public static VaultSettings Default => new VaultSettings
        {
            MinForward = 0.5f,
            ProbeDistance = 0.8f,
            KneeHeight = 0.4f,
            ChestHeight = 1.4f,
            MinHeight = 0.5f,
            MaxHeight = 1.2f,
            MaxDepth = 0.6f,
            LandingOffset = 0.1f,
            Clearance = 0.15f,
            DurationTicks = 12,
            StaminaCost = 1000,
        };

        public bool Equals(VaultSettings o) =>
            MinForward.Equals(o.MinForward) && ProbeDistance.Equals(o.ProbeDistance) && KneeHeight.Equals(o.KneeHeight) &&
            ChestHeight.Equals(o.ChestHeight) && MinHeight.Equals(o.MinHeight) && MaxHeight.Equals(o.MaxHeight) &&
            MaxDepth.Equals(o.MaxDepth) && LandingOffset.Equals(o.LandingOffset) && Clearance.Equals(o.Clearance) &&
            DurationTicks == o.DurationTicks && StaminaCost == o.StaminaCost;

        public override bool Equals(object obj) => obj is VaultSettings other && Equals(other);
        public override int GetHashCode() => (ProbeDistance.GetHashCode() * 397) ^ (MaxHeight.GetHashCode() * 31) ^ DurationTicks;
    }

    /// <summary>What <see cref="PlayerMotorSimulation.CheckVault"/> found (the first two vault, the rest are a normal jump).</summary>
    public enum VaultCheck : byte
    {
        /// <summary>A thin obstacle (at most <see cref="VaultSettings.MaxDepth"/> deep): land on the far side.</summary>
        OverObstacle = 0,

        /// <summary>A deep obstacle: land on top of it (mantle).</summary>
        OntoObstacle = 1,

        /// <summary>The knee probe hit nothing within <see cref="VaultSettings.ProbeDistance"/>, or no top was found.</summary>
        NoObstacle = 2,

        /// <summary>The top is below <see cref="VaultSettings.MinHeight"/>.</summary>
        TooLow = 3,

        /// <summary>The top is above <see cref="VaultSettings.MaxHeight"/>, or the obstacle reaches the chest probe.</summary>
        TooHigh = 4,

        /// <summary>Something at chest height before the landing, or no room for the tucked body over the top.</summary>
        PathBlocked = 5,

        /// <summary>No ground at the landing point (a drop deeper than MaxHeight), or an uneven or higher landing.</summary>
        NoLanding = 6,

        /// <summary>The standing capsule does not fit at the landing point.</summary>
        LandingBlocked = 7,
    }

    /// <summary>A vault <see cref="PlayerMotorSimulation.CheckVault"/> found.</summary>
    public struct VaultPlan
    {
        /// <summary>Feet at the end of the vault (on the ground beyond, or on top).</summary>
        public Vector3 End;

        /// <summary>
        /// Height of the apex above the start feet: the obstacle's top plus <see cref="VaultSettings.Clearance"/>
        /// (<see cref="MotorState.VaultArcHeight"/>).
        /// </summary>
        public float ArcHeight;

        /// <summary>Horizontal distance from the start at which the feet reach the apex (<see cref="MotorState.VaultRise"/>).</summary>
        public float Rise;

        /// <summary>Obstacle top above the ground under the player, metres.</summary>
        public float ObstacleHeight;

        /// <summary>Distance from the capsule's centre line to the obstacle's near face, metres.</summary>
        public float ObstacleDistance;
    }

    /// <summary>
    /// Moves a body by a displacement and reports where it ended up. The CharacterController adapter collides with
    /// the level; <see cref="FlatGround"/> is an endless plane at y = 0 for tests and headless checks.
    /// </summary>
    public interface IMotorBody
    {
        Vector3 Move(Vector3 from, Vector3 displacement, out bool grounded);

        /// <summary>
        /// Gives the body the capsule of the posture being simulated (feet stay at the root: centre = height / 2).
        /// <see cref="PlayerMotorSimulation.Step(in MotorState,in PlayerInput,float,in PlayerMotorSettings,IMotorBody,Vector3)"/>
        /// calls it every tick from the state, so a replay after a reconcile collides with the right capsule.
        /// </summary>
        void SetShape(float height, float radius);

        /// <summary>
        /// True when a capsule of <paramref name="height"/> and <paramref name="radius"/> standing at
        /// <paramref name="feet"/> would not overlap level geometry (the stand-up check). Level only, never players
        /// or zombies (<c>GameLayers.LevelMask</c>).
        /// </summary>
        bool CanOccupy(Vector3 feet, float height, float radius);

        /// <summary>
        /// A ray against level geometry only (<c>GameLayers.LevelMask</c>, triggers ignored, never players or zombies):
        /// true and the distance to the first hit within <paramref name="distance"/>. Like Unity's raycast, a collider
        /// the ray starts inside is not reported. The vault probes (step S12) use it.
        /// </summary>
        bool Raycast(Vector3 origin, Vector3 direction, float distance, out float hitDistance);

        /// <summary>Puts the body at <paramref name="position"/> without collision (the vault arc, step S12).</summary>
        void Teleport(Vector3 position);
    }

    /// <summary>
    /// Read-only view of a player's simulated movement (the netcode adapter's motor implements it), for debug overlays
    /// that must not know the netcode library: on the owner it is the predicted state of the newest tick.
    /// </summary>
    public interface IPlayerMotorView
    {
        MotorState State { get; }
        PlayerMotorSettings Settings { get; }

        /// <summary>The player's weapons (ADR 005; the owner's last-known holstered magazines and reserve).</summary>
        WeaponLoadout Loadout { get; }
    }

    /// <summary>
    /// The player movement rules, shared by the owner's prediction, the server's authoritative simulation and
    /// replays after a reconcile. Pure: the result depends only on the arguments (and the body's collisions),
    /// so the same inputs give the same state on every machine running the same build.
    /// </summary>
    public static class PlayerMotorSimulation
    {
        /// <summary>The buttons the simulation and the netcode know; anything else in a received input is dropped.</summary>
        public const PlayerButtons KnownButtons = PlayerButtons.Jump | PlayerButtons.Sprint | PlayerButtons.Trigger |
                                                  PlayerButtons.Walk | PlayerButtons.Aim;

        /// <summary>
        /// Buttons that are presses (edges), not held states: never repeated for a lost input (D8). Only Jump since ADR 005
        /// W3 (the trigger is held and its presses are counted in <see cref="PlayerInput.Weapon"/>).
        /// </summary>
        public const PlayerButtons EdgeButtons = PlayerButtons.Jump;

        /// <summary>
        /// One tick of a player: the motor step, then (ADR 005 W1) the weapon step on the new state, so both use the
        /// same tick's input and the weapon sees this tick's sprint (it never fires while sprinting; Sprint counts as
        /// released while Trigger is held, <see cref="Sanitize"/>). The weapon step runs only when the state is
        /// <see cref="MotorState.Armed"/> and <see cref="WeaponSimulation.Runs"/> allows it: never on a server fallback tick
        /// (<paramref name="inputReceived"/> false: the server never fires or spends ammo on a tick the client never sent),
        /// never on a vault tick (<see cref="IsVaultTick"/>), never while dead. The loadout is
        /// read-only: <paramref name="weapon"/> reports what the caller applies (<see cref="WeaponLoadout.Apply"/>).
        /// </summary>
        public static MotorState Step(in MotorState state, in PlayerInput input, float dt, in PlayerMotorSettings settings,
            IMotorBody body, Vector3 externalVelocity, in WeaponLoadout loadout, bool inputReceived,
            out WeaponStepResult weapon) =>
            Step(state, input, dt, settings, body, externalVelocity, loadout, inputReceived, alive: true, out weapon);

        /// <summary>
        /// The same with the player's life (ADR 005 W10): a dead player (<paramref name="alive"/> false) is input-locked,
        /// it simulates <see cref="DeathInput"/> instead of <paramref name="input"/> (no move, no buttons, its posture and
        /// look kept: it settles under gravity and stops), and its weapon step never runs (no shot, no reload, no
        /// switch).
        /// </summary>
        public static MotorState Step(in MotorState state, in PlayerInput input, float dt, in PlayerMotorSettings settings,
            IMotorBody body, Vector3 externalVelocity, in WeaponLoadout loadout, bool inputReceived, bool alive,
            out WeaponStepResult weapon)
        {
            var next = Step(state, alive ? input : DeathInput(state), dt, settings, body, externalVelocity);
            next.Armed = state.Armed;
            next.Weapon = state.Weapon;
            weapon = default;
            if (state.Armed && WeaponSimulation.Runs(alive, inputReceived, IsVaultTick(state, next)))
            {
                // Where the tick began: the owner, its replays and the server have exactly that position.
                var context = new WeaponContext { Sprinting = next.Sprinting, NoAttack = MapInfo.IsSafe(state.Position) };
                weapon = WeaponSimulation.Step(ref next.Weapon, input.WeaponInput, loadout, context);
            }

            return next;
        }

        /// <summary>
        /// What a dead player simulates (ADR 005 W10, input lock): no move and no buttons (so no jump, sprint, aim or
        /// trigger), the state's own yaw, pitch and posture, the weapon byte of the state (its counters already consumed,
        /// so nothing is pending). It slows to a stop and falls to the ground like a player without input.
        /// </summary>
        public static PlayerInput DeathInput(in MotorState state) => new PlayerInput
        {
            Move = Vector2.zero,
            Yaw = state.Yaw,
            Pitch = state.Pitch,
            Buttons = PlayerButtons.None,
            RequestedPosture = SimulatedPosture(state.Posture),
            Weapon = new WeaponInput
            {
                RequestedSlot = state.Weapon.Slot,
                RequestedFireMode = state.Weapon.Mode,
                TriggerSeq = state.Weapon.SeenTriggerSeq,
                ReloadSeq = state.Weapon.SeenReloadSeq,
            }.Pack(),
        };

        /// <summary>
        /// Advances <paramref name="state"/> by one tick of <paramref name="dt"/> seconds.
        /// The input is untrusted (on the server it comes from a client): see <see cref="Sanitize"/>.
        /// </summary>
        public static MotorState Step(in MotorState state, in PlayerInput input, float dt, in PlayerMotorSettings settings,
            IMotorBody body) => Step(state, input, dt, settings, body, Vector3.zero);

        /// <summary>
        /// <see cref="Step(in MotorState,in PlayerInput,float,in PlayerMotorSettings,IMotorBody)"/> plus an external
        /// horizontal velocity (m/s; y is ignored) added to the walk velocity before the body moves, so it collides with
        /// the level like walking does. The server passes the soft-separation push here (<see cref="SoftSeparation"/>,
        /// ADR 004); the owner's prediction passes zero.
        /// </summary>
        public static MotorState Step(in MotorState state, in PlayerInput input, float dt, in PlayerMotorSettings settings,
            IMotorBody body, Vector3 externalVelocity)
        {
            var safe = Sanitize(input, state, settings);
            var yaw = Mathf.Repeat(safe.Yaw, 360f);
            var move = Vector2.ClampMagnitude(safe.Move, 1f);
            var aiming = safe.Has(PlayerButtons.Aim);
            body ??= FlatGround.Instance;

            // Posture (ADR 003 step S8). The body takes the state's capsule first (a replay after a reconcile, or another
            // player simulated on the same controller, must collide with it), then the new posture's capsule if it
            // changes: down always, up only where the standing capsule fits, never in the air.
            var current = SimulatedPosture(state.Posture);
            SetShape(body, current, settings);

            // Vault (step S12): while one runs, the position follows its arc and the input only turns the pitch.
            if (state.VaultTicksLeft > 0)
            {
                return VaultTick(state, safe, settings, body, spent: false);
            }

            var posture = NextPosture(state, safe, settings, body);
            if (posture != current)
            {
                SetShape(body, posture, settings);
            }

            // Jump while crouched is a request to stand up (NextPosture), never a jump in the same tick.
            var jumping = state.Grounded && safe.Has(PlayerButtons.Jump) && current == Posture.Stand;

            // A Jump press moving forward next to a low obstacle vaults instead (level probes only, step S12).
            if (jumping && posture == Posture.Stand && move.y > settings.Vault.MinForward &&
                TryFindVault(body, state.Position, yaw, settings, out var plan))
            {
                return StartVault(state, safe, yaw, plan, settings, body);
            }

            var stamina = Mathf.Min(state.Stamina, StaminaCap(settings));
            var gaitState = state;
            gaitState.Posture = posture;
            var sprinting = CanSprint(gaitState, safe, move, stamina, settings);

            // Gait (ADR 003 step S7): the target velocity, reached at the acceleration rates. The velocity is reconciled
            // state, so a replay accelerates exactly like the first run did.
            var speed = sprinting ? settings.SprintSpeed : GaitSpeed(posture, safe, move, settings);
            var world = Quaternion.Euler(0f, yaw, 0f) * new Vector3(move.x, 0f, move.y) * speed;
            var velocity = Accelerate(state.HorizontalVelocity, new Vector2(world.x, world.z), dt, settings);

            // The push (server only) is added on top and never stored: it must not accelerate or linger.
            var horizontal = new Vector3(velocity.x, 0f, velocity.y);
            if (externalVelocity.x != 0f || externalVelocity.z != 0f)
            {
                horizontal += new Vector3(externalVelocity.x, 0f, externalVelocity.z);
            }

            float verticalVelocity;
            if (state.Grounded)
            {
                // Down as fast as forward: the feet follow slopes up to 45 degrees (the controller's limit) downhill too.
                verticalVelocity = jumping
                    ? settings.JumpSpeed
                    : -Mathf.Max(settings.GroundStickSpeed, new Vector2(horizontal.x, horizontal.z).magnitude);
            }
            else
            {
                verticalVelocity = Mathf.Max(state.VerticalVelocity + settings.Gravity * dt, -settings.MaxFallSpeed);
            }

            var displacement = (horizontal + Vector3.up * verticalVelocity) * dt;
            var position = body.Move(state.Position, displacement, out var grounded);
            if (state.Grounded && !jumping && !grounded)
            {
                // Over an edge: that push was only to find the ground. The fall starts here, from rest.
                position.y = Mathf.Max(position.y, Mathf.Min(state.Position.y, position.y - verticalVelocity * dt));
                body.Teleport(position);
                verticalVelocity = 0f;
            }

            // Stamina, integers only: sprint ticks drain, a jump costs a flat amount, and either restarts the regen
            // delay; otherwise the delay counts down, then stamina regenerates every tick.
            var regenDelay = (int)state.RegenDelayTicks;
            var spent = false;
            if (sprinting)
            {
                stamina = Mathf.Max(0, stamina - settings.SprintDrainPerTick);
                spent = true;
            }

            if (jumping && settings.JumpStaminaCost > 0)
            {
                stamina = Mathf.Max(0, stamina - settings.JumpStaminaCost);
                spent = true;
            }

            DelayOrRegen(spent, ref stamina, ref regenDelay, settings);

            return new MotorState
            {
                Position = position,
                Yaw = yaw,
                // Landed (or standing): stop accumulating fall speed. Rising into a ceiling is left to gravity.
                VerticalVelocity = grounded && verticalVelocity < 0f ? 0f : verticalVelocity,
                Grounded = grounded,
                HorizontalVelocity = velocity,
                // Sanitize clamped to the old posture's limits; a posture change this tick applies the new ones.
                Pitch = posture != current ? Sanitize(input, gaitState, settings).Pitch : safe.Pitch,
                Posture = posture,
                PostureTicks = posture != state.Posture ? (byte)0
                    : state.PostureTicks < byte.MaxValue ? (byte)(state.PostureTicks + 1) : byte.MaxValue,
                Aiming = aiming,
                Sprinting = sprinting,
                Stamina = (ushort)Mathf.Max(0, stamina),
                RegenDelayTicks = (byte)regenDelay,
            };
        }

        /// <summary>
        /// A tick that spent stamina restarts the regen delay; otherwise the delay counts down, then stamina regenerates.
        /// </summary>
        private static void DelayOrRegen(bool spent, ref int stamina, ref int regenDelay, in PlayerMotorSettings settings)
        {
            if (spent)
            {
                regenDelay = Mathf.Clamp(settings.StaminaRegenDelayTicks, 0, byte.MaxValue);
            }
            else if (regenDelay > 0)
            {
                regenDelay--;
            }
            else
            {
                stamina = Mathf.Min(StaminaCap(settings), stamina + Mathf.Max(0, settings.StaminaRegenPerTick));
            }
        }

        // ------------------------------------------------------------------ vault (ADR 003 step S12)

        /// <summary>
        /// The obstacle top is searched this far behind the near face the knee probe hit, metres; for an obstacle thinner
        /// than that (a fence panel) again at a tenth of it (<see cref="CheckVault"/>).
        /// </summary>
        public const float VaultTopProbeInset = 0.05f;

        /// <summary>
        /// The ground the heights are measured from is searched this far below the feet (a grounded CharacterController
        /// rests up to its skin width above the floor), metres.
        /// </summary>
        public const float VaultGroundProbeDepth = 0.1f;

        /// <summary>
        /// The thin/deep probe looks this far beyond <see cref="VaultSettings.MaxDepth"/>, so an obstacle exactly MaxDepth
        /// deep is thin (the probe would otherwise graze its back edge, and the result depend on rounding), metres.
        /// </summary>
        public const float VaultDepthEpsilon = 0.01f;

        /// <summary>Slack on the min/max obstacle height (a 1.2 m wall reads as 1.2 +- a float bit), metres.</summary>
        public const float VaultHeightTolerance = 0.01f;

        /// <summary>A mantle's landing must be this flat (its height within this of the top at the near face), metres.</summary>
        public const float VaultTopTolerance = 0.05f;

        /// <summary>Ticks a vault takes (<see cref="VaultSettings.DurationTicks"/> within 1..255).</summary>
        public static int VaultDuration(in PlayerMotorSettings settings) => Mathf.Clamp(settings.Vault.DurationTicks, 1, byte.MaxValue);

        /// <summary>
        /// True when the step from <paramref name="before"/> to <paramref name="after"/> was part of a vault (its first,
        /// a middle or its last tick). No shot is fired in such a tick (the debug fire drops the press, and the server
        /// records the input as not fired), because the body's facing is locked to the vault direction.
        /// </summary>
        public static bool IsVaultTick(in MotorState before, in MotorState after) =>
            before.VaultTicksLeft > 0 || after.VaultTicksLeft > 0;

        /// <summary>
        /// How far the vault path stays at the apex after the rise (<see cref="VaultPosition"/>): the deepest thin obstacle
        /// (<see cref="VaultSettings.MaxDepth"/> + <see cref="VaultDepthEpsilon"/>) plus the capsule's diameter, so the
        /// capsule's back has passed the far face before the feet come down, metres.
        /// </summary>
        public static float VaultOverLength(in PlayerMotorSettings settings) =>
            Mathf.Max(0f, settings.Vault.MaxDepth) + VaultDepthEpsilon + 2f * settings.StandCapsule.Radius;

        /// <summary>
        /// The feet during a vault at <paramref name="progress"/> (0 = start, 1 = end), a pure function (review round 4:
        /// the path clears the obstacle where it is, not only at its middle). Three straight pieces along the start-end
        /// line, walked at one speed: up to the apex (<paramref name="apexHeight"/> above the start) while moving
        /// <paramref name="rise"/> forward (the capsule's front reaches the near face just as the feet reach the apex),
        /// over at the apex for <paramref name="overLength"/> (thin obstacle: until the capsule has passed its far face;
        /// clamped at the end, so a mantle settles onto the top), then straight to <paramref name="end"/>. The last tick
        /// uses <paramref name="end"/> exactly (see <see cref="VaultTick"/>).
        /// </summary>
        public static Vector3 VaultPosition(Vector3 start, Vector3 end, float apexHeight, float rise, float overLength,
            float progress)
        {
            var dx = end.x - start.x;
            var dz = end.z - start.z;
            var length = Mathf.Sqrt(dx * dx + dz * dz);
            var apex = Mathf.Max(0f, apexHeight);
            var a = Mathf.Clamp(rise, 0f, length);
            var b = Mathf.Clamp(a + Mathf.Max(0f, overLength), a, length);
            var top = start.y + apex;
            var rising = Mathf.Sqrt(a * a + apex * apex);
            var over = b - a;
            var drop = top - end.y;
            var landing = Mathf.Sqrt((length - b) * (length - b) + drop * drop);
            var total = rising + over + landing;
            if (!(total > 1e-6f))
            {
                return Vector3.Lerp(start, end, progress);
            }

            var walked = Mathf.Clamp01(progress) * total;
            float along, y;
            if (walked <= rising)
            {
                var t = rising > 0f ? walked / rising : 1f;
                along = a * t;
                y = start.y + apex * t;
            }
            else if (walked <= rising + over)
            {
                along = a + (walked - rising);
                y = top;
            }
            else
            {
                var t = landing > 0f ? (walked - rising - over) / landing : 1f;
                along = b + (length - b) * t;
                y = top + (end.y - top) * t;
            }

            var f = length > 1e-6f ? along / length : 0f;
            return new Vector3(start.x + dx * f, y, start.z + dz * f);
        }

        /// <summary><see cref="CheckVault"/> found a vault (over or onto the obstacle).</summary>
        public static bool TryFindVault(IMotorBody body, Vector3 feet, float yaw, in PlayerMotorSettings settings,
            out VaultPlan plan) => CheckVault(body, feet, yaw, settings, out plan) <= VaultCheck.OntoObstacle;

        /// <summary>
        /// Looks for a vault from <paramref name="feet"/> along <paramref name="yaw"/> (ADR 003 step S12). Deterministic:
        /// the body only answers level-geometry queries (<see cref="IMotorBody.Raycast"/>, <see cref="IMotorBody.CanOccupy"/>;
        /// never players), so the server and a replay find the same plan. Heights are measured from the ground under the
        /// feet (a down ray at the centre line, up to <see cref="VaultGroundProbeDepth"/> below them; review round 4: a
        /// grounded CharacterController rests up to its skin width above the floor, which made a 0.5 m wall read 0.46-0.49
        /// m), else from the feet. In order: the knee probe (<see cref="VaultSettings.KneeHeight"/>, forward) must hit a near
        /// face within <see cref="VaultSettings.ProbeDistance"/>; the chest probe (<see cref="VaultSettings.ChestHeight"/>)
        /// must be clear up to just behind that face; a down ray just behind the face finds the top (again closer to the
        /// face when the first ray found nothing as high as the knee probe: a panel thinner than
        /// <see cref="VaultTopProbeInset"/>), which must be <see cref="VaultSettings.MinHeight"/>..
        /// <see cref="VaultSettings.MaxHeight"/> above the ground; a down ray at face + <see cref="VaultSettings.MaxDepth"/>
        /// + <see cref="VaultDepthEpsilon"/> decides thin (the surface there is lower: vault over, land at face + MaxDepth +
        /// radius + <see cref="VaultSettings.LandingOffset"/> on the ground found there, at most MaxHeight below the feet
        /// and no higher than the top) or deep (still the top: mantle, land at face + radius + LandingOffset on a top
        /// within <see cref="VaultTopTolerance"/>); the chest probe must be clear to the landing (+ radius); the standing
        /// capsule must fit at the landing; and the crouched capsule must fit where the path is at its apex
        /// (<see cref="VaultPosition"/>: where the rise ends, over the obstacle and where the drop starts; room for the
        /// tucked body, so a window's lintel stops it).
        /// </summary>
        public static VaultCheck CheckVault(IMotorBody body, Vector3 feet, float yaw, in PlayerMotorSettings settings,
            out VaultPlan plan)
        {
            plan = default;
            body ??= FlatGround.Instance;
            var v = settings.Vault;
            var radius = settings.StandCapsule.Radius;
            var forward = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
            forward.y = 0f;
            var up = Vector3.up;

            // The ground under the player: every height below is measured from it, not from the floating root.
            var ground = feet;
            if (body.Raycast(feet + up * v.KneeHeight, Vector3.down, v.KneeHeight + VaultGroundProbeDepth, out var groundDrop))
            {
                ground.y = feet.y + v.KneeHeight - groundDrop;
            }

            if (!body.Raycast(ground + up * v.KneeHeight, forward, v.ProbeDistance, out var near))
            {
                return VaultCheck.NoObstacle;
            }

            var chest = ground + up * v.ChestHeight;
            if (body.Raycast(chest, forward, near + VaultTopProbeInset, out _))
            {
                return VaultCheck.TooHigh; // the obstacle reaches the chest
            }

            // The top, just behind the face. The knee probe hit the face, so the top is at least that high: a lower hit (or
            // none) means the ray started beyond a panel thinner than the inset; look again right behind the face.
            var topFound = body.Raycast(chest + forward * (near + VaultTopProbeInset), Vector3.down, v.ChestHeight, out var topDrop);
            if (!topFound || v.ChestHeight - topDrop < v.KneeHeight)
            {
                topFound = body.Raycast(chest + forward * (near + VaultTopProbeInset * 0.1f), Vector3.down, v.ChestHeight,
                    out topDrop);
            }

            if (!topFound)
            {
                return VaultCheck.TooLow; // the knee hit something whose top is not above the ground (a slope's edge)
            }

            var height = v.ChestHeight - topDrop;
            if (height < v.MinHeight - VaultHeightTolerance)
            {
                return VaultCheck.TooLow;
            }

            if (height > v.MaxHeight + VaultHeightTolerance)
            {
                return VaultCheck.TooHigh;
            }

            var downLength = v.ChestHeight + v.MaxHeight;
            var deep = body.Raycast(chest + forward * (near + v.MaxDepth + VaultDepthEpsilon), Vector3.down, downLength,
                           out var farDrop) &&
                       v.ChestHeight - farDrop >= height - VaultTopTolerance;
            var landing = deep ? near + radius + v.LandingOffset : near + v.MaxDepth + radius + v.LandingOffset;
            if (!body.Raycast(chest + forward * landing, Vector3.down, downLength, out var landDrop))
            {
                return VaultCheck.NoLanding;
            }

            var landHeight = v.ChestHeight - landDrop;
            if (deep ? Mathf.Abs(landHeight - height) > VaultTopTolerance : landHeight > height + VaultHeightTolerance)
            {
                return VaultCheck.NoLanding;
            }

            if (body.Raycast(chest, forward, landing + radius, out _))
            {
                return VaultCheck.PathBlocked;
            }

            var end = ground + forward * landing + up * landHeight;
            var stand = settings.Capsule(Posture.Stand);
            if (!body.CanOccupy(end, stand.Height, stand.Radius))
            {
                return VaultCheck.LandingBlocked;
            }

            // Room for the tucked body where the path really is at its apex: where the rise ends (the capsule's front at
            // the face), over the middle, and where the drop starts (VaultPosition).
            var apex = ground.y - feet.y + height + v.Clearance;
            var rise = Mathf.Max(0f, near - radius);
            var overEnd = Mathf.Min(rise + VaultOverLength(settings), landing);
            var tuck = settings.Capsule(Posture.Crouch);
            var apexFeet = feet + up * apex;
            if (!body.CanOccupy(apexFeet + forward * rise, tuck.Height, radius) ||
                !body.CanOccupy(apexFeet + forward * ((rise + overEnd) * 0.5f), tuck.Height, radius) ||
                !body.CanOccupy(apexFeet + forward * overEnd, tuck.Height, radius))
            {
                return VaultCheck.PathBlocked;
            }

            plan = new VaultPlan
            {
                End = end,
                ArcHeight = apex,
                Rise = rise,
                ObstacleHeight = height,
                ObstacleDistance = near,
            };
            return deep ? VaultCheck.OntoObstacle : VaultCheck.OverObstacle;
        }

        /// <summary>
        /// The tick a vault starts: the state stores start (the feet now), end, arc and the ticks left; the facing is
        /// locked to the vault direction (the input's yaw this tick, which the probes used); the stamina cost is paid
        /// (never refused, like a jump); the horizontal velocity becomes run speed along the vault, which is what the
        /// player keeps when it ends. Then the first of its ticks runs at once.
        /// </summary>
        private static MotorState StartVault(in MotorState state, in PlayerInput safe, float yaw, in VaultPlan plan,
            in PlayerMotorSettings settings, IMotorBody body)
        {
            var stamina = Mathf.Min(state.Stamina, StaminaCap(settings));
            var regenDelay = (int)state.RegenDelayTicks;
            var cost = Mathf.Max(0, settings.Vault.StaminaCost);
            if (cost > 0)
            {
                stamina = Mathf.Max(0, stamina - cost);
            }

            DelayOrRegen(cost > 0, ref stamina, ref regenDelay, settings);
            var direction = new Vector2(plan.End.x - state.Position.x, plan.End.z - state.Position.z);
            var vaulting = state;
            vaulting.Yaw = yaw;
            vaulting.HorizontalVelocity = direction.sqrMagnitude > 0f ? direction.normalized * settings.RunSpeed : Vector2.zero;
            vaulting.Stamina = (ushort)stamina;
            vaulting.RegenDelayTicks = (byte)regenDelay;
            vaulting.VaultStart = state.Position;
            vaulting.VaultEnd = plan.End;
            vaulting.VaultArcHeight = plan.ArcHeight;
            vaulting.VaultRise = plan.Rise;
            vaulting.VaultTicksLeft = (byte)VaultDuration(settings);
            return VaultTick(vaulting, safe, settings, body, spent: true);
        }

        /// <summary>
        /// One tick of a running vault, a pure function of the reconciled state: progress = (duration - ticks left after
        /// this tick) / duration, the feet at <see cref="VaultPosition"/> (the end exactly on the last tick), put there
        /// with <see cref="IMotorBody.Teleport"/> (no Move: no collision, no soft push, no gravity). The input only sets
        /// the pitch: no movement, posture change, jump, vault or aim; the yaw stays the vault direction. Airborne until
        /// the last tick (grounded on the landing, vertical speed 0). Sprinting and the horizontal velocity are carried
        /// through (a sprint into a vault goes on after it without the restart threshold); stamina only regenerates.
        /// </summary>
        private static MotorState VaultTick(in MotorState state, in PlayerInput safe, in PlayerMotorSettings settings,
            IMotorBody body, bool spent)
        {
            var duration = VaultDuration(settings);
            var left = Mathf.Min(state.VaultTicksLeft, duration) - 1;
            var position = left == 0
                ? state.VaultEnd
                : VaultPosition(state.VaultStart, state.VaultEnd, state.VaultArcHeight, state.VaultRise,
                    VaultOverLength(settings), (duration - left) / (float)duration);
            body.Teleport(position);

            var stamina = Mathf.Min(state.Stamina, StaminaCap(settings));
            var regenDelay = (int)state.RegenDelayTicks;
            if (!spent)
            {
                DelayOrRegen(false, ref stamina, ref regenDelay, settings);
            }

            var posture = SimulatedPosture(state.Posture);
            return new MotorState
            {
                Position = position,
                Yaw = state.Yaw,
                VerticalVelocity = 0f,
                Grounded = left == 0,
                HorizontalVelocity = state.HorizontalVelocity,
                Pitch = settings.Pitch(posture).Clamp(safe.Pitch),
                Posture = posture,
                PostureTicks = posture != state.Posture ? (byte)0
                    : state.PostureTicks < byte.MaxValue ? (byte)(state.PostureTicks + 1) : byte.MaxValue,
                Aiming = false,
                Sprinting = state.Sprinting,
                Stamina = (ushort)Mathf.Max(0, stamina),
                RegenDelayTicks = (byte)regenDelay,
                // Cleared on the last tick, so an idle state never carries an old vault.
                VaultTicksLeft = (byte)left,
                VaultStart = left > 0 ? state.VaultStart : Vector3.zero,
                VaultEnd = left > 0 ? state.VaultEnd : Vector3.zero,
                VaultArcHeight = left > 0 ? state.VaultArcHeight : 0f,
                VaultRise = left > 0 ? state.VaultRise : 0f,
            };
        }

        /// <summary>
        /// The posture after this tick (ADR 003, "Rules in Step"): the requested one (sanitized: Stand or Crouch), except
        /// that Sprint held or a Jump press asks to stand up. Going down is always allowed; standing up only where the
        /// standing capsule fits (<see cref="IMotorBody.CanOccupy"/>, level geometry only), otherwise the player stays
        /// crouched (and the Jump or Sprint is ignored); no change while airborne.
        /// </summary>
        public static Posture NextPosture(in MotorState state, in PlayerInput safe, in PlayerMotorSettings settings,
            IMotorBody body)
        {
            var current = SimulatedPosture(state.Posture);
            if (!state.Grounded)
            {
                return current;
            }

            var desired = safe.Has(PlayerButtons.Sprint) || safe.Has(PlayerButtons.Jump)
                ? Posture.Stand
                : SimulatedPosture(safe.RequestedPosture);
            if (desired == current || desired == Posture.Crouch)
            {
                return desired;
            }

            var stand = settings.Capsule(Posture.Stand);
            return (body ?? FlatGround.Instance).CanOccupy(state.Position, stand.Height, stand.Radius)
                ? Posture.Stand
                : current;
        }

        /// <summary>Crouch, or Stand for anything else (Prone is reserved, D4: never simulated).</summary>
        public static Posture SimulatedPosture(Posture posture) => posture == Posture.Crouch ? Posture.Crouch : Posture.Stand;

        private static void SetShape(IMotorBody body, Posture posture, in PlayerMotorSettings settings)
        {
            var shape = settings.Capsule(posture);
            body.SetShape(shape.Height, shape.Radius);
        }

        /// <summary>
        /// A keyboard diagonal is exactly 45 degrees: without this margin the cone test of a 45 degree
        /// <see cref="PlayerMotorSettings.SprintMaxAngle"/> would depend on the last bit of a tangent.
        /// </summary>
        private const float SprintConeTolerance = 1e-4f;

        /// <summary>
        /// The state a player spawns with: standing on the ground at <paramref name="position"/> (<c>Grounded</c>, so the
        /// broadcast does not show a falling player while the server waits for the owner's first input), facing
        /// <paramref name="yaw"/>, full stamina. Server and owner both start from it; the first step settles
        /// <c>Grounded</c> from the body.
        /// </summary>
        public static MotorState Spawn(Vector3 position, float yaw, in PlayerMotorSettings settings) => new MotorState
        {
            Position = position,
            Yaw = yaw,
            Grounded = true,
            Stamina = (ushort)StaminaCap(settings),
        };

        /// <summary>
        /// Sprint rules (ADR 003, "Rules in Step"): Sprint held, not aiming, standing, on the ground (a sprint that left
        /// the ground with a jump goes on in the air), moving mostly forward (forward stick above
        /// <see cref="PlayerMotorSettings.SprintMinForward"/> and within <see cref="PlayerMotorSettings.SprintMaxAngle"/>
        /// of straight ahead) and with stamina: a running sprint goes on while any is left, a new one needs
        /// <see cref="PlayerMotorSettings.SprintRestartStamina"/> (hysteresis after exhaustion).
        /// </summary>
        public static bool CanSprint(in MotorState state, in PlayerInput safe, Vector2 move, int stamina,
            in PlayerMotorSettings settings)
        {
            if (!safe.Has(PlayerButtons.Sprint) || safe.Has(PlayerButtons.Aim) || state.Posture != Posture.Stand ||
                !(state.Grounded || state.Sprinting) || !(move.y > settings.SprintMinForward))
            {
                return false;
            }

            var maxSideways = move.y * Mathf.Tan(settings.SprintMaxAngle * Mathf.Deg2Rad) + SprintConeTolerance;
            if (!(Mathf.Abs(move.x) <= maxSideways))
            {
                return false;
            }

            return state.Sprinting ? stamina > 0 : stamina >= settings.SprintRestartStamina;
        }

        /// <summary>
        /// Speed of the walking gaits for a full stick (<paramref name="move"/> scales it): run, or walk with the Walk
        /// toggle; crouched at most <see cref="PlayerMotorSettings.CrouchSpeed"/>; times the aim multiplier; times a
        /// direction multiplier that is <see cref="PlayerMotorSettings.BackStrafeMultiplier"/> straight sideways or
        /// backwards and blends linearly to 1 with the forward part of the move direction.
        /// </summary>
        public static float GaitSpeed(Posture posture, in PlayerInput safe, Vector2 move, in PlayerMotorSettings settings)
        {
            var speed = safe.Has(PlayerButtons.Walk) ? settings.WalkSpeed : settings.RunSpeed;
            if (posture == Posture.Crouch)
            {
                speed = Mathf.Min(speed, settings.CrouchSpeed);
            }

            if (safe.Has(PlayerButtons.Aim))
            {
                speed *= settings.AimSpeedMultiplier;
            }

            var length = move.magnitude;
            if (length > 0f)
            {
                speed *= Mathf.Lerp(settings.BackStrafeMultiplier, 1f, Mathf.Clamp01(move.y / length));
            }

            return speed;
        }

        /// <summary>
        /// <paramref name="current"/> moved towards <paramref name="target"/> by at most run speed / time x
        /// <paramref name="dt"/>: the acceleration time when the target is at least as fast as the current velocity
        /// (starting, speeding up, turning), else the deceleration time. A time of 0 reaches the target at once.
        /// </summary>
        public static Vector2 Accelerate(Vector2 current, Vector2 target, float dt, in PlayerMotorSettings settings)
        {
            var time = target.sqrMagnitude >= current.sqrMagnitude ? settings.AccelerationTime : settings.DecelerationTime;
            if (!(time > 0f) || !(settings.RunSpeed > 0f))
            {
                return target;
            }

            return Vector2.MoveTowards(current, target, settings.RunSpeed / time * dt);
        }

        /// <summary>
        /// Tick counts that follow from the stamina settings, counted exactly like <c>Step</c> does (the inspector
        /// shows them; <c>PlayerMotorSimulationTests</c> check them against the simulation). Assumes valid settings
        /// (drain and regen at least 1).
        /// </summary>
        public static StaminaTimings Timings(in PlayerMotorSettings settings)
        {
            var max = StaminaCap(settings);
            var drain = Mathf.Max(1, settings.SprintDrainPerTick);
            var regen = Mathf.Max(1, settings.StaminaRegenPerTick);
            var delay = Mathf.Clamp(settings.StaminaRegenDelayTicks, 0, byte.MaxValue);
            var restart = Mathf.Clamp(settings.SprintRestartStamina, 0, max);
            return new StaminaTimings(
                sprintTicksFromFull: (max + drain - 1) / drain,
                exhaustedToRestartTicks: delay + (restart + regen - 1) / regen,
                emptyToFullTicks: delay + (max + regen - 1) / regen);
        }

        /// <summary>Full stamina, within what <see cref="MotorState.Stamina"/> (a ushort) holds.</summary>
        public static int StaminaCap(in PlayerMotorSettings settings) => Mathf.Clamp(settings.StaminaMax, 0, ushort.MaxValue);

        /// <summary>
        /// Makes a received input safe to simulate: a NaN or infinite yaw keeps the state's yaw (0 if that is not finite
        /// either), a non-finite move becomes zero (stand still), a non-finite pitch keeps the state's pitch (0 if that
        /// is not finite either) and every pitch is clamped to the limits of the state's posture, a requested posture
        /// other than Stand or Crouch becomes Stand (Prone is reserved, D4), and unknown button bits are cleared. Sprint
        /// counts as released while Trigger is held (ADR 005 "Rules in WeaponSimulation.Step"; like Aim, it stops a sprint,
        /// and it does not ask a crouched player to stand up either), so the motor and the weapon step agree that a held
        /// trigger never sprints. The weapon byte needs nothing: every value is valid.
        /// Without this a modified client could push NaN into the authoritative state or look through the floor.
        /// </summary>
        public static PlayerInput Sanitize(in PlayerInput input, in MotorState state, in PlayerMotorSettings settings)
        {
            var safe = input;
            if (!IsFinite(safe.Yaw))
            {
                safe.Yaw = IsFinite(state.Yaw) ? state.Yaw : 0f;
            }

            if (!IsFinite(safe.Move.x) || !IsFinite(safe.Move.y))
            {
                safe.Move = Vector2.zero;
            }

            if (!IsFinite(safe.Pitch))
            {
                safe.Pitch = IsFinite(state.Pitch) ? state.Pitch : 0f;
            }

            safe.Pitch = settings.Pitch(state.Posture).Clamp(safe.Pitch);
            if (safe.RequestedPosture != Posture.Stand && safe.RequestedPosture != Posture.Crouch)
            {
                safe.RequestedPosture = Posture.Stand;
            }

            safe.Buttons &= KnownButtons;
            if (safe.Has(PlayerButtons.Trigger))
            {
                safe.Buttons &= ~PlayerButtons.Sprint;
            }

            return safe;
        }

        /// <summary>
        /// The input the server simulates for a tick whose input did not arrive (ADR 003, D8); <paramref name="missedTicks"/>
        /// counts the missing ticks in a row including this one (1 for the first). Up to
        /// <see cref="PlayerMotorSettings.InputRepeatTicks"/> of them: <see cref="LostInputFallback.Repeat"/> =
        /// <paramref name="lastKnown"/> without its edge button and without the Trigger (ADR 005 W3; a Sprint held with it
        /// is dropped too, since the trigger had released it), so a press happens once, never twice, and a player who
        /// keeps walking, aiming or crouching is not stopped for a late tick; <see cref="LostInputFallback.Stand"/> (the
        /// Phase 1 behaviour, kept for A/B measurements) = stand still, keep facing, pitch and posture, no buttons;
        /// <see cref="LostInputFallback.Hold"/> skips the step instead (<see cref="HoldsState"/>; this method then
        /// gives the stop input). From the next missing tick on, whatever the mode: stop (move zero, no Sprint, Walk,
        /// Jump or Trigger), keep facing, pitch, posture and, except under <c>Stand</c>, the last known Aim, so a client
        /// that stops sending while still connected (a frozen window, a background browser tab) does not walk on for
        /// the server. Every mode keeps the weapon byte (counters, slot and mode unchanged); the weapon step does not run
        /// on a fallback tick anyway.
        /// </summary>
        public static PlayerInput FallbackInput(in PlayerInput lastKnown, in MotorState state, LostInputFallback mode,
            int missedTicks, in PlayerMotorSettings settings)
        {
            var withinRepeat = missedTicks <= settings.InputRepeatTicks;
            if (mode == LostInputFallback.Repeat && withinRepeat)
            {
                var repeated = lastKnown;
                if (repeated.Has(PlayerButtons.Trigger))
                {
                    repeated.Buttons &= ~PlayerButtons.Sprint;
                }

                repeated.Buttons &= ~(EdgeButtons | PlayerButtons.Trigger);
                return repeated;
            }

            return new PlayerInput
            {
                Yaw = state.Yaw,
                Pitch = state.Pitch,
                RequestedPosture = state.Posture,
                Buttons = mode == LostInputFallback.Stand ? PlayerButtons.None : lastKnown.Buttons & PlayerButtons.Aim,
                Weapon = lastKnown.Weapon,
            };
        }

        /// <summary>
        /// True when the server skips the step of a tick without input (<see cref="LostInputFallback.Hold"/>, within
        /// <see cref="PlayerMotorSettings.InputRepeatTicks"/> missing ticks in a row): the state stays exactly as it was.
        /// </summary>
        public static bool HoldsState(LostInputFallback mode, int missedTicks, in PlayerMotorSettings settings) =>
            mode == LostInputFallback.Hold && missedTicks <= settings.InputRepeatTicks;

        /// <summary>
        /// True when a tick without input repeats the player's last input (<see cref="LostInputFallback.Repeat"/>, within
        /// <see cref="PlayerMotorSettings.InputRepeatTicks"/> missing ticks in a row): the player moves as if an input ran.
        /// The server's input catch-up counts such a tick as a step (ADR 005 W22, <c>InputCatchUp.CountRepeatedStep</c>).
        /// </summary>
        public static bool RepeatsInput(LostInputFallback mode, int missedTicks, in PlayerMotorSettings settings) =>
            mode == LostInputFallback.Repeat && missedTicks <= settings.InputRepeatTicks;

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        /// <summary><see cref="Step(in MotorState,in PlayerInput,float,in PlayerMotorSettings,IMotorBody)"/> with default settings on flat ground.</summary>
        public static MotorState Step(in MotorState state, in PlayerInput input, float dt) =>
            Step(state, input, dt, PlayerMotorSettings.Default, FlatGround.Instance);
    }

    /// <summary>What the stamina settings mean in ticks (<see cref="PlayerMotorSimulation.Timings"/>).</summary>
    public readonly struct StaminaTimings
    {
        /// <summary>Sprint ticks from full stamina; the last one ends at 0.</summary>
        public readonly int SprintTicksFromFull;

        /// <summary>Ticks without sprinting after the last sprint tick (stamina 0) before a sprint can start again.</summary>
        public readonly int ExhaustedToRestartTicks;

        /// <summary>Ticks from the last tick that spent stamina (at 0) until it is full again.</summary>
        public readonly int EmptyToFullTicks;

        public StaminaTimings(int sprintTicksFromFull, int exhaustedToRestartTicks, int emptyToFullTicks)
        {
            SprintTicksFromFull = sprintTicksFromFull;
            ExhaustedToRestartTicks = exhaustedToRestartTicks;
            EmptyToFullTicks = emptyToFullTicks;
        }
    }

    /// <summary>An endless, obstacle-free plane at y = 0 (any capsule fits anywhere).</summary>
    public sealed class FlatGround : IMotorBody
    {
        public static readonly FlatGround Instance = new FlatGround();

        public void SetShape(float height, float radius) { }

        public bool CanOccupy(Vector3 feet, float height, float radius) => true;

        /// <summary>Only the ground plane can be hit (from above, going down).</summary>
        public bool Raycast(Vector3 origin, Vector3 direction, float distance, out float hitDistance) =>
            RaycastGround(origin, direction, distance, out hitDistance);

        public void Teleport(Vector3 position) { }

        /// <summary>A ray against the plane y = 0, from above it.</summary>
        public static bool RaycastGround(Vector3 origin, Vector3 direction, float distance, out float hitDistance)
        {
            hitDistance = 0f;
            if (!(direction.y < 0f) || !(origin.y >= 0f))
            {
                return false;
            }

            var t = origin.y / -direction.y;
            if (!(t <= distance))
            {
                return false;
            }

            hitDistance = t;
            return true;
        }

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

        /// <summary>Height, radius and centre (feet at the root); untouched when they already match.</summary>
        public void SetShape(float height, float radius)
        {
            if (_controller.height == height && _controller.radius == radius && _controller.center.y == height / 2f)
            {
                return;
            }

            _controller.height = height;
            _controller.radius = radius;
            _controller.center = new Vector3(0f, height / 2f, 0f);
        }

        /// <summary>
        /// <see cref="Physics.CheckCapsule(Vector3,Vector3,float,int,QueryTriggerInteraction)"/> on the level only, triggers
        /// ignored, raised by the skin width (centre = height / 2 + skin), so the ground the player stands on does not
        /// count and the feet stay where they are.
        /// </summary>
        public bool CanOccupy(Vector3 feet, float height, float radius)
        {
            var skin = _controller.skinWidth;
            var bottom = feet + Vector3.up * (radius + skin);
            var top = feet + Vector3.up * (Mathf.Max(height - radius, radius) + skin);
            return !Physics.CheckCapsule(bottom, top, radius, GameLayers.LevelMask, QueryTriggerInteraction.Ignore);
        }

        /// <summary><see cref="Physics.Raycast(Vector3,Vector3,out RaycastHit,float,int,QueryTriggerInteraction)"/> on the level only, triggers ignored.</summary>
        public bool Raycast(Vector3 origin, Vector3 direction, float distance, out float hitDistance)
        {
            if (Physics.Raycast(origin, direction, out var hit, distance, GameLayers.LevelMask, QueryTriggerInteraction.Ignore))
            {
                hitDistance = hit.distance;
                return true;
            }

            hitDistance = 0f;
            return false;
        }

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
