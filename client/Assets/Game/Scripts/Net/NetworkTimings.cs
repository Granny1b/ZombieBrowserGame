namespace Game.Net
{
    /// <summary>
    /// Network timing targets from the roadmap (docs/roadmap.md §3, "Network targets").
    /// One place for the netcode adapter, the bot load-test clients and the net debug overlay to read them,
    /// independent of which netcode library the Phase 0 spike picks.
    /// </summary>
    public static class NetworkTimings
    {
        /// <summary>Authoritative server simulation rate.</summary>
        public const int ServerTickRate = 30;

        /// <summary>
        /// The interpolation delay (0.1 s) in server ticks: remote players are drawn this many ticks behind the
        /// newest server state the client received (<see cref="RemoteViewClock"/>). The client reports the exact view
        /// time it drew with every shot, so this only sets how much jitter the buffer absorbs, not hit accuracy.
        /// </summary>
        public const int InterpolationDelayTicks = 3;

        /// <summary>
        /// The longest round trip lag compensation covers. A shot is rewound to the view time its client drew, which
        /// may be at most the shooter's own measured round trip (capped at this) plus
        /// <see cref="InterpolationDelayTicks"/> and a few ticks of alignment old; older shots are rejected
        /// (Game.Net.Server.HitValidationService.MaxAgeTicks; hard limit MaxRewindTicks = 14 ticks).
        /// </summary>
        public const float MaxLagCompensationSeconds = 0.25f;

        public const float ServerTickInterval = 1f / ServerTickRate;
    }
}
