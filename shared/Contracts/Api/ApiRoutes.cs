namespace Game.Contracts.Api
{
    /// <summary>
    /// HTTP routes of the backend API, shared so the API maps exactly the paths the client calls.
    /// Paths are absolute from the API origin (the reverse proxy forwards /api/* to the API).
    /// Clients combine them with the base URL from their EnvironmentConfig, never a hard-coded host.
    /// </summary>
    public static partial class ApiRoutes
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

        /// <summary>
        /// Common prefix of the admin routes. Each group has its own static token (content publishing: CONTENT_ADMIN_TOKEN; the
        /// developer dashboard: OPS_TOKEN), not the admin role; the public HTTPS site answers 404 for all of them.
        /// </summary>
        public const string AdminPrefix = Prefix + "/admin";

        /// <summary>
        /// POST. Publishes the whole weapon catalog as a new content version. Content admin token. Body
        /// <see cref="Content.PublishContentRequest"/>, returns <see cref="Content.PublishContentResponse"/>.
        /// </summary>
        public const string AdminContentWeapons = AdminPrefix + "/content/weapons";

        // ---- Accounts (ADR 010 P2). Errors carry a Common.ApiErrorResponse, here and below.

        /// <summary>POST. Makes an account and logs in. Anonymous. <see cref="Accounts.CredentialsRequest"/>, <see cref="Accounts.AuthResponse"/> (201).</summary>
        public const string Accounts = Prefix + "/accounts";

        /// <summary>POST. Logs in. Anonymous. <see cref="Accounts.CredentialsRequest"/>, <see cref="Accounts.AuthResponse"/>.</summary>
        public const string AuthLogin = Prefix + "/auth/login";

        /// <summary>POST. New tokens for a refresh token. Anonymous. <see cref="Accounts.RefreshRequest"/>, <see cref="Accounts.AuthResponse"/>.</summary>
        public const string AuthRefresh = Prefix + "/auth/refresh";

        /// <summary>POST. Ends this login. Player token. No body, 204.</summary>
        public const string AuthLogout = Prefix + "/auth/logout";

        // ---- Characters and stash (ADR 010 P5, P8). Player token.

        /// <summary>GET the account's characters, POST <see cref="Characters.CreateCharacterRequest"/>. Both <see cref="Characters.CharacterListResponse"/>.</summary>
        public const string Characters = Prefix + "/characters";

        /// <summary>GET. One character with its items (<see cref="Characters.CharacterDetailsResponse"/>); replace <c>{id}</c>.</summary>
        public const string Character = Characters + "/{id}";

        /// <summary>POST. Remembers this character as the selected one. No body, <see cref="Characters.CharacterListResponse"/>.</summary>
        public const string CharacterSelect = Character + "/select";

        /// <summary>POST. A ticket to enter a game server. <see cref="Characters.JoinTicketRequest"/>, <see cref="Characters.JoinTicketResponse"/>.</summary>
        public const string CharacterJoin = Character + "/join";

        /// <summary>GET. The account's stash (<see cref="Stash.StashResponse"/>).</summary>
        public const string Stash = Prefix + "/stash";

        /// <summary>POST. Character to stash. <see cref="Stash.StashMoveRequest"/>, <see cref="Stash.StashMoveResponse"/>.</summary>
        public const string StashDeposit = Stash + "/deposit";

        /// <summary>POST. Stash to character. <see cref="Stash.StashMoveRequest"/>, <see cref="Stash.StashMoveResponse"/>.</summary>
        public const string StashWithdraw = Stash + "/withdraw";

        // ---- Game servers (ADR 010 P4-P6). Service token; not reachable through the public site.

        /// <summary>Common prefix of the game-server routes (infra/proxy/Caddyfile hides it on the public site).</summary>
        public const string GameServerPrefix = Prefix + "/gameserver";

        /// <summary>POST. A game server starts. <see cref="GameServer.StartRunRequest"/>, <see cref="GameServer.StartRunResponse"/> (201).</summary>
        public const string GameServerRuns = GameServerPrefix + "/runs";

        /// <summary>POST. Redeems a join ticket and loads the character. <see cref="GameServer.RedeemTicketRequest"/>, <see cref="GameServer.RedeemTicketResponse"/>.</summary>
        public const string GameServerJoins = GameServerRuns + "/{id}/joins";

        /// <summary>POST. Saves everything that happened, in order. <see cref="GameServer.JournalRequest"/>, <see cref="GameServer.JournalResponse"/>.</summary>
        public const string GameServerJournal = GameServerRuns + "/{id}/journal";

        /// <summary>POST. How the server is doing, every 15 s (ADR 036). <see cref="GameServer.ServerStatusRequest"/>, 204.</summary>
        public const string GameServerStatus = GameServerRuns + "/{id}/status";

        /// <summary>
        /// POST. Publishes the weapons for an admin who plays in this run (ADR 045). <see cref="GameServer.RunPublishRequest"/>,
        /// <see cref="Content.PublishContentResponse"/>: 201 a new version, 200 the latest version has this content already.
        /// Errors carry a <see cref="Common.ApiErrorResponse"/>. An older API answers 404 without a code.
        /// </summary>
        public const string GameServerContentWeapons = GameServerRuns + "/{id}/content/weapons";

        /// <summary>GET. The game servers one can join. Player token. <see cref="Servers.ServerListResponse"/>. An older API answers 404.</summary>
        public const string Servers = Prefix + "/servers";

        /// <summary>POST. A player's bug report (ADR 041). Player token. <see cref="Reports.ReportRequest"/>, <see cref="Reports.ReportResponse"/> (201).</summary>
        public const string Reports = Prefix + "/reports";

        /// <summary>A route with <c>{id}</c> filled in.</summary>
        public static string WithId(string route, string id) => route.Replace("{id}", id);

        /// <summary><see cref="ContentVersionWeapons"/> for version <paramref name="id"/>.</summary>
        public static string ContentVersionWeaponsFor(long id) =>
            ContentVersions + "/" + id.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/weapons";
    }
}
