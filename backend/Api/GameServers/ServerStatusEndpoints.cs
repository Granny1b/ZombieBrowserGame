using Game.Api.Data;
using Game.Api.Http;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Game.Api.GameServers;

/// <summary>The numbers a game server reports about itself (ADR 036), kept in memory for the dashboard.</summary>
internal static class ServerStatusEndpoints
{
    public static IServiceCollection AddServerStatus(this IServiceCollection services)
    {
        services.AddOptions<ServerListOptions>().Configure<IConfiguration>((options, all) =>
            options.Read(all.GetSection(ServerListOptions.SectionName)));
        services.AddSingleton<ServerListCache>();
        return services.AddSingleton<ServerStatusStore>();
    }

    /// <param name="servers">Routes behind <see cref="Auth.GameServerTokenFilter"/>.</param>
    public static void MapServerStatusEndpoints(this RouteGroupBuilder servers) =>
        servers.MapPost(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.GameServerStatus), StoreAsync)
            .WithName("ServerStatus").WithMetadata(new RequestSizeLimitAttribute(JsonBody.SmallBytes));

    private static async Task<IResult> StoreAsync(
        string id, HttpContext http, AppDbContext db, ServerStatusStore store, CancellationToken ct)
    {
        if (!Guid.TryParse(id, out var runId))
        {
            return GameServerEndpoints.UnknownRun();
        }

        var (status, problem) = await JsonBody.ReadAsync<ServerStatusRequest>(http.Request, ct);
        if (status is null)
        {
            return ApiErrors.Invalid(problem!);
        }

        if (!ServerStatusStore.IsSane(status))
        {
            return ApiErrors.Invalid("A number is negative, not a number or far too large.");
        }

        var run = await db.GameServerRuns.AsNoTracking()
            .Where(r => r.Id == runId)
            .Select(r => new { r.ServerId, Ended = r.EndedAt != null })
            .SingleOrDefaultAsync(ct);
        if (run is null)
        {
            return GameServerEndpoints.UnknownRun();
        }

        if (run.Ended)
        {
            return ApiErrors.Conflict(ApiErrorCodes.RunEnded, "This run has ended.");
        }

        store.Add(run.ServerId, status);
        return TypedResults.NoContent();
    }
}
