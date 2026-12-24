using Game.Api.Data;
using Game.Api.Http;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Game.Api.GameServers;

/// <summary>What our game servers call, with the service token: start a run, let a character in, store the journal (ADR 010).</summary>
internal static class GameServerEndpoints
{
    /// <summary>Largest journal body: the most entries allowed, at about 1 KB each, with room to spare.</summary>
    public const int MaxJournalBytes = 4 * 1024 * 1024;

    /// <param name="servers">Routes behind <see cref="Auth.GameServerTokenFilter"/>.</param>
    public static void MapGameServerEndpoints(this RouteGroupBuilder servers)
    {
        servers.MapPost(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.GameServerRuns), StartRunAsync)
            .WithName("StartRun").WithMetadata(new RequestSizeLimitAttribute(JsonBody.SmallBytes));
        servers.MapPost(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.GameServerJoins), RedeemAsync)
            .WithName("RedeemTicket").WithMetadata(new RequestSizeLimitAttribute(JsonBody.SmallBytes));
        servers.MapPost(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.GameServerJournal), StoreJournalAsync)
            .WithName("StoreJournal").WithMetadata(new RequestSizeLimitAttribute(MaxJournalBytes));
    }

    public static bool IsServerId(string? id) =>
        id is { Length: > 0 and <= GameServer.IdMaxLength }
        && id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_');

    private static async Task<IResult> StartRunAsync(HttpContext http, RunService runs, CancellationToken cancellationToken)
    {
        var (request, problem) = await JsonBody.ReadAsync<StartRunRequest>(http.Request, cancellationToken);
        if (request is null)
        {
            return ApiErrors.Invalid(problem!);
        }

        var build = request.build ?? "";
        if (!IsServerId(request.serverId) || !IsText(request.mapId, Character.MapIdMaxLength)
            || (build.Length > 0 && !IsText(build, GameServerRun.BuildMaxLength)) || request.contentVersion < 0)
        {
            return ApiErrors.Invalid("serverId, mapId, build or contentVersion is missing or not allowed.");
        }

        var runId = await runs.StartAsync(request.serverId, request.mapId, build, request.contentVersion, cancellationToken);
        return TypedResults.Json(
            new StartRunResponse { runId = runId.ToString(), reasons = RunService.ExtraReasons, kinds = JournalService.ExtraKinds },
            statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> RedeemAsync(string id, HttpContext http, JoinService joins, CancellationToken cancellationToken)
    {
        // Not "Guid id": the route would answer a malformed one itself, with an empty 400.
        if (!Guid.TryParse(id, out var runId))
        {
            return UnknownRun();
        }

        var (request, problem) = await JsonBody.ReadAsync<RedeemTicketRequest>(http.Request, cancellationToken);
        if (request is null)
        {
            return ApiErrors.Invalid(problem!);
        }

        if (string.IsNullOrEmpty(request.ticket) || !Guid.TryParse(request.requestId, out var requestId)
            || requestId == Guid.Empty || request.journalSeq < 0)
        {
            return ApiErrors.Invalid("ticket, requestId or journalSeq is missing or wrong.");
        }

        var result = await joins.RedeemAsync(runId, request.ticket, requestId, request.journalSeq, cancellationToken);
        return result switch
        {
            { Answer: { } answer } => TypedResults.Json(answer),
            { Code: null } => UnknownRun(),
            { Code: ApiErrorCodes.Banned } => ApiErrors.Banned(),
            { Code: ApiErrorCodes.InWorld } => ApiErrors.InWorld(),
            { Code: ApiErrorCodes.RunEnded } => ApiErrors.Conflict(result.Code, "This run has ended."),
            { Code: ApiErrorCodes.JournalBehind } => ApiErrors.Conflict(result.Code, "Send the journal first, then ask again."),
            _ => ApiErrors.Conflict(result.Code, "The ticket is unknown, expired, used, or for another server."),
        };
    }

    private static async Task<IResult> StoreJournalAsync(
        string id, HttpContext http, JournalService journal, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var runId))
        {
            return UnknownRun();
        }

        var (request, problem) = await JsonBody.ReadAsync<JournalRequest>(http.Request, cancellationToken, JsonBody.Strict);
        if (request is null || request.entries?.Length > GameServerRules.MaxJournalEntries)
        {
            return TypedResults.Json(
                new JournalResponse
                {
                    code = ApiErrorCodes.JournalInvalid,
                    error = problem ?? $"At most {GameServerRules.MaxJournalEntries} entries per batch.",
                    reasons = RunService.ExtraReasons,
                    kinds = JournalService.ExtraKinds,
                },
                statusCode: StatusCodes.Status400BadRequest);
        }

        return await journal.StoreAsync(runId, request, cancellationToken) is { } answer
            ? TypedResults.Json(answer, statusCode: answer.code.Length == 0 ? StatusCodes.Status200OK : StatusCodes.Status409Conflict)
            : UnknownRun();
    }

    public static JsonHttpResult<ApiErrorResponse> UnknownRun() =>
        ApiErrors.Result(StatusCodes.Status404NotFound, ApiErrorCodes.RunEnded, "There is no such run.");

    /// <summary>Printable text without surprises, for ids and logs.</summary>
    private static bool IsText(string? text, int maxLength) =>
        !string.IsNullOrEmpty(text) && text.Length <= maxLength && text.All(c => c is > ' ' and < '\u007f');
}
