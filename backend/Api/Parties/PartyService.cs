using Game.Api.Data;
using Game.Api.GameServers;
using Game.Api.Social;
using Game.Contracts.Common;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Game.Api.Parties;

/// <summary>
/// Parties: invite, join, leave, be ready, start together (ADR 019). Each change of a party holds the lock on its row, and
/// each change of who is in a party holds the lock on that account too. The methods give null when it is done (or was
/// already), else an error code.
/// </summary>
internal sealed partial class PartyService(
    AppDbContext db, SocialReader reader, RunService runs, PartyCalls calls, TimeProvider time, ILogger<PartyService> logger)
{
    public const int MaxMembers = 4;

    public static readonly TimeSpan InviteLifetime = TimeSpan.FromMinutes(5);

    /// <summary>How often to begin again when the own party changed between looking and locking.</summary>
    private const int MaxTries = 5;

    /// <summary>Who came first is first, also when a leader leaves.</summary>
    public static IQueryable<PartyMember> MembersOf(AppDbContext db, Guid partyId) =>
        db.PartyMembers.Where(m => m.PartyId == partyId).OrderBy(m => m.JoinedAt).ThenBy(m => m.AccountId);

    /// <summary>The leader invites a friend. Without a party, the player gets one and leads it.</summary>
    public Task<string?> InviteAsync(Guid me, Guid other, CancellationToken cancellationToken) =>
        ChangeAsync(me, other, null, async (parties, mine, accounts) =>
        {
            if (me == other)
            {
                return ApiErrorCodes.NotAllowed;
            }

            if (!accounts.Contains(other))
            {
                return ApiErrorCodes.UnknownPlayer;
            }

            if (await AccountRows.HasBlockAsync(db, me, other, cancellationToken))
            {
                return ApiErrorCodes.Blocked;
            }

            if (!await db.AccountRelations.AnyAsync(
                    r => r.AccountId == me && r.OtherAccountId == other && r.Kind == RelationKinds.Friend, cancellationToken))
            {
                return ApiErrorCodes.NotAllowed;
            }

            var now = time.GetUtcNow();
            Guid partyId;
            if (mine is { } party)
            {
                if (parties[party].LeaderAccountId != me)
                {
                    return ApiErrorCodes.NotLeader;
                }

                var members = await MembersOf(db, party).Select(m => m.AccountId).ToListAsync(cancellationToken);
                if (members.Contains(other))
                {
                    return null;
                }

                if (members.Count >= MaxMembers)
                {
                    return ApiErrorCodes.PartyFull;
                }

                partyId = party;
                await db.PartyInvites.Where(i => i.PartyId == party && (i.AccountId == other || i.ExpiresAt <= now))
                    .ExecuteDeleteAsync(cancellationToken);
            }
            else
            {
                partyId = Guid.NewGuid();
                db.Parties.Add(new Party { Id = partyId, LeaderAccountId = me, CreatedAt = now });
                db.PartyMembers.Add(new PartyMember { AccountId = me, PartyId = partyId, JoinedAt = now });
            }

            db.PartyInvites.Add(new PartyInvite
            {
                PartyId = partyId, AccountId = other, InvitedBy = me, ExpiresAt = now + InviteLifetime,
            });
            return null;
        }, cancellationToken);

    /// <summary>Saying yes also leaves the party the player was in.</summary>
    public Task<string?> AnswerAsync(Guid me, Guid partyId, bool accept, CancellationToken cancellationToken) =>
        ChangeAsync(me, null, partyId, async (parties, mine, _) =>
        {
            if (accept && mine == partyId)
            {
                return null; // a repeated yes
            }

            var now = time.GetUtcNow();
            var invite = await db.PartyInvites.AsNoTracking()
                .SingleOrDefaultAsync(i => i.PartyId == partyId && i.AccountId == me, cancellationToken);
            if (accept)
            {
                if (invite is null || invite.ExpiresAt <= now || !parties.ContainsKey(partyId))
                {
                    return ApiErrorCodes.NotAllowed;
                }

                var members = await db.PartyMembers.Where(m => m.PartyId == partyId).Select(m => m.AccountId).ToListAsync(cancellationToken);
                if (members.Count >= MaxMembers)
                {
                    return ApiErrorCodes.PartyFull;
                }

                // A common friend must not bring together who has blocked whom. Only who joins is told.
                if (await db.AccountRelations.AnyAsync(r => r.Kind == RelationKinds.Blocked
                        && ((r.AccountId == me && members.Contains(r.OtherAccountId))
                            || (r.OtherAccountId == me && members.Contains(r.AccountId))), cancellationToken))
                {
                    return ApiErrorCodes.Blocked;
                }
            }

            await db.PartyInvites.Where(i => i.PartyId == partyId && i.AccountId == me).ExecuteDeleteAsync(cancellationToken);
            if (!accept)
            {
                return null;
            }

            if (mine is { } old)
            {
                await TakeOutAsync(parties[old], me, cancellationToken);
            }

            db.PartyMembers.Add(new PartyMember { AccountId = me, PartyId = partyId, JoinedAt = now });
            return null;
        }, cancellationToken);

    public Task<string?> LeaveAsync(Guid me, CancellationToken cancellationToken) =>
        ChangeAsync(me, null, null, async (parties, mine, _) =>
        {
            if (mine is { } party)
            {
                await TakeOutAsync(parties[party], me, cancellationToken);
            }

            return null;
        }, cancellationToken);

    public Task<string?> KickAsync(Guid me, Guid other, CancellationToken cancellationToken) =>
        LeadAsync(me, other, async party =>
        {
            if (me == other)
            {
                return ApiErrorCodes.NotAllowed; // that is leaving
            }

            // An invitation that is not answered yet can be taken back in the same way.
            await db.PartyInvites.Where(i => i.PartyId == party.Id && i.AccountId == other).ExecuteDeleteAsync(cancellationToken);
            if (await db.PartyMembers.AnyAsync(m => m.PartyId == party.Id && m.AccountId == other, cancellationToken))
            {
                await TakeOutAsync(party, other, cancellationToken);
            }

            return null;
        }, cancellationToken);

    public Task<string?> MakeLeaderAsync(Guid me, Guid other, CancellationToken cancellationToken) =>
        LeadAsync(me, other, async party =>
        {
            if (!await db.PartyMembers.AnyAsync(m => m.PartyId == party.Id && m.AccountId == other, cancellationToken))
            {
                return ApiErrorCodes.UnknownPlayer;
            }

            await db.Parties.Where(p => p.Id == party.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(p => p.LeaderAccountId, other), cancellationToken);
            return null;
        }, cancellationToken);

    public Task<string?> SetReadyAsync(Guid me, bool ready, CancellationToken cancellationToken) =>
        ChangeAsync(me, null, null, async (_, mine, _) =>
        {
            if (mine is null)
            {
                return ready ? ApiErrorCodes.NotAllowed : null;
            }

            await db.PartyMembers.Where(m => m.AccountId == me)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Ready, ready), cancellationToken);
            calls.End(me);
            return null;
        }, cancellationToken);

    /// <summary>
    /// Calls everybody who waits in the menu to join this server. The party's number goes up, and nobody is ready any more,
    /// so for those who had to be ready pressing twice is one start. Each still gets a ticket of their own; this gives nobody
    /// a way in.
    /// </summary>
    public Task<string?> StartAsync(Guid me, string serverId, CancellationToken cancellationToken) =>
        LeadAsync(me, null, async party =>
        {
            var members = await MembersOf(db, party.Id).AsNoTracking().ToListAsync(cancellationToken);
            if (await reader.WhoGoesInAsync(me, members, cancellationToken) is not { } called)
            {
                return ApiErrorCodes.NotReady;
            }

            var server = await db.GameServerRuns.AsNoTracking()
                .SingleOrDefaultAsync(r => r.ServerId == serverId && r.EndedAt == null, cancellationToken);
            if (server is null || runs.IsLost(server))
            {
                return ApiErrorCodes.ServerOffline;
            }

            await db.Parties.Where(p => p.Id == party.Id).ExecuteUpdateAsync(
                set => set.SetProperty(p => p.StartNo, p => p.StartNo + 1).SetProperty(p => p.StartServerId, serverId), cancellationToken);
            await db.PartyMembers.Where(m => m.PartyId == party.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Ready, false), cancellationToken);
            calls.Start(party.Id, party.StartNo + 1, called);

            // Who went in since the look above may have ended their call before it was made.
            foreach (var account in (await reader.InWorldAsync(called, cancellationToken)).Keys)
            {
                calls.End(account);
            }

            LogStarted(logger, party.Id, called.Length, members.Count, serverId);
            return null;
        }, cancellationToken);

    /// <summary>A change that only the leader may make.</summary>
    private Task<string?> LeadAsync(Guid me, Guid? other, Func<Party, Task<string?>> change, CancellationToken cancellationToken) =>
        ChangeAsync(me, other, null, async (parties, mine, _) =>
            mine is { } party && parties[party].LeaderAccountId == me ? await change(parties[party]) : ApiErrorCodes.NotLeader,
            cancellationToken);

    /// <summary>Removes a member from a locked party, with the invitations they sent; the next one leads, or the party ends.</summary>
    private async Task TakeOutAsync(Party party, Guid member, CancellationToken cancellationToken)
    {
        calls.End(member);
        await db.PartyMembers.Where(m => m.PartyId == party.Id && m.AccountId == member).ExecuteDeleteAsync(cancellationToken);
        await db.PartyInvites.Where(i => i.PartyId == party.Id && i.InvitedBy == member).ExecuteDeleteAsync(cancellationToken);
        var next = await MembersOf(db, party.Id).Select(m => (Guid?)m.AccountId).FirstOrDefaultAsync(cancellationToken);
        if (next is null)
        {
            await db.Parties.Where(p => p.Id == party.Id).ExecuteDeleteAsync(cancellationToken);
        }
        else if (party.LeaderAccountId == member)
        {
            await db.Parties.Where(p => p.Id == party.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(p => p.LeaderAccountId, next.Value), cancellationToken);
        }
    }

    /// <summary>
    /// Runs <paramref name="change"/> in a transaction with these locked: the player's own party and <paramref name="partyId"/>,
    /// then the player and <paramref name="other"/>. It gets the locked parties that exist, the id of the player's own one
    /// (always among them), and the accounts that exist.
    /// </summary>
    private async Task<string?> ChangeAsync(
        Guid me, Guid? other, Guid? partyId, Func<Dictionary<Guid, Party>, Guid?, HashSet<Guid>, Task<string?>> change,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

                // First of all a lock on "the party of this player", which is no row: their own requests go one after the
                // other, so only others can change it under them, and the tries below are enough.
                await db.Database.ExecuteSqlAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({"party of " + me}, 0))", cancellationToken);
                var mine = await PartyOfAsync();
                Guid[] wanted = [.. new[] { mine, partyId }.OfType<Guid>()];
                var parties = await db.Parties
                    .FromSql($"SELECT * FROM parties WHERE id = ANY({wanted}) ORDER BY id FOR UPDATE")
                    .AsNoTracking().ToDictionaryAsync(p => p.Id, cancellationToken);
                var accounts = await AccountRows.LockAsync(db, [.. new[] { me, other }.OfType<Guid>()], cancellationToken);

                // Which party to lock had to be looked up without a lock. Now it cannot change any more.
                if (await PartyOfAsync() == mine)
                {
                    if (await change(parties, mine, accounts) is { } code)
                    {
                        return code;
                    }

                    await db.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return null;
                }
            }
            catch (Exception ex) when (attempt < MaxTries && IsDeadlock(ex))
            {
                // The order of the locks rules it out; if it happens all the same, PostgreSQL has undone everything.
                LogDeadlock(logger, ex);
            }

            db.ChangeTracker.Clear();
            if (attempt == MaxTries)
            {
                throw new InvalidOperationException($"The party of account {me} changed {MaxTries} times while it was being locked.");
            }
        }

        Task<Guid?> PartyOfAsync() =>
            db.PartyMembers.Where(m => m.AccountId == me).Select(m => (Guid?)m.PartyId).SingleOrDefaultAsync(cancellationToken);
    }

    private static bool IsDeadlock(Exception exception) =>
        exception.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.DeadlockDetected };

    [LoggerMessage(Level = LogLevel.Information, Message = "Party {PartyId} starts on server {ServerId}: {Called} of {Count} called")]
    private static partial void LogStarted(ILogger logger, Guid partyId, int called, int count, string serverId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deadlock in a party, trying again")]
    private static partial void LogDeadlock(ILogger logger, Exception exception);
}
