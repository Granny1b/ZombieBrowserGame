using Game.Api.GameServers;
using Game.Api.Http;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.Content;
using Game.Contracts.GameServer;
using Microsoft.AspNetCore.Mvc;

namespace Game.Api.Content;

/// <summary>
/// Weapons that an admin publishes from inside the game (ADR 045). Not the route of the Weapon Creator: a game server never
/// needs its token. Errors are <see cref="ApiErrorResponse"/>, because a game server reads only their code.
/// </summary>
internal static partial class RunContentEndpoints
{
    /// <summary>What everybody reads as the publisher. Never a name: that would tell who the admin is.</summary>
    public const string PublishedBy = "in the game";

    /// <summary>So many problems are told; all of them are in the log.</summary>
    private const int ToldProblems = 3;

    /// <param name="servers">Routes behind <see cref="Auth.GameServerTokenFilter"/>.</param>
    public static void MapRunContentEndpoints(this RouteGroupBuilder servers) =>
        servers.MapPost(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.GameServerContentWeapons), PublishAsync)
            .WithName("PublishWeaponsInGame").WithMetadata(new RequestSizeLimitAttribute(ContentEndpoints.MaxPublishBytes));

    private static async Task<IResult> PublishAsync(
        string id, HttpContext http, ContentService content, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var runId))
        {
            return GameServerEndpoints.UnknownRun();
        }

        // An unknown field is an error, as in every publish: see ContentJson.Publish.
        var (request, problem) = await JsonBody.ReadAsync<RunPublishRequest>(http.Request, cancellationToken, JsonBody.Strict);
        if (request is null)
        {
            return ApiErrors.Invalid(problem!);
        }

        if (!Guid.TryParse(request.actorAccountId, out var actor) || request.content is not { } weapons)
        {
            return ApiErrors.Invalid("actorAccountId or content is missing or wrong.");
        }

        weapons.publishedBy = PublishedBy;
        weapons.notes = "";
        var logger = loggerFactory.CreateLogger(typeof(RunContentEndpoints).FullName!);
        var problems = WeaponContentValidator.Validate(weapons);
        if (problems.Length > 0)
        {
            LogInvalid(logger, actor, string.Join(" | ", problems));
            var more = problems.Length > ToldProblems ? $" ... and {problems.Length - ToldProblems} more." : "";
            return ApiErrors.Invalid($"Nothing was published. {string.Join(' ', problems.Take(ToldProblems))}{more}");
        }

        var (result, code) = await content.PublishFromRunAsync(runId, actor, weapons, cancellationToken);
        switch (result, code)
        {
            case ({ Outcome: PublishOutcome.Created, Latest: { } version }, _):
                LogPublished(logger, actor, version.id, version.contentHash);
                return TypedResults.Created(ApiRoutes.ContentVersionWeaponsFor(version.id), new PublishContentResponse { version = version });
            case ({ Outcome: PublishOutcome.AlreadyLatest, Latest: { } version }, _):
                return TypedResults.Json(new PublishContentResponse { version = version });
            case ({ } stale, _):
                return ApiErrors.Conflict(ApiErrorCodes.ContentOutdated,
                    $"Made from version {weapons.baseVersionId}, but the latest version is {stale.Latest?.id ?? 0}; nothing was published.");
            case (null, null):
                return GameServerEndpoints.UnknownRun();
            case (null, ApiErrorCodes.RunEnded):
                return ApiErrors.RunEnded();
            default:
                return ApiErrors.Social(code);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {Actor} published content version {Id} (hash {Hash}) in the game")]
    private static partial void LogPublished(ILogger logger, Guid actor, long id, string hash);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Weapons from the game were refused (account {Actor}): {Problems}")]
    private static partial void LogInvalid(ILogger logger, Guid actor, string problems);
}
