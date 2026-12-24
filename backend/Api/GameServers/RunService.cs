using Game.Api.Data;
using Game.Contracts.Items;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Game.Api.GameServers;

/// <summary>
/// Starts and ends the runs of game servers (ADR 010 P4).
/// <para>
/// Lock order, for everything that writes characters and items: server row, run row, ticket, account row. Nothing locks two
/// runs at once.
/// </para>
/// </summary>
internal sealed partial class RunService(
    AppDbContext db, TimeProvider time, DatabaseWatch watch, IOptionsMonitor<PersistenceOptions> options, ILogger<RunService> logger)
{
    /// <summary>
    /// What this API accepts beyond the reasons every game server knows (ADR 021 T6), sent when a run starts and with every
    /// journal answer. The game server only uses a reason listed in the last answer it had, so a rolled-back API that knows
    /// fewer reasons turns those off at the next stored batch. Those already waiting in the queue would still be refused: stop
    /// the game servers before rolling the API back. A new journal reason goes here.
    /// <para>
    /// This covers reasons, not fields. An API from before the parts on weapons (ADR 034) refuses every item entry of a newer
    /// game server, because it does not know <c>attachments</c>: going back behind that means API and game server together. The
    /// game server looks for fit and unfit here when its run starts, and stops when neither is listed.
    /// </para>
    /// </summary>
    public static readonly string[] ExtraReasons = [ItemReasons.Trade, ItemReasons.Fit, ItemReasons.Unfit];

    /// <summary>Starts a run; the server's previous one, if it is still open, ends in the same transaction.</summary>
    public async Task<Guid> StartAsync(string serverId, string mapId, string build, long contentVersion, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var now = time.GetUtcNow();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO game_servers (id, created_at) VALUES ({serverId}, {now}) ON CONFLICT (id) DO NOTHING", cancellationToken);

        // Two processes that start with the same id at once: one after the other, and the last one stays.
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM game_servers WHERE id = {serverId} FOR UPDATE", cancellationToken);
        var current = await db.GameServerRuns
            .FromSql($"SELECT * FROM game_server_runs WHERE server_id = {serverId} AND ended_at IS NULL FOR UPDATE")
            .ToListAsync(cancellationToken);
        foreach (var run in current)
        {
            await EndAsync(run, EndReasons.Replaced, cancellationToken);
        }

        var next = new GameServerRun
        {
            Id = Guid.NewGuid(),
            ServerId = serverId,
            MapId = mapId,
            Build = build,
            ContentVersion = contentVersion,
            StartedAt = now,
            LastSeenAt = now,
        };
        db.GameServerRuns.Add(next);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        LogStarted(logger, serverId, next.Id, mapId, build);
        return next.Id;
    }

    /// <summary>The run with its row locked until the end of the transaction; null when there is none.</summary>
    public async Task<GameServerRun?> LockAsync(Guid runId, CancellationToken cancellationToken)
    {
        var runs = await db.GameServerRuns
            .FromSql($"SELECT * FROM game_server_runs WHERE id = {runId} FOR UPDATE")
            .ToListAsync(cancellationToken);
        return runs.SingleOrDefault();
    }

    /// <summary>Silent for so long that its players may take their characters elsewhere?</summary>
    public bool IsLost(GameServerRun run)
    {
        var since = watch.Since;
        var heard = run.LastSeenAt > since ? run.LastSeenAt : since;
        return time.GetUtcNow() - heard > TimeSpan.FromSeconds(options.CurrentValue.ServerLostAfterSeconds);
    }

    /// <summary>
    /// Ends the run that has a character of this account in the world, when that run is lost. A transaction of its own, so
    /// call it before starting one.
    /// </summary>
    /// <param name="accountId">Whose run.</param>
    /// <param name="caller">The run that is asking: it is not lost, however long it was silent.</param>
    /// <param name="cancellationToken">Stops it.</param>
    public async Task EndLostRunOfAsync(Guid accountId, Guid? caller, CancellationToken cancellationToken)
    {
        var open = await (
            from session in db.WorldSessions
            join run in db.GameServerRuns on session.RunId equals run.Id
            where session.AccountId == accountId && session.EndedAt == null
            select run).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (open is null || open.Id == caller || !IsLost(open))
        {
            return;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await LockAsync(open.Id, cancellationToken) is { EndedAt: null } locked && IsLost(locked))
        {
            await EndAsync(locked, EndReasons.Lost, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            LogLost(logger, locked.ServerId, locked.Id, locked.LastSeenAt);
        }

        db.ChangeTracker.Clear();
    }

    /// <summary>
    /// Closes everything of a run whose row is locked: its sessions, and what lies in its world, which is gone. Characters
    /// and stashes keep what the journal stored last.
    /// </summary>
    private async Task EndAsync(GameServerRun run, string reason, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        run.EndedAt = now;
        run.EndReason = reason;

        // Written now: a new run of the same server may only be inserted after this one is closed.
        await db.SaveChangesAsync(cancellationToken);
        await db.WorldSessions.Where(s => s.RunId == run.Id && s.EndedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.EndedAt, now).SetProperty(s => s.EndReason, reason), cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"""
             WITH gone AS (DELETE FROM item_instances WHERE world_run_id = {run.Id} RETURNING *)
             INSERT INTO item_audit (item_id, definition_id, reason, from_owner, from_id, to_owner,
                 quantity_before, quantity_after, durability_before, durability_after,
                 loaded_ammo_before, loaded_rounds_before, loaded_rounds_after, attachments_before, first, run_id, at)
             SELECT id, definition_id, {ItemReasons.ServerStopped}, {ItemOwners.World}, {run.Id}, {ItemOwners.None},
                 quantity, 0, durability, 0, loaded_ammo_id, loaded_rounds, 0, attachments, false, {run.Id}, {now}
             FROM gone
             """, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Game server {ServerId} started run {RunId} (map {MapId}, build {Build})")]
    private static partial void LogStarted(ILogger logger, string serverId, Guid runId, string mapId, string build);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Game server {ServerId}: run {RunId} counts as lost, last heard from {LastSeen}")]
    private static partial void LogLost(ILogger logger, string serverId, Guid runId, DateTimeOffset lastSeen);
}
