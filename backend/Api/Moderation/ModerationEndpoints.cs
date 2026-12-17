using Game.Api.GameServers;
using Game.Api.Http;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Game.Api.Moderation;

/// <summary>What a game server asks about its players, and what an admin in its world does to them (ADR 019).</summary>
internal static class ModerationEndpoints
{
    /// <param name="servers">Routes behind <see cref="Auth.GameServerTokenFilter"/>.</param>
    public static void MapModerationEndpoints(this RouteGroupBuilder servers)
    {
        servers.MapGet(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.GameServerPlayers), PlayersAsync).WithName("RunPlayers");
        servers.MapPost(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.GameServerModeration), ModerateAsync)
            .WithName("Moderation").WithMetadata(new RequestSizeLimitAttribute(JsonBody.SmallBytes));
    }

    private static async Task<IResult> PlayersAsync(string id, StandingService standing, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var runId))
        {
            return GameServerEndpoints.UnknownRun();
        }

        return await standing.OfRunAsync(runId, cancellationToken) switch
        {
            { Players: { } players } => TypedResults.Json(new RunPlayersResponse { players = players }),
            { Code: null } => GameServerEndpoints.UnknownRun(),
            _ => RunEnded(),
        };
    }

    private static async Task<IResult> ModerateAsync(
        string id, HttpContext http, ModerationService moderation, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var runId))
        {
            return GameServerEndpoints.UnknownRun();
        }

        var (request, problem) = await JsonBody.ReadAsync<ModerationRequest>(http.Request, cancellationToken);
        if (request is null)
        {
            return ApiErrors.Invalid(problem!);
        }

        var reason = request.reason ?? "";
        if (!Guid.TryParse(request.actorAccountId, out var actor) || !Guid.TryParse(request.targetAccountId, out var target)
            || request.action is not (ModerationActions.Mute or ModerationActions.Ban)
            || request.minutes is < 0 or > ModerationService.MaxMinutes
            || reason.Length > GameServerRules.MaxReasonLength || reason.Any(char.IsControl))
        {
            return ApiErrors.Invalid("actorAccountId, targetAccountId, action, minutes or reason is missing or not allowed.");
        }

        var result = await moderation.ApplyAsync(
            runId, actor, target, request.action == ModerationActions.Ban, request.minutes, reason, cancellationToken);
        return result switch
        {
            { Answer: { } answer } => TypedResults.Json(answer),
            { Code: null } => GameServerEndpoints.UnknownRun(),
            { Code: ApiErrorCodes.RunEnded } => RunEnded(),
            _ => ApiErrors.Social(result.Code),
        };
    }

    private static JsonHttpResult<ApiErrorResponse> RunEnded() => ApiErrors.Conflict(ApiErrorCodes.RunEnded, "This run has ended.");
}
