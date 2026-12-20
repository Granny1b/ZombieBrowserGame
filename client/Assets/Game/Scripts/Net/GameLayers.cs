namespace Game.Net
{
    /// <summary>
    /// The physics layers our code relies on. They are user layers in <c>ProjectSettings/TagManager.asset</c>
    /// (committed, so every build has them), and the collision matrix in <c>ProjectSettings/DynamicsManager.asset</c>
    /// turns hard Player x Player (ADR 004) and Player x Glass (ADR 024) collision off. <c>LayerSetupTests</c> checks both.
    /// </summary>
    public static class GameLayers
    {
        public const int Default = 0;

        /// <summary>Static level geometry: ground, walls, cover. Camera, stand-up and vault probes only see this.</summary>
        public const int Level = 6;

        /// <summary>Player roots (their CharacterController). Players do not collide with each other (ADR 004).</summary>
        public const int Player = 7;

        /// <summary>Reserved for zombies (Phase 6); the server-owned load dummies use it now.</summary>
        public const int Zombie = 8;

        /// <summary>
        /// Breakable window panes (ADR 024 W1). Not in <see cref="LevelMask"/>, and Player x Glass collision is off: nothing
        /// that moves ever touches a pane, whole or broken, so a break never changes a prediction. Shots pass through it too;
        /// only the checks of <see cref="SightMask"/> are stopped by whole glass.
        /// </summary>
        public const int Glass = 9;

        public const string LevelName = "Level";
        public const string PlayerName = "Player";
        public const string ZombieName = "Zombie";
        public const string GlassName = "Glass";

        /// <summary>
        /// What level probes (camera collision, later stand-up, vault and shot occlusion) hit: the Level layer, plus
        /// Default during the transition, so level objects not yet moved to Level still count. Never players or zombies.
        /// </summary>
        public const int LevelMask = (1 << Level) | (1 << Default);

        public const int GlassMask = 1 << Glass;

        /// <summary>
        /// What whole glass blocks as well as the level (ADR 024 W6): zombie sight and blows, loot reach, drop scatter, mission
        /// sight, party and admin placement. Never movement, the camera or shots.
        /// </summary>
        public const int SightMask = LevelMask | GlassMask;

        public const int PlayerMask = 1 << Player;
        public const int ZombieMask = 1 << Zombie;
    }
}
