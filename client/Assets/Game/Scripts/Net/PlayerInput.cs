using System;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Net
{
    /// <summary>
    /// Buttons of one input sample (ADR 003, "Input"; ADR 005 W3). Jump is the only edge (pressed since the last tick);
    /// the others are held states. 16 bits on the wire, so later buttons do not change the format.
    /// </summary>
    [Flags]
    public enum PlayerButtons : ushort
    {
        None = 0,
        Jump = 1,
        Sprint = 2,

        /// <summary>
        /// The trigger (left mouse), held and latched: held at the tick or pressed at any time during it (ADR 005 W3; it
        /// was the Fire edge until Phase 3). Presses are counted separately (<see cref="WeaponInput.TriggerSeq"/> in
        /// <see cref="PlayerInput.Weapon"/>). While held, Sprint counts as released (<c>PlayerMotorSimulation.Sanitize</c>).
        /// </summary>
        Trigger = 4,

        /// <summary>Walk gait (a toggle in the sampler, sent as a held state): <c>PlayerMotorSettings.WalkSpeed</c> instead of run.</summary>
        Walk = 8,

        /// <summary>Aim (right mouse held): the camera zoom, the broadcast's aiming flag, the aim speed multiplier, no sprint.</summary>
        Aim = 16,
    }

    /// <summary>
    /// What the server simulates for a tick whose input did not arrive (late or lost; ADR 003, D8). Chosen at start-up
    /// with <c>-inputFallback repeat|stand|hold</c> (<see cref="LaunchOptions.InputFallback"/>), so they can be measured
    /// against each other with the <c>[Bot] correction</c> lines. Whatever the mode, only the first
    /// <c>PlayerMotorSettings.InputRepeatTicks</c> missing ticks in a row use it; after that the player stops (the
    /// <see cref="Stand"/> input, keeping aim), so a client that stops sending while still connected (a frozen window, a
    /// background browser tab) does not keep walking on the server.
    /// </summary>
    public enum LostInputFallback : byte
    {
        /// <summary>
        /// Repeat the player's last known input without its edge button (Jump) and the Trigger (ADR 005 W3). The default until ADR 005 W27. Ends exactly on
        /// the owner's prediction when the input is lost, but one step ahead of it when the input is only late (FishNet
        /// still simulates the late input on a later tick).
        /// </summary>
        Repeat = 0,

        /// <summary>The Phase 1 behaviour: stand still, keep facing (and pitch and posture).</summary>
        Stand = 1,

        /// <summary>
        /// Skip the step: the state stays exactly as it was (no move, no gravity). A late input then catches up exactly;
        /// a lost one costs the player that tick. The default since ADR 005 W27 (measured on the VM).
        /// </summary>
        Hold = 2,
    }

    /// <summary>
    /// One tick of player input, sent from the owning client to the server (rule 1: inputs, never results).
    /// Public fields only, so the netcode adapter can serialise it as is.
    /// </summary>
    public struct PlayerInput
    {
        /// <summary>Local move direction: x = strafe right, y = forward. Length is clamped to 1 by the simulation.</summary>
        public Vector2 Move;

        /// <summary>Absolute facing (degrees around +Y, 0 = +Z). Movement is relative to it.</summary>
        public float Yaw;

        /// <summary>
        /// Camera pitch, degrees (positive looks down, the camera's convention). The simulation clamps it to the current
        /// posture's limits (<c>PlayerMotorSettings.Pitch</c>); a non-finite value keeps the state's pitch.
        /// </summary>
        public float Pitch;

        public PlayerButtons Buttons;

        /// <summary>
        /// The absolute posture the player wants (the sampler turns its toggle keys into this value): never a toggle edge,
        /// so a lost, late or repeated input cannot flip the posture. Unknown values (and the reserved Prone, D4) are
        /// treated as Stand. The simulation changes <see cref="MotorState.Posture"/> towards it (step S8: down always, up
        /// only where the standing capsule fits, never in the air); Sprint or Jump also ask to stand up.
        /// </summary>
        public Posture RequestedPosture;

        /// <summary>
        /// The weapon byte (ADR 005 W3, <see cref="Combat.WeaponInput.Pack"/>): requested slot 2 b, requested fire mode 2 b,
        /// TriggerSeq 2 b, ReloadSeq 2 b. Absolute values and rolling press counters, never edges: a lost input is
        /// recovered by the next one, a repeated one adds nothing. Every value is valid (an unsupported mode is ignored).
        /// </summary>
        public byte Weapon;

        public bool Has(PlayerButtons button) => (Buttons & button) != 0;

        /// <summary>The weapon part of this input: <see cref="Weapon"/> plus the held <see cref="PlayerButtons.Trigger"/>.</summary>
        public WeaponInput WeaponInput => WeaponInput.Unpack(Weapon, Has(PlayerButtons.Trigger));
    }

    /// <summary>The simulated state of a player's movement; what the server reconciles clients to.</summary>
    public struct MotorState
    {
        /// <summary>Feet position (the CharacterController's transform position).</summary>
        public Vector3 Position;

        public float Yaw;

        /// <summary>Metres per second, positive up.</summary>
        public float VerticalVelocity;

        public bool Grounded;

        /// <summary>
        /// Horizontal velocity the player moves at (world x and z, m/s), without the server's soft-separation push: the
        /// acceleration state (ADR 003, D7). Reconciled, so replays accelerate exactly as before; also the owner's
        /// correction-free animation velocity.
        /// </summary>
        public Vector2 HorizontalVelocity;

        /// <summary>Pitch the player looks at, degrees (positive down), clamped to the posture's limits. Broadcast for aim poses.</summary>
        public float Pitch;

        /// <summary>The simulated posture (Stand or Crouch; Prone is reserved). Sets the controller capsule, speed, pitch limits, hitboxes and eye height.</summary>
        public Posture Posture;

        /// <summary>Ticks since the last posture change, saturating at 255 (the deterministic transition counter; nothing reads it yet).</summary>
        public byte PostureTicks;

        /// <summary>The Aim button was held in this step's input (broadcast flag; aim speed multiplier, no sprint).</summary>
        public bool Aiming;

        /// <summary>This step sprinted (the sprint rules and stamina allowed it). Broadcast flag; a running sprint goes on to 0 stamina.</summary>
        public bool Sprinting;

        /// <summary>Stamina, milli-units (integer, so replays and the server agree exactly). Full = <c>PlayerMotorSettings.StaminaMax</c>.</summary>
        public ushort Stamina;

        /// <summary>Ticks left before stamina regenerates (restarted by every sprint tick and jump).</summary>
        public byte RegenDelayTicks;

        /// <summary>
        /// Ticks of the running vault still to simulate after this one (ADR 003 step S12); 0 = not vaulting. While above
        /// 0 the feet follow a pure function of <see cref="VaultStart"/>, <see cref="VaultEnd"/>,
        /// <see cref="VaultArcHeight"/>, <see cref="VaultRise"/>, the settings and the progress, so a replay from a
        /// reconciled mid-vault state is exact. Broadcast as the vaulting flag.
        /// </summary>
        public byte VaultTicksLeft;

        /// <summary>Feet where the running vault started (zero when not vaulting).</summary>
        public Vector3 VaultStart;

        /// <summary>Feet where the running vault ends (zero when not vaulting).</summary>
        public Vector3 VaultEnd;

        /// <summary>
        /// Height of the vault's apex above <see cref="VaultStart"/>: the feet while they pass over the obstacle (its top
        /// plus the clearance), metres (0 when not vaulting).
        /// </summary>
        public float VaultArcHeight;

        /// <summary>
        /// Horizontal distance from <see cref="VaultStart"/> at which the feet reach the apex: where the capsule's front
        /// meets the obstacle's near face, metres (0 when not vaulting). Review round 4: the path rises before it moves
        /// over the obstacle, so the body never passes through it.
        /// </summary>
        public float VaultRise;

        /// <summary>
        /// The player carries weapons (ADR 005 W1): <see cref="Weapon"/> is simulated and reconciled
        /// (<c>MotorStateCodec</c> flag bit 7 = weapon block follows). False = unarmed; <see cref="Weapon"/> is then
        /// default and not sent.
        /// </summary>
        public bool Armed;

        /// <summary>
        /// The active weapon's predicted state (slot, mode, phase, magazine, press counters, timers), stepped by
        /// <c>WeaponSimulation.Step</c> after the motor in the same tick (<c>PlayerMotorSimulation.Step</c> with a loadout).
        /// Holstered magazines and reserve ammo are server-owned (<see cref="WeaponLoadout"/>, the WeaponInventory message).
        /// </summary>
        public WeaponState Weapon;
    }

    /// <summary>
    /// A shot request from a client as the server validates it: the server decides whether it hit (ADR 001, M6; ADR 003,
    /// D5). The server rebuilds the origin from its own state of the shooter after <see cref="InputTick"/>, requires that
    /// its own weapon step produced a shot on that input (ADR 005 W2) and checks <see cref="Direction"/> against that
    /// input's look; the range is <see cref="ShotRules.MaxRange"/>. On the wire it is the slim
    /// <see cref="FireRequestWire"/> (12 B, <see cref="FireRequestCodec"/>): direction octahedral, view tick as its low
    /// 16 bits (unwrapped against the arrival tick), alpha in 1/256.
    /// </summary>
    public struct FireRequest
    {
        /// <summary>Shot direction (normalised by the server): from the eye to the aim point the camera picked.</summary>
        public Vector3 Direction;

        /// <summary>
        /// The owner's tick of the input whose weapon step fired the shot: the tick FishNet gives that replicate (the
        /// owner's local tick when it ran it), so the server can find its own simulation of exactly that input.
        /// </summary>
        public uint InputTick;

        /// <summary>
        /// The view time the client drew other players at when it fired: the states of <see cref="Tick"/> and
        /// <see cref="Tick"/> + 1 blended by <see cref="Alpha"/> (<see cref="Net.ViewTime"/>). The server rewinds the
        /// hitboxes to exactly that blend, within its lag-compensation window.
        /// </summary>
        public uint Tick;

        /// <summary>0 (inclusive) to 1 (exclusive); anything else is rejected.</summary>
        public float Alpha;

        /// <summary>The kind of shot the client's weapon step produced (bullet, pellets, projectile, melee; ADR 005 W7).</summary>
        public ShotKind Kind;

        /// <remarks>A method, not a property, so the netcode serializer only sees the fields.</remarks>
        public ViewTime GetViewTime() => new ViewTime(Tick, Alpha);
    }
}
