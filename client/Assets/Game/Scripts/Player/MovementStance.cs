namespace Game.Player
{
    /// <summary>
    /// Locomotion states of the third-person character (roadmap Phase 2). Sent as part of the player input and
    /// validated by the server, which uses it for speed limits, noise radius (zombie attraction) and hitbox pose.
    /// </summary>
    public enum MovementStance : byte
    {
        Walk = 0,
        Run = 1,
        Sprint = 2,
        Crouch = 3,
        Prone = 4,
    }
}
