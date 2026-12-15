using System.Text.Json;
using Game.Api.Auth;
using Game.Contracts.Api;
using Game.Contracts.Content;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Game.Api.Content;

/// <summary>
/// Versioned weapon content (ADR 005 W15).
/// <list type="bullet">
/// <item><c>GET /api/content/versions</c>: every version, newest first. Anonymous, like the two below.</item>
/// <item><c>GET /api/content/versions/latest</c>: the newest snapshot, 404 before the first publish.</item>
/// <item><c>GET /api/content/versions/{id}/weapons</c>: one version's snapshot, 404 when it does not exist (or has no stored content).</item>
/// <item><c>POST /api/admin/content/weapons</c>: publish; admin token (<see cref="AdminTokenFilter"/>), and not
/// reachable through the public HTTPS site.</item>
/// </list>
/// Errors carry a <see cref="ContentErrorResponse"/> (except the framework's 400 for an id that is not a number).
/// </summary>
public static partial class ContentEndpoints
{
    /// <summary>Largest publish body. The starter catalog is about 20 KB.</summary>
    public const int MaxPublishBytes = 4 * 1024 * 1024;

    /// <summary>Maps the endpoints on the /api route group.</summary>
    public static RouteGroupBuilder MapContentEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.ContentVersions), ListVersionsAsync)
            .WithName("ContentVersions");
        api.MapGet(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.ContentVersionsLatest), GetLatestAsync)
            .WithName("ContentVersionLatest");
        api.MapGet(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.ContentVersionWeapons), GetVersionAsync)
            .WithName("ContentVersionWeapons");

        // Every admin endpoint goes on this group, so none can be mapped without the token check.
        var admin = api.MapGroup("").AddEndpointFilter<RouteGroupBuilder, AdminTokenFilter>();
        admin.MapPost(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.AdminContentWeapons), PublishWeaponsAsync)
            .WithName("PublishWeapons")
            .WithMetadata(new RequestSizeLimitAttribute(MaxPublishBytes));

        return api;
    }

    private static async Task<JsonHttpResult<ContentVersionListResponse>> ListVersionsAsync(
        ContentService content, CancellationToken cancellationToken) =>
        TypedResults.Json(new ContentVersionListResponse { versions = await content.ListVersionsAsync(cancellationToken) });

    private static async Task<IResult> GetLatestAsync(ContentService content, CancellationToken cancellationToken) =>
        await content.GetLatestSnapshotAsync(cancellationToken) is { } snapshot
            ? TypedResults.Json(snapshot)
            : Error(StatusCodes.Status404NotFound, "There is no published content yet.");

    private static async Task<IResult> GetVersionAsync(long id, ContentService content, CancellationToken cancellationToken) =>
        await content.GetSnapshotAsync(id, cancellationToken) is { } snapshot
            ? TypedResults.Json(snapshot)
            : Error(StatusCodes.Status404NotFound, $"Content version {id} does not exist or has no stored content.");

    /// <summary>Reads the body itself instead of binding it, so the token is checked first (see <see cref="AdminTokenFilter"/>).</summary>
    private static async Task<IResult> PublishWeaponsAsync(
        HttpRequest http, ContentService content, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        if (!http.HasJsonContentType())
        {
            return Error(StatusCodes.Status415UnsupportedMediaType, "The body must be application/json.");
        }

        PublishContentRequest? request;
        try
        {
            request = await http.ReadFromJsonAsync<PublishContentRequest>(ContentJson.Publish, cancellationToken);
        }
        catch (JsonException ex)
        {
            return Error(StatusCodes.Status400BadRequest, "The body is not a valid publish request.", [ex.Message]);
        }
        catch (BadHttpRequestException ex)
        {
            return Error(ex.StatusCode, ex.Message); // 413: larger than MaxPublishBytes
        }

        if (request is null)
        {
            return Error(StatusCodes.Status400BadRequest, "The body is empty.");
        }

        var problems = WeaponContentValidator.Validate(request);
        if (problems.Length > 0)
        {
            return Error(StatusCodes.Status400BadRequest, "The content is not valid; nothing was published.", problems);
        }

        var result = await content.PublishAsync(request, cancellationToken);
        var logger = loggerFactory.CreateLogger(typeof(ContentEndpoints).FullName!);
        switch (result.Outcome)
        {
            case PublishOutcome.Created:
                LogPublished(logger, result.Latest!.id, result.Latest.contentHash, request.weapons.Length, request.ammo?.Length ?? 0);
                return TypedResults.Created(
                    ApiRoutes.ContentVersionWeaponsFor(result.Latest.id),
                    new PublishContentResponse { version = result.Latest });

            case PublishOutcome.AlreadyLatest:
                LogAlreadyPublished(logger, result.Latest!.id, result.Latest.contentHash);
                return TypedResults.Json(new PublishContentResponse { version = result.Latest });

            default:
                var latestId = result.Latest?.id ?? 0;
                LogStaleBase(logger, request.baseVersionId, latestId);
                return Error(
                    StatusCodes.Status409Conflict,
                    $"The publish is based on version {request.baseVersionId}, but the latest version is {latestId}; nothing was published.",
                    latestVersionId: latestId);
        }
    }

    private static JsonHttpResult<ContentErrorResponse> Error(
        int statusCode, string error, string[]? problems = null, long latestVersionId = 0) =>
        TypedResults.Json(
            new ContentErrorResponse { error = error, problems = problems ?? [], latestVersionId = latestVersionId },
            statusCode: statusCode);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Published content version {Id} (hash {Hash}, {Weapons} weapons, {Ammo} ammo)")]
    private static partial void LogPublished(ILogger logger, long id, string hash, int weapons, int ammo);

    [LoggerMessage(Level = LogLevel.Information, Message = "Publish ignored: version {Id} (hash {Hash}) already has this content")]
    private static partial void LogAlreadyPublished(ILogger logger, long id, string hash);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Publish refused: based on version {BaseId}, the latest is {LatestId}")]
    private static partial void LogStaleBase(ILogger logger, long baseId, long latestId);
}
