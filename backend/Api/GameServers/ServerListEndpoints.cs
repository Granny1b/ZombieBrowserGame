using Game.Api.Data;
using Game.Contracts.Api;
using Game.Contracts.Servers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Game.Api.GameServers;

/// <summary>The list of game servers for logged-in players (ADR 036). Never an address and never a player's name.</summary>
internal static class ServerListEndpoints
{
    /// <param name="player">Routes behind <see cref="Auth.PlayerFilter"/>.</param>
    public static void MapServerListEndpoints(this RouteGroupBuilder player) =>
        player.MapGet(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.Servers),
                async (ServerListCache list, AppDbContext db, RunService runs, CancellationToken ct) =>
                    TypedResults.Json(await list.GetAsync(db, runs, ct)))
            .WithName("Servers");
}

/// <summary>The list, read again at most every three seconds however many menus ask. Singleton.</summary>
internal sealed class ServerListCache(TimeProvider time, IOptionsMonitor<ServerListOptions> options) : IDisposable
{
    public static readonly TimeSpan KeptFor = TimeSpan.FromSeconds(3);

    private readonly SemaphoreSlim _reading = new(1);
    private volatile Kept? _kept;

    private sealed record Kept(ServerListResponse List, DateTimeOffset At);

    public void Dispose() => _reading.Dispose();

    public async Task<ServerListResponse> GetAsync(AppDbContext db, RunService runs, CancellationToken ct)
    {
        if (Fresh() is { } known)
        {
            return known;
        }

        // One reads, the others wait for it. A read that fails is kept by nobody.
        await _reading.WaitAsync(ct);
        try
        {
            if (Fresh() is { } justRead)
            {
                return justRead;
            }

            var list = await ReadAsync(db, runs, ct);
            _kept = new Kept(list, time.GetUtcNow());
            return list;
        }
        finally
        {
            _reading.Release();
        }
    }

    private ServerListResponse? Fresh() =>
        _kept is { } kept && time.GetUtcNow() - kept.At is var age && age >= TimeSpan.Zero && age < KeptFor ? kept.List : null;

    private async Task<ServerListResponse> ReadAsync(AppDbContext db, RunService runs, CancellationToken ct)
    {
        var rows = await db.GameServerRuns.AsNoTracking()
            .Where(r => r.EndedAt == null)
            .Select(r => new { Run = r, Players = db.WorldSessions.Count(s => s.RunId == r.Id && s.EndedAt == null) })
            .ToListAsync(ct);
        var settings = options.CurrentValue;
        return new ServerListResponse
        {
            servers = rows.Where(r => !runs.IsLost(r.Run))
                .OrderBy(r => r.Run.ServerId.Length).ThenBy(r => r.Run.ServerId, StringComparer.Ordinal) // 2 before 10
                .Select(r => new ServerDto
                {
                    id = r.Run.ServerId,
                    name = settings.NameOf(r.Run.ServerId),
                    mapId = r.Run.MapId,
                    players = r.Players,
                    places = settings.PlacesOf(r.Run.ServerId),
                })
                .ToArray(),
        };
    }
}
