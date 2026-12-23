namespace Game.Contracts.Api
{
    // The developer dashboard (ADR 022). Only the API and the dashboard page use these: the game never calls them. They sit
    // under AdminPrefix, so the public HTTPS site answers 404 for all of them; they are reached through the :8000 site and
    // the SSH tunnel. The answers are the API's own types (backend/Api/Ops/OpsDtos.cs), not contracts.
    public static partial class ApiRoutes
    {
        /// <summary>The dashboard page and its two files. GET, no token (they hold no data), never through the public site.</summary>
        public const string Ops = AdminPrefix + "/ops";

        /// <summary>Common prefix of the dashboard's data. GET only. <c>Authorization: Bearer</c> with the dashboard key (OPS_TOKEN).</summary>
        public const string OpsData = Ops + "/data";

        /// <summary>GET. Alerts, open runs, counts, refusals of the last day and table sizes.</summary>
        public const string OpsOverview = OpsData + "/overview";

        /// <summary>GET. The server's own facts (disk, containers, backups, releases, game-server stats) and every alert.</summary>
        public const string OpsHost = OpsData + "/host";

        /// <summary>GET. Runs, newest first. Query <c>before</c> and <c>beforeId</c> = the start time and id of the last run of the page before.</summary>
        public const string OpsRuns = OpsData + "/runs";

        /// <summary>GET. One run: who was in it, its refusals and what lies in its world.</summary>
        public const string OpsRun = OpsRuns + "/{id:guid}";

        /// <summary>GET. Refused journal batches, newest first. Query <c>beforeId</c>.</summary>
        public const string OpsRefusals = OpsData + "/refusals";

        /// <summary>GET. One refused batch with its request.</summary>
        public const string OpsRefusal = OpsRefusals + "/{id:long}";

        /// <summary>GET. Accounts by account name, character name or id. Query <c>q</c>.</summary>
        public const string OpsPlayers = OpsData + "/players";

        /// <summary>GET. One account: characters, stash, sessions, party, friends and moderation.</summary>
        public const string OpsAccount = OpsData + "/accounts/{id:guid}";

        /// <summary>GET. What one owner has. Query <c>owner</c> = character, stash or world, and <c>id</c>.</summary>
        public const string OpsItems = OpsData + "/items";

        /// <summary>GET. One item and every change of it (item_audit).</summary>
        public const string OpsItem = OpsItems + "/{id:guid}";

        /// <summary>GET. Roles, bans and mutes, newest first. Query <c>beforeId</c>.</summary>
        public const string OpsModeration = OpsData + "/moderation";

        /// <summary>GET. Bug reports, newest first (ADR 041). Query <c>before</c> and <c>beforeId</c>.</summary>
        public const string OpsReports = OpsData + "/reports";

        /// <summary>GET. One bug report with its log.</summary>
        public const string OpsReport = OpsReports + "/{id:guid}";

        /// <summary>GET. The picture of a bug report (JPG).</summary>
        public const string OpsReportPicture = OpsReport + "/picture";
    }
}
