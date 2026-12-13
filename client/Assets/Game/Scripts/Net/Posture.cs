namespace Game.Net
{
    /// <summary>
    /// Body posture of a player (ADR 003). Lives in Game.Net because the input, the motor state, the remote-state
    /// broadcast and the hitbox history all carry it. Gait (walk / run / sprint) is not a posture: the simulation
    /// derives it from input and stamina. Two bits on the wire.
    /// </summary>
    public enum Posture : byte
    {
        Stand = 0,
        Crouch = 1,

        /// <summary>Reserved (ADR 003, D4: prone is out of the Phase 2 milestone). Nothing produces it yet.</summary>
        Prone = 2,
    }
}
