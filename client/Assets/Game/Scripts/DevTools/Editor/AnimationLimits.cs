namespace Game.DevTools.Editor
{
    /// <summary>
    /// The acceptance limits of <c>Documentation/Animation/ANIMATION_QUALITY_STANDARD.md</c>. The first block is the owner's
    /// standard; the second makes its words measurable ("significant", "within the rig's limits", "snapping"). Never widen one
    /// to let an animation pass: change the document, with the reason, first.
    /// </summary>
    public static class AnimationLimits
    {
        public const float PrimaryHandMm = 3f;
        public const float SecondaryHandMm = 5f;
        public const float HandDegrees = 5f;
        public const float DriftMm = 3f;
        public const float FingerContactPercent = 95f;
        public const float FootSlideMm = 15f;
        public const float LoopMm = 2f;
        public const float LoopDegrees = 2f;

        /// <summary>The weapon this deep in the body (hands excluded) is a significant intersection.</summary>
        public const float BodyPenetrationMm = 10f;

        /// <summary>
        /// Decided by the owner (2026-12-16): the sniper's stock may touch the right arm. It is longer than the room between forearm
        /// and upper arm. Still measured and reported, and past <see cref="StockInArmMm"/> it fails; the rest of the body counts as usual.
        /// </summary>
        public static bool StockMayTouchArm(string weapon) => weapon == "weapon.sniper_bolt";

        public const float StockInArmMm = 45f;

        /// <summary>A palm or finger this deep in the weapon is one (a finger of the rig is about 25 mm thick).</summary>
        public const float HandPenetrationMm = 8f;

        /// <summary>A finger touches when its skin is at most this far from the weapon.</summary>
        public const float FingerGapMm = 6f;

        /// <summary>Human wrist and elbow ranges, degrees.</summary>
        public const float WristFlexion = 70f, WristExtension = 70f, WristRadial = 25f, WristUlnar = 40f, ForearmRoll = 90f;

        public const float ElbowMin = 30f, ElbowMax = 172f;

        /// <summary>The elbow jumps about the shoulder-wrist line by more than this in one 60 Hz frame.</summary>
        public const float ElbowFlipDegrees = 25f;

        /// <summary>A hand or the weapon leaves its path by more than this in one 60 Hz frame (recoil and strikes excluded).</summary>
        public const float SnapMm = 30f;

        public const float SnapDegrees = 15f;
    }
}
