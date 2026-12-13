using System;
using UnityEngine;

namespace Game.Net
{
    /// <summary>Buttons of one input sample.</summary>
    [Flags]
    public enum PlayerButtons : byte
    {
        None = 0,
        Jump = 1,
        Sprint = 2,
        Fire = 4,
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

        public PlayerButtons Buttons;

        public bool Has(PlayerButtons button) => (Buttons & button) != 0;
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
    }

    /// <summary>A shot request from a client: the server decides whether it hit (ADR 001, M6).</summary>
    public struct FireRequest
    {
        /// <summary>Range of the debug hitscan (client claim and server validation), metres.</summary>
        public const float DebugRange = 300f;

        public Vector3 Origin;
        public Vector3 Direction;

        /// <summary>
        /// The view time the client drew other players at when it fired: the states of <see cref="Tick"/> and
        /// <see cref="Tick"/> + 1 blended by <see cref="Alpha"/> (<see cref="Net.ViewTime"/>). The server rewinds the
        /// hitboxes to exactly that blend, within its lag-compensation window.
        /// </summary>
        public uint Tick;

        /// <summary>0 (inclusive) to 1 (exclusive); anything else is rejected.</summary>
        public float Alpha;

        /// <remarks>A method, not a property, so the netcode serializer only sees the fields.</remarks>
        public ViewTime GetViewTime() => new ViewTime(Tick, Alpha);
    }
}
