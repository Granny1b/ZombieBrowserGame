namespace Game.Contracts.Api
{
    /// <summary>
    /// HTTP routes of the backend API, shared so the API maps exactly the paths the client calls.
    /// Paths are absolute from the API origin (the reverse proxy forwards /api/* to the API).
    /// Clients combine them with the base URL from their EnvironmentConfig, never a hard-coded host.
    /// </summary>
    public static class ApiRoutes
    {
        /// <summary>Common prefix of every API route.</summary>
        public const string Prefix = "/api";

        /// <summary>GET. Liveness + database reachability. Anonymous. Returns <see cref="Health.HealthResponse"/>.</summary>
        public const string Health = Prefix + "/health";

        /// <summary>
        /// GET. Liveness only: plain-text "ok", never touches the database. Anonymous. Used by container
        /// healthchecks (infra/docker-compose.yml repeats this literal path; keep them in sync).
        /// </summary>
        public const string HealthLive = Health + "/live";
    }
}
