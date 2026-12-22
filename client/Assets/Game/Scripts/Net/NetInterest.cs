namespace Game.Net
{
    /// <summary>
    /// Interest-management (area of interest) settings: which objects the server sends to which client.
    /// The netcode adapter turns these into its own observer rules; the scene generator writes them into assets.
    /// </summary>
    public static class NetInterest
    {
        /// <summary>A client sees other players within this distance of its own player, metres.</summary>
        public const float PlayerViewDistance = 80f;

        /// <summary>
        /// Extra distance, as a fraction of <see cref="PlayerViewDistance"/>, before a visible player is hidden again,
        /// so players walking along the edge do not pop in and out.
        /// </summary>
        public const float PlayerHideMargin = 0.1f;

        /// <summary>
        /// Grid cell size for crowds (load dummies, later zombies), metres. A client sees the 3 x 3 cells around its
        /// player, so crowd objects are visible from one to two cells away (40-80 m).
        /// </summary>
        public const int CrowdGridCellSize = 40;

        /// <summary>
        /// A crowd body with a player within this distance, or that is after somebody within a grid cell, gets a new keyframe 10
        /// times a second, the others 5 times or, idle and farther than <see cref="CrowdRareRateDistance"/>, 2.5 times, metres (ADR 025; it was 40 m for all). The rate is the same for every client: all
        /// draw the same way.
        /// </summary>
        public const float CrowdFastRateDistance = 20f;

        /// <summary>Beyond the reach of a scoped shot at a walking zombie, metres.</summary>
        public const float CrowdRareRateDistance = 80f;
    }
}
