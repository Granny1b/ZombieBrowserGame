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

        /// <summary>How often the server sends state snapshots to each client.</summary>
        public const int SnapshotSendRate = 20;

        /// <summary>How often a client sends its input to the server.</summary>
        public const int ClientInputSendRate = 30;

        /// <summary>Remote entities are rendered this far in the past so there are always two snapshots to blend.</summary>
        public const float InterpolationDelaySeconds = 0.1f;

        /// <summary>Upper bound for rewinding hitboxes during server-side hit validation; older shots are rejected.</summary>
        public const float MaxLagCompensationSeconds = 0.25f;

        public const float ServerTickInterval = 1f / ServerTickRate;
        public const float SnapshotSendInterval = 1f / SnapshotSendRate;
        public const float ClientInputSendInterval = 1f / ClientInputSendRate;
    }
}
