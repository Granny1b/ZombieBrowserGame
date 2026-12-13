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
        /// The server tick whose state the client was showing for other players when it fired (in the FishNet adapter:
        /// the last received server tick); the server rewinds the hitboxes to it.
        /// </summary>
        public uint Tick;
    }
}
