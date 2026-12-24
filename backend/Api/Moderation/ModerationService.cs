using System.Globalization;
using Game.Api.Data;
using Game.Api.GameServers;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Microsoft.EntityFrameworkCore;

namespace Game.Api.Moderation;

/// <summary>
/// Mutes and bans for an admin in the game (ADR 019), and the list of those that still last (ADR 045). Who asks is checked by
/// <see cref="RunAdmin"/>.
/// </summary>
internal sealed partial class ModerationService(AppDbContext db, RunAdmin admins, ILogger<ModerationService> logger)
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
        var (admin, code) = await admins.CheckAsync(runId, actorId, $"{action} of account {targetId}", cancellationToken, targetId);
        if (admin is null)
        {
            return (null, code);
        }

        if (!admin.Accounts.TryGetValue(targetId, out var target))
        {
            return (null, ApiErrorCodes.UnknownPlayer);
        }

        // Also who has left again. To ban or mute somebody whom this server never had is for the commands on the machine; to
        // forgive is not (ADR 045): the list below shows everybody.
        if (target.Role == AccountRoles.Admin
            || (minutes > 0 && !await db.WorldSessions.AnyAsync(s => s.AccountId == targetId && s.RunId == runId, cancellationToken)))
        {
            return (null, ApiErrorCodes.NotAllowed);
        }

        var now = admin.Now;
        if (Set(db, target, action, minutes, actorId, reason, now) is { } entry)
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            LogDone(logger, actorId, entry.Action, targetId, entry.Until, admin.ServerId);
        }

        return (new ModerationResponse
        {
            targetAccountId = targetId.ToString(),
            mutedUntil = StandingService.Until(target.MutedUntil, now),
            bannedUntil = StandingService.Until(target.BannedUntil, now),
        }, null);
    }

    /// <summary>
    /// The bans and mutes that still last, of all accounts, for an admin in the world of this run; or an error code. Neither:
    /// there is no such run.
    /// </summary>
    public async Task<(BanListResponse? Answer, string? Code)> ListAsync(Guid runId, Guid actorId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var (admin, code) = await admins.CheckAsync(runId, actorId, "the list of bans", cancellationToken);
        if (admin is null)
        {
            return (null, code);
        }

        var now = admin.Now;
        var bans = await LastingAsync(ModerationActions.Ban,
            db.Accounts.Where(a => a.BannedUntil > now).Select(a => new Lasting { AccountId = a.Id, Until = a.BannedUntil }), cancellationToken);
        var mutes = await LastingAsync(ModerationActions.Mute,
            db.Accounts.Where(a => a.MutedUntil > now).Select(a => new Lasting { AccountId = a.Id, Until = a.MutedUntil }), cancellationToken);
        var all = bans.Concat(mutes).OrderByDescending(b => b.LogId).ToList();
        var shown = all.Take(GameServerRules.MaxBansListed).ToList();

        // Only the names of characters. The account's name is half of a login, so it is not even read.
        var ids = shown.Select(b => b.AccountId).Distinct().ToArray();
        var characters = await db.Characters.AsNoTracking().Where(c => ids.Contains(c.AccountId)).OrderBy(c => c.CreatedAt).ThenBy(c => c.Id)
            .Select(c => new { c.AccountId, c.Name }).ToListAsync(cancellationToken);
        var names = characters.ToLookup(c => c.AccountId, c => c.Name);
        return (new BanListResponse
        {
            bans = [.. shown.Select(b => new BanDto
            {
                accountId = b.AccountId.ToString(),
                characterNames = [.. names[b.AccountId]],
                action = b.Action,
                until = StandingService.Until(b.Until, now),
                givenAt = b.GivenAt?.UtcDateTime.ToString(ContractFormats.DateTimeUtc, CultureInfo.InvariantCulture) ?? "",
                reason = b.Reason ?? "",
            })],
            more = all.Count > shown.Count,
        }, null);
    }

    /// <summary>With when and why from the records, the last given first; one more than are shown, to know that there are more.</summary>
    private Task<List<LastingRow>> LastingAsync(string action, IQueryable<Lasting> lasting, CancellationToken cancellationToken) =>
        (from one in lasting
         from entry in db.ModerationLog.Where(l => l.TargetAccountId == one.AccountId && l.Action == action)
             .OrderByDescending(l => l.Id).Take(1).DefaultIfEmpty()
         orderby (long?)entry.Id ?? 0 descending, one.AccountId
         select new LastingRow(one.AccountId, action, one.Until, (long?)entry.Id ?? 0, (DateTimeOffset?)entry.At, entry.Reason))
        .Take(GameServerRules.MaxBansListed + 1).ToListAsync(cancellationToken);

    /// <summary>
    /// Changes the locked account and writes it down; the caller saves. <paramref name="actorId"/>: null = a command. Null when
    /// there was nothing to end: then nothing changes and nothing is written.
    /// </summary>
    public static ModerationLogEntry? Set(
        AppDbContext db, Account target, string action, int minutes, Guid? actorId, string reason, DateTimeOffset now)
    {
        var current = action == ModerationActions.Ban ? target.BannedUntil : target.MutedUntil;
        if (minutes == 0 && !(current > now))
        {
            return null;
        }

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

    /// <summary>Properties, not a constructor: EF Core only sees through these when it makes the SQL.</summary>
    private sealed class Lasting
    {
        public Guid AccountId { get; init; }

        public DateTimeOffset? Until { get; init; }
    }

    private sealed record LastingRow(
        Guid AccountId, string Action, DateTimeOffset? Until, long LogId, DateTimeOffset? GivenAt, string? Reason);
}
