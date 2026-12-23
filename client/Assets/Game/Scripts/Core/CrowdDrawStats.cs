namespace Game.Core
{
    /// <summary>
    /// What the client's zombie views did in the last frame: written by them, read by the frame log and the overlay.
    /// Counters only; nothing in the game may depend on them.
    /// </summary>
    public static class CrowdDrawStats
    {
        /// <summary>Bodies with a view, seen or not.</summary>
        public static int Bodies;

        /// <summary>Bodies the camera can see.</summary>
        public static int Drawn;

        /// <summary>Bodies skinned every frame.</summary>
        public static int FullMotion;

        /// <summary>Bodies shown as a baked pose.</summary>
        public static int Frozen;

        /// <summary>Bodies that have lost a limb.</summary>
        public static int Cut;

        /// <summary>Poses baked in this frame.</summary>
        public static int Bakes;

        /// <summary>Animators advanced in this frame.</summary>
        public static int AnimatorSteps;

        /// <summary>Bodies per mesh detail level, 0 = the original.</summary>
        public static readonly int[] PerDetail = new int[4];
    }
}
