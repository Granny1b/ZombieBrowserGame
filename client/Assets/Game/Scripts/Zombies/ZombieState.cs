namespace Game.Zombies
{
    /// <summary>
    /// High-level states of the server-side zombie AI. Only the server runs the state machine; clients receive the
    /// state in snapshots to pick animations and sounds.
    /// </summary>
    public enum ZombieState : byte
    {
        Idle = 0,
        Wander = 1,
        /// <summary>Moving towards a noise (gunshot, sprinting) without a visual on a target.</summary>
        Investigate = 2,
        Chase = 3,
        Attack = 4,
        Dead = 5,
    }
}
