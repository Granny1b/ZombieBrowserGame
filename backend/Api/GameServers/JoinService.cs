using System.Globalization;
using Game.Api.Auth;
using Game.Api.Data;
using Game.Api.Parties;
using Game.Contracts.Characters;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Game.Api.GameServers;

/// <summary>The outcome of a join step: an answer, or one of <see cref="ApiErrorCodes"/>.</summary>
internal readonly record struct JoinResult<T>(T? Answer, string? Code)
    where T : class;

/// <summary>Getting a character into the world (ADR 010 P5).</summary>
internal sealed partial class JoinService(
    AppDbContext db, RunService runs, StandingService standings, PartyCalls calls, TimeProvider time, IOptionsMonitor<PersistenceOptions> options,
    ILogger<JoinService> logger)
{
    public static readonly TimeSpan TicketLifetime = TimeSpan.FromSeconds(60);

    /// <summary>Used tickets stay this long, for a server that repeats a request and for looking into a problem.</summary>
    private static readonly TimeSpan TicketKept = TimeSpan.FromDays(1);

    /// <summary>Step 1, for the player: a ticket for one of their characters on one server.</summary>
    public async Task<JoinResult<JoinTicketResponse>> IssueTicketAsync(
        Guid accountId, Guid characterId, string serverId, CancellationToken cancellationToken)
    {
        if (!await db.Characters.AnyAsync(c => c.Id == characterId && c.AccountId == accountId, cancellationToken))
        {
            return new(null, ApiErrorCodes.UnknownCharacter);
        }

        await runs.EndLostRunOfAsync(accountId, caller: null, cancellationToken);
        var server = await db.GameServerRuns.AsNoTracking()
            .SingleOrDefaultAsync(r => r.ServerId == serverId && r.EndedAt == null, cancellationToken);
        if (server is null || runs.IsLost(server))
        {
            return new(null, ApiErrorCodes.ServerOffline);
        }

        // Only to tell the player early; redeeming checks it again. The same character on the same server may come back.
        var open = await db.WorldSessions.AsNoTracking()
            .SingleOrDefaultAsync(s => s.AccountId == accountId && s.EndedAt == null, cancellationToken);
        if (open is not null && (open.CharacterId != characterId || open.RunId != server.Id))
        {
            return new(null, ApiErrorCodes.InWorld);
        }

        // A new ticket replaces one that was not used.
        var now = time.GetUtcNow();
        var old = now - TicketKept;
        await db.JoinTickets.Where(t => t.AccountId == accountId && (t.RequestId == null || t.ExpiresAt < old))
            .ExecuteDeleteAsync(cancellationToken);

        var ticket = PlayerTokens.NewSecret(Guid.NewGuid());
        var expires = now + TicketLifetime;
        db.JoinTickets.Add(new JoinTicket
        {
            Hash = PlayerTokens.HashOf(ticket),
            AccountId = accountId,
            CharacterId = characterId,
            ServerId = serverId,
            ExpiresAt = expires,
        });
        await db.SaveChangesAsync(cancellationToken);
        return new(new JoinTicketResponse
        {
            ticket = ticket,
            expiresAt = expires.UtcDateTime.ToString(ContractFormats.DateTimeUtc, CultureInfo.InvariantCulture),
            serverId = serverId,
            contentVersion = server.ContentVersion,
        }, null);
    }

    /// <summary>
    /// Step 3, for the game server: uses up the ticket, opens the world session and gives the character, all in one
    /// transaction. Neither answer nor code: there is no such run.
    /// </summary>
    public async Task<JoinResult<RedeemTicketResponse>> RedeemAsync(
        Guid runId, string ticketText, Guid requestId, long journalSeq, CancellationToken cancellationToken)
    {
        var hash = PlayerTokens.HashOf(ticketText);
        if (await db.JoinTickets.Where(t => t.Hash == hash).Select(t => (Guid?)t.AccountId)
                .SingleOrDefaultAsync(cancellationToken) is { } owner)
        {
            await runs.EndLostRunOfAsync(owner, caller: runId, cancellationToken);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await runs.LockAsync(runId, cancellationToken) is not { } run)
        {
            return default;
        }

        if (run.EndedAt is not null)
        {
            return new(null, ApiErrorCodes.RunEnded);
        }

        // Everything this server did before must be stored first: this very character may just have left it.
        if (run.LastJournalSeq < journalSeq)
        {
            return new(null, ApiErrorCodes.JournalBehind);
        }

        var now = time.GetUtcNow();
        var ticket = (await db.JoinTickets.FromSql($"SELECT * FROM join_tickets WHERE hash = {hash} FOR UPDATE")
            .ToListAsync(cancellationToken)).SingleOrDefault();
        if (ticket is null || ticket.ServerId != run.ServerId)
        {
            return new(null, ApiErrorCodes.TicketRefused);
        }

        if (ticket.RequestId is not null)
        {
            // The same request again, because its answer got lost: same answer, as long as that session lasts.
            var same = ticket.RequestId == requestId && await db.WorldSessions.AnyAsync(
                s => s.Id == ticket.SessionId && s.RunId == runId && s.EndedAt == null, cancellationToken);
            return same ? new(await LoadAsync(run, ticket, cancellationToken), null) : new(null, ApiErrorCodes.TicketRefused);
        }

        if (ticket.ExpiresAt <= now)
        {
            return new(null, ApiErrorCodes.TicketRefused);
        }

        // From here on nobody else can open a session for this account, or touch its stash from the menu.
        var account = (await db.Accounts.FromSql($"SELECT * FROM accounts WHERE id = {ticket.AccountId} FOR UPDATE")
            .ToListAsync(cancellationToken)).Single();
        if (account.BannedUntil > now)
        {
            return new(null, ApiErrorCodes.Banned);
        }

        var open = await db.WorldSessions.AsNoTracking()
            .SingleOrDefaultAsync(s => s.AccountId == ticket.AccountId && s.EndedAt == null, cancellationToken);
        if (open is not null && (open.RunId != runId || open.CharacterId != ticket.CharacterId))
        {
            return new(null, ApiErrorCodes.InWorld);
        }

        ticket.RequestId = requestId;
        ticket.Resumed = open is not null;
        ticket.SessionId = open?.Id ?? Guid.NewGuid();
        if (open is null)
        {
            db.WorldSessions.Add(new WorldSession
            {
                Id = ticket.SessionId.Value,
                AccountId = ticket.AccountId,
                CharacterId = ticket.CharacterId,
                RunId = runId,
                StartedAt = now,
            });
        }

        run.LastSeenAt = now;
        await db.SaveChangesAsync(cancellationToken);
        var answer = await LoadAsync(run, ticket, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        calls.End(ticket.AccountId); // the player is in, whoever called
        LogJoined(logger, ticket.CharacterId, run.ServerId, ticket.Resumed);
        return new(answer, null);
    }

    private async Task<RedeemTicketResponse> LoadAsync(GameServerRun run, JoinTicket ticket, CancellationToken cancellationToken)
    {
        var character = await db.Characters.AsNoTracking().SingleAsync(c => c.Id == ticket.CharacterId, cancellationToken);
        var items = await db.ItemInstances.AsNoTracking()
            .Where(i => i.CharacterId == ticket.CharacterId || i.StashAccountId == ticket.AccountId)
            .ToListAsync(cancellationToken);
        var now = time.GetUtcNow();
        var missions = await db.CharacterMissions.AsNoTracking()
            .Where(m => m.CharacterId == ticket.CharacterId && (m.Step != null || m.OpenAgainAt > now))
            .OrderBy(m => m.MissionId).ToListAsync(cancellationToken);
        var hasState = character.StateAt is not null && character.MapId == run.MapId;
        return new RedeemTicketResponse
        {
            resumed = ticket.Resumed,
            accountId = ticket.AccountId.ToString(),
            characterId = character.Id.ToString(),
            characterName = character.Name,
            hasState = hasState,
            state = hasState
                ? new CharacterStateDto
                {
                    x = character.PosX,
                    y = character.PosY,
                    z = character.PosZ,
                    yaw = character.Yaw,
                    healthCentiHp = character.HealthCentiHp,
                    hasNeeds = character.NeedsAt == character.StateAt, // else stale: written before a rollback (ADR 023 S8)
                    food = character.Food,
                    water = character.Water,
                    bleeding = character.Bleeding,
                }
                : new CharacterStateDto(),
            kitDue = character.KitDue,
            items = items.Where(i => i.CharacterId is not null).ToDtos(),
            stash = items.Where(i => i.StashAccountId is not null).ToDtos(),
            stashSlots = options.CurrentValue.StashSlots,
            standing = await standings.OfAsync(ticket.AccountId, ticket.CharacterId, cancellationToken),
            missions = missions.Select(m => new MissionProgressDto
            {
                missionId = m.MissionId,
                started = m.Step is not null,
                step = m.Step ?? 0,
                openAgainAt = m.OpenAgainAt?.UtcDateTime.ToString(ContractFormats.DateTimeUtc, CultureInfo.InvariantCulture) ?? "",
            }).ToArray(),
        };
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Character {CharacterId} joined server {ServerId} (resumed: {Resumed})")]
    private static partial void LogJoined(ILogger logger, Guid characterId, string serverId, bool resumed);
}
