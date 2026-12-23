using System.Globalization;
using Game.Api.Data;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Microsoft.EntityFrameworkCore;

namespace Game.Api.GameServers;

/// <summary>
/// What a game server has to know about an account: role, party, mute, ban (ADR 019), blocks (ADR 042). The join answer and the list that the
/// server asks for every few seconds both come from here, so they cannot differ.
/// </summary>
internal sealed class StandingService(AppDbContext db, TimeProvider time)
{
    /// <summary>For the join answer. The blocks are those in the run of its open session, so open that first.</summary>
    public async Task<PlayerStandingDto> OfAsync(Guid accountId, Guid characterId, CancellationToken cancellationToken)
    {
        var row = await Rows(db.Accounts.Where(a => a.Id == accountId).Select(a => new Player { Account = a, CharacterId = characterId }))
            .SingleAsync(cancellationToken);
        var apart = await ApartAsync(
            db.WorldSessions.Where(s => s.AccountId == accountId && s.EndedAt == null).Select(s => s.RunId), cancellationToken);
        return ToDto(row, apart);
    }

    /// <summary>
    /// Everybody in the world of this run; or an error code: <see cref="ApiErrorCodes.RunEnded"/> when it has ended. Neither:
    /// there is no such run. Does not count as a sign of life: only the journal does, because only it shows that the server
    /// can still save.
    /// </summary>
    public async Task<(PlayerStandingDto[]? Players, string? Code)> OfRunAsync(Guid runId, CancellationToken cancellationToken)
    {
        var rows = await Rows(
            from session in db.WorldSessions
            join account in db.Accounts on session.AccountId equals account.Id
            where session.RunId == runId && session.EndedAt == null
            orderby session.StartedAt, session.Id
            select new Player { Account = account, CharacterId = session.CharacterId }).ToListAsync(cancellationToken);
        var apart = await ApartAsync(db.GameServerRuns.Where(r => r.Id == runId).Select(r => r.Id), cancellationToken);

        // After the list: a run that ends in between takes its sessions with it, and an empty list would say that all have left.
        var run = await db.GameServerRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId, cancellationToken);
        return run is null || run.EndedAt is not null
            ? (null, run is null ? null : ApiErrorCodes.RunEnded)
            : ([.. rows.Select(row => ToDto(row, apart))], null);
    }

    /// <summary>A time that has passed means nothing any more, so it is left out.</summary>
    public static string Until(DateTimeOffset? until, DateTimeOffset now) =>
        until > now ? until.Value.UtcDateTime.ToString(ContractFormats.DateTimeUtc, CultureInfo.InvariantCulture) : "";

    private IQueryable<Row> Rows(IQueryable<Player> players) =>
        from player in players
        join member in db.PartyMembers on player.Account.Id equals member.AccountId into memberships
        from membership in memberships.DefaultIfEmpty()
        select new Row(player.Account.Id, player.CharacterId, player.Account.Role,
            (Guid?)membership.PartyId, player.Account.MutedUntil, player.Account.BannedUntil);

    /// <summary>Who has blocked whom among the characters in the world of one run, both ways: one question for all of them.</summary>
    private async Task<ILookup<Guid, Guid>> ApartAsync(IQueryable<Guid> run, CancellationToken cancellationToken)
    {
        var here = db.WorldSessions.Where(s => s.EndedAt == null && run.Contains(s.RunId));
        var blocks = await (
            from relation in db.AccountRelations
            where relation.Kind == RelationKinds.Blocked
            join one in here on relation.AccountId equals one.AccountId
            join other in here on relation.OtherAccountId equals other.AccountId
            select new { One = one.CharacterId, Other = other.CharacterId }).ToListAsync(cancellationToken);
        return blocks.SelectMany(b => new[] { (Who: b.One, From: b.Other), (Who: b.Other, From: b.One) })
            .Distinct() // two who blocked each other are two rows
            .ToLookup(pair => pair.Who, pair => pair.From);
    }

    private PlayerStandingDto ToDto(Row row, ILookup<Guid, Guid> apart)
    {
        var now = time.GetUtcNow();
        return new PlayerStandingDto
        {
            accountId = row.AccountId.ToString(),
            characterId = row.CharacterId.ToString(),
            role = row.Role,
            partyId = row.PartyId?.ToString() ?? "",
            mutedUntil = Until(row.MutedUntil, now),
            bannedUntil = Until(row.BannedUntil, now),
            apartFrom = [.. apart[row.CharacterId].Order().Select(id => id.ToString())],
        };
    }

    /// <summary>Properties, not a constructor: EF Core only sees through these when it makes the SQL.</summary>
    private sealed class Player
    {
        public required Account Account { get; init; }

        public Guid CharacterId { get; init; }
    }

    private sealed record Row(
        Guid AccountId, Guid CharacterId, string Role, Guid? PartyId, DateTimeOffset? MutedUntil, DateTimeOffset? BannedUntil);
}
