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

        /// <summary>
        /// GET. Published content versions, newest first. Returns <see cref="Content.ContentVersionListResponse"/>.
        /// Implemented with the Weapon Creator's publish (ADR 005 W15, round 3).
        /// </summary>
        public const string ContentVersions = Prefix + "/content/versions";

        /// <summary>GET. The newest version's catalog. Returns <see cref="Content.ContentSnapshotResponse"/>.</summary>
        public const string ContentVersionsLatest = ContentVersions + "/latest";

        /// <summary>
        /// GET. One version's catalog; replace <c>{id}</c> with the version id (<see cref="ContentVersionWeaponsFor"/>).
        /// Returns <see cref="Content.ContentSnapshotResponse"/>.
        /// </summary>
        public const string ContentVersionWeapons = ContentVersions + "/{id}/weapons";

        /// <summary>Common prefix of the admin routes (admin role required).</summary>
        public const string AdminPrefix = Prefix + "/admin";

        /// <summary>
        /// POST. Publishes the whole weapon catalog as a new content version. Admin only. Body
        /// <see cref="Content.PublishContentRequest"/>, returns <see cref="Content.PublishContentResponse"/>.
        /// </summary>
        public const string AdminContentWeapons = AdminPrefix + "/content/weapons";

        /// <summary><see cref="ContentVersionWeapons"/> for version <paramref name="id"/>.</summary>
        public static string ContentVersionWeaponsFor(long id) =>
            ContentVersions + "/" + id.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/weapons";
    }
}
