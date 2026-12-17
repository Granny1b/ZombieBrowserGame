using System.Data;
using System.Globalization;
using Game.Api.Auth;
using Game.Api.Data;
using Game.Api.GameServers;
using Game.Api.Parties;
using Game.Contracts.Common;
using Game.Contracts.Social;
using Microsoft.EntityFrameworkCore;

namespace Game.Api.Social;

/// <summary>
/// How an account stands with the others: the answer of every friend and party route (ADR 019). It names characters, never
/// accounts: the account name is half of a login.
/// </summary>
internal sealed class SocialReader(AppDbContext db, RunService runs, Presence presence, PartyCalls calls, TimeProvider time)
{
    /// <summary>How often to ask again, in the menu and while playing.</summary>
    public const int MenuPollSeconds = 3;
    public const int WorldPollSeconds = 5;

    public async Task<SocialResponse> ReadAsync(Guid me, CancellationToken cancellationToken)
    {
        // One moment for all the queries: else the party could be shown with a leader who is not in it.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var now = time.GetUtcNow();
        var mine = await db.AccountRelations.AsNoTracking().Where(r => r.AccountId == me).ToListAsync(cancellationToken);
        var asking = await db.AccountRelations.AsNoTracking()
            .Where(r => r.OtherAccountId == me && r.Kind == RelationKinds.Requested)
            .OrderByDescending(r => r.CreatedAt).ThenBy(r => r.AccountId).Take(FriendService.MaxSent)
            .Select(r => r.AccountId).ToListAsync(cancellationToken);
        var party = await (
            from member in db.PartyMembers
            join p in db.Parties on member.PartyId equals p.Id
            where member.AccountId == me
            select p).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var members = party is null ? [] : await PartyService.MembersOf(db, party.Id).AsNoTracking().ToListAsync(cancellationToken);
        var invites = await db.PartyInvites.AsNoTracking().Where(i => i.AccountId == me && i.ExpiresAt > now)
            .OrderBy(i => i.ExpiresAt).ThenBy(i => i.PartyId).ToListAsync(cancellationToken);

        var friends = Of(RelationKinds.Friend);
        Guid[] near = [me, .. friends, .. members.Select(m => m.AccountId)];
        var inWorld = await InWorldAsync(near, cancellationToken);
        var names = await NamesAsync(
            [.. near, .. mine.Select(r => r.OtherAccountId), .. asking, .. invites.Select(i => i.InvitedBy)], inWorld, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new SocialResponse
        {
            friends = [.. friends.Select(id => new FriendDto
            {
                accountId = id.ToString(), characterName = NameOf(id), online = IsOnline(id, inWorld), inWorld = inWorld.ContainsKey(id),
            }).OrderBy(f => f.characterName, StringComparer.OrdinalIgnoreCase)],
            requests = Others(asking),
            sent = Others(Of(RelationKinds.Requested)),
            blocked = Others(Of(RelationKinds.Blocked)),
            party = party is null
                ? new PartyDto { id = "", leaderAccountId = "", members = [], startServerId = "", maxMembers = PartyService.MaxMembers }
                : new PartyDto
                {
                    id = party.Id.ToString(),
                    leaderAccountId = party.LeaderAccountId.ToString(),
                    members = [.. members.Select(m => new PartyMemberDto
                    {
                        accountId = m.AccountId.ToString(), characterName = NameOf(m.AccountId), online = IsOnline(m.AccountId, inWorld),
                        inWorld = inWorld.ContainsKey(m.AccountId), ready = IsReady(m, inWorld),
                    })],
                    startNo = party.StartNo,
                    startServerId = party.StartServerId ?? "",
                    called = !inWorld.ContainsKey(me) && calls.IsCalled(me, party.Id, party.StartNo),
                    maxMembers = PartyService.MaxMembers,
                },
            invites = [.. invites.Select(i => new PartyInviteDto
            {
                partyId = i.PartyId.ToString(), fromName = NameOf(i.InvitedBy),
                expiresAt = i.ExpiresAt.UtcDateTime.ToString(ContractFormats.DateTimeUtc, CultureInfo.InvariantCulture),
            })],
            pollSeconds = inWorld.ContainsKey(me) ? WorldPollSeconds : MenuPollSeconds,
        };

        Guid[] Of(string kind) => [.. mine.Where(r => r.Kind == kind).Select(r => r.OtherAccountId)];

        string NameOf(Guid id) => names.GetValueOrDefault(id, "");

        // Whether they are online is between friends.
        FriendDto[] Others(IEnumerable<Guid> ids) => [.. ids
            .Select(id => new FriendDto { accountId = id.ToString(), characterName = NameOf(id) })
            .OrderBy(f => f.characterName, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Who goes in when the leader starts now: everybody who waits in the menu. Null when one of them has not pressed Ready;
    /// for the leader, starting says it. Who is offline or in the world already holds nobody up.
    /// </summary>
    public async Task<Guid[]?> WhoGoesInAsync(
        Guid leader, IReadOnlyCollection<PartyMember> members, CancellationToken cancellationToken)
    {
        var inWorld = await InWorldAsync([.. members.Select(m => m.AccountId)], cancellationToken);
        var waiting = members.Where(m => !inWorld.ContainsKey(m.AccountId) && presence.IsOnline(m.AccountId)).ToList();
        return waiting.All(m => m.Ready || m.AccountId == leader) ? [.. waiting.Select(m => m.AccountId)] : null;
    }

    /// <summary>Somebody who closed the page without a word is not ready any more.</summary>
    private bool IsReady(PartyMember member, Dictionary<Guid, Guid> inWorld) => member.Ready && IsOnline(member.AccountId, inWorld);

    private bool IsOnline(Guid id, Dictionary<Guid, Guid> inWorld) => inWorld.ContainsKey(id) || presence.IsOnline(id);

    /// <summary>The character each of these accounts has in the world. A server that counts as lost has no world any more.</summary>
    private async Task<Dictionary<Guid, Guid>> InWorldAsync(Guid[] ids, CancellationToken cancellationToken)
    {
        var sessions = await (
            from session in db.WorldSessions
            join run in db.GameServerRuns on session.RunId equals run.Id
            where ids.Contains(session.AccountId) && session.EndedAt == null
            select new { session.AccountId, session.CharacterId, run }).AsNoTracking().ToListAsync(cancellationToken);
        return sessions.Where(s => !runs.IsLost(s.run)).ToDictionary(s => s.AccountId, s => s.CharacterId);
    }

    /// <summary>The character somebody plays now (only looked up for friends and the party), else the one selected in their menu.</summary>
    private async Task<Dictionary<Guid, string>> NamesAsync(
        Guid[] ids, Dictionary<Guid, Guid> inWorld, CancellationToken cancellationToken)
    {
        var playing = inWorld.Values.ToArray();
        var found = await (
            from character in db.Characters
            join account in db.Accounts on character.AccountId equals account.Id
            where ids.Contains(account.Id) && (account.SelectedCharacterId == character.Id || playing.Contains(character.Id))
            select new { character.Id, character.AccountId, character.Name }).ToListAsync(cancellationToken);
        return found.GroupBy(c => c.AccountId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(c => inWorld.GetValueOrDefault(g.Key) == c.Id).First().Name);
    }
}
