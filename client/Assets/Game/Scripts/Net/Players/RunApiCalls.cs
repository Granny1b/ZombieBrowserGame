using System;
using Game.Contracts.Api;
using Game.Contracts.Content;
using Game.Contracts.GameServer;

namespace Game.Net
{
    /// <summary>One answer of the API to a game server.</summary>
    public readonly struct RunAnswer<T>
        where T : class
    {
        /// <summary>The HTTP status; 0 = no answer. What was asked for may have happened all the same.</summary>
        public readonly int Status;

        /// <summary>The answer of a 2xx, or null.</summary>
        public readonly T Value;

        /// <summary>Why not, for programs: one of <see cref="Game.Contracts.Common.ApiErrorCodes"/>; empty when there is none.</summary>
        public readonly string Code;

        /// <summary>Why not, in the API's own words; may be empty. For an admin, never for the other players.</summary>
        public readonly string Text;

        public RunAnswer(int status, T value, string code = "", string text = "")
        {
            Status = status;
            Value = value;
            Code = code ?? string.Empty;
            Text = text ?? string.Empty;
        }

        public bool Ok => Value != null;

        /// <summary>The API does not know this route: it is older than this server. Its own 404 always says something.</summary>
        public bool IsTooOld => Status == 404 && Code.Length == 0 && Text.Length == 0;
    }

    /// <summary>
    /// What an admin in the game does through the API (ADR 045). The API checks the admin once more: he has to be in the world of
    /// this run. Every call answers as <see cref="IRunApi"/> says.
    /// </summary>
    public static class RunApiCalls
    {
        /// <summary>
        /// Publishes the whole catalog. 201 = a new version, 200 = the latest one is just like it, so sending the same again after
        /// no answer is safe. 409 <c>content_outdated</c> = somebody else was quicker than
        /// <see cref="PublishContentRequest.baseVersionId"/>.
        /// </summary>
        public static void PublishWeapons(this IRunApi api, Guid admin, PublishContentRequest content, Action<RunAnswer<PublishContentResponse>> answer) =>
            api.Ask(ApiRoutes.GameServerContentWeapons, new RunPublishRequest { actorAccountId = admin.ToString(), content = content }, answer);

        /// <summary>The bans and mutes that still last, also of players who were never here.</summary>
        public static void GetBans(this IRunApi api, Guid admin, Action<RunAnswer<BanListResponse>> answer) =>
            api.Ask(ApiRoutes.GameServerBans, new BanListRequest { actorAccountId = admin.ToString() }, answer);

        /// <summary>Every published version without its numbers, the newest first (<see cref="LatestId"/>).</summary>
        public static void GetVersions(this IRunApi api, Action<RunAnswer<ContentVersionListResponse>> answer) =>
            api.Ask(ApiRoutes.ContentVersions, null, answer);

        /// <summary>One published version with its numbers.</summary>
        public static void GetVersion(this IRunApi api, long version, Action<RunAnswer<ContentSnapshotResponse>> answer) =>
            api.Ask(ApiRoutes.ContentVersionWeaponsFor(version), null, answer);

        /// <summary>The newest version of the list; 0 = nothing is published, as <c>RunningWeapons.Version</c> says it.</summary>
        public static long LatestId(this ContentVersionListResponse list)
        {
            var latest = 0L;
            foreach (var version in list.versions ?? Array.Empty<ContentVersionDto>())
            {
                latest = Math.Max(latest, version.id);
            }

            return latest;
        }
    }
}
