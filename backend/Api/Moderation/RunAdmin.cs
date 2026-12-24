using Game.Api.Data;
using Game.Contracts.Common;
using Microsoft.EntityFrameworkCore;

namespace Game.Api.Moderation;

/// <summary>An admin who may act now.</summary>
/// <param name="Accounts">The locked accounts that exist: the admin's, and the others that were asked for.</param>
/// <param name="ServerId">Where the admin plays.</param>
/// <param name="Now">The time of the check.</param>
internal sealed record ActingAdmin(Dictionary<Guid, Account> Accounts, string ServerId, DateTimeOffset Now);

/// <summary>
/// The one check for everything that a game server asks in the name of an admin (ADR 019, ADR 045). The game server has checked
/// the admin already; the API does not take its word for it.
/// </summary>
internal sealed partial class RunAdmin(AppDbContext db, TimeProvider time, ILogger<RunAdmin> logger)
{
    /// <summary>
    /// Call it inside a transaction: the accounts stay locked until its end, so a role that is being taken away or given is
    /// seen, or waits. The admin, or an error code. Neither: there is no such run.
    /// </summary>
    /// <param name="runId">The run that asks.</param>
    /// <param name="actorId">Who is said to be the admin.</param>
    /// <param name="what">What was asked for, for the log.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <param name="others">Accounts to lock as well: all at once, so that two requests cannot block each other.</param>
    public async Task<(ActingAdmin? Admin, string? Code)> CheckAsync(
        Guid runId, Guid actorId, string what, CancellationToken cancellationToken, params Guid[] others)
    {
        var ids = others.Append(actorId).ToArray();
        var accounts = await db.Accounts
            .FromSql($"SELECT * FROM accounts WHERE id = ANY({ids}) ORDER BY id FOR NO KEY UPDATE")
            .ToDictionaryAsync(a => a.Id, cancellationToken);
        var run = await db.GameServerRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId, cancellationToken);
        if (run is null || run.EndedAt is not null)
        {
            return (null, run is null ? null : ApiErrorCodes.RunEnded);
        }

        var now = time.GetUtcNow();
        if (!accounts.TryGetValue(actorId, out var actor) || actor.Role != AccountRoles.Admin || actor.BannedUntil > now
            || !await db.WorldSessions.AnyAsync(s => s.AccountId == actorId && s.RunId == runId && s.EndedAt == null, cancellationToken))
        {
            LogRefused(logger, actorId, run.ServerId, what);
            return (null, ApiErrorCodes.NotAllowed);
        }

        return (new ActingAdmin(accounts, run.ServerId, now), null);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account {Actor} is no admin in the world of server {ServerId}, but asked for: {What}")]
    private static partial void LogRefused(ILogger logger, Guid actor, string serverId, string what);
}
