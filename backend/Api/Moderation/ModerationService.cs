using Game.Api.Data;
using Game.Api.GameServers;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Microsoft.EntityFrameworkCore;

namespace Game.Api.Moderation;

/// <summary>
/// Mutes and bans for an admin in the game (ADR 019). The game server has checked the admin already; the API does not take its
/// word for it.
/// </summary>
internal sealed partial class ModerationService(AppDbContext db, TimeProvider time, ILogger<ModerationService> logger)
{
    /// <summary>Ten years, which is as good as for ever.</summary>
    public const int MaxMinutes = 10 * 365 * 24 * 60;

    /// <summary>
    /// The request was checked for its form. How the target stands now, or an error code. Neither: there is no such run.
    /// </summary>
    public async Task<(ModerationResponse? Answer, string? Code)> ApplyAsync(
        Guid runId, Guid actorId, Guid targetId, string action, int minutes, string reason, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Both rows are locked, so a role that is being taken away or given is seen, or waits until this is done.
        var accounts = await db.Accounts
            .FromSql($"SELECT * FROM accounts WHERE id = ANY({new[] { actorId, targetId }}) ORDER BY id FOR NO KEY UPDATE")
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
            LogRefused(logger, actorId, targetId, run.ServerId);
            return (null, ApiErrorCodes.NotAllowed);
        }

        if (!accounts.TryGetValue(targetId, out var target))
        {
            return (null, ApiErrorCodes.UnknownPlayer);
        }

        // Also who has left again, but nobody whom this server never had: that is for the commands on the machine.
        if (target.Role == AccountRoles.Admin
            || !await db.WorldSessions.AnyAsync(s => s.AccountId == targetId && s.RunId == runId, cancellationToken))
        {
            return (null, ApiErrorCodes.NotAllowed);
        }

        var entry = Set(db, target, action, minutes, actorId, reason, now);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        LogDone(logger, actorId, entry.Action, targetId, entry.Until, run.ServerId);
        return (new ModerationResponse
        {
            targetAccountId = targetId.ToString(),
            mutedUntil = StandingService.Until(target.MutedUntil, now),
            bannedUntil = StandingService.Until(target.BannedUntil, now),
        }, null);
    }

    /// <summary>Changes the locked account and writes it down; the caller saves. <paramref name="actorId"/>: null = a command.</summary>
    public static ModerationLogEntry Set(
        AppDbContext db, Account target, string action, int minutes, Guid? actorId, string reason, DateTimeOffset now)
    {
        // PostgreSQL keeps microseconds. Cut off here, so that this answer and all later ones give the same time.
        DateTimeOffset? until = minutes == 0 ? null : now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond)).AddMinutes(minutes);
        if (action == ModerationActions.Ban)
        {
            target.BannedUntil = until;
        }
        else
        {
            target.MutedUntil = until;
        }

        var entry = new ModerationLogEntry
        {
            At = now, ActorAccountId = actorId, TargetAccountId = target.Id, Action = (until is null ? "un" : "") + action, Until = until,
            Reason = reason,
        };
        db.ModerationLog.Add(entry);
        return entry;
    }

    public static bool IsReason(string reason) => reason.Length <= GameServerRules.MaxReasonLength && !reason.Any(char.IsControl);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Account {Actor}: {Action} of account {Target} until {Until}, on server {ServerId}")]
    private static partial void LogDone(
        ILogger logger, Guid actor, string action, Guid target, DateTimeOffset? until, string serverId);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Account {Actor} is no admin in the world of server {ServerId}, but asked to moderate account {Target}")]
    private static partial void LogRefused(ILogger logger, Guid actor, Guid target, string serverId);
}
