using Game.Api.Accounts;
using Game.Api.Data;
using Game.Contracts.Common;
using Microsoft.EntityFrameworkCore;

namespace Game.Api.Social;

/// <summary>
/// Friends and blocks (ADR 019). Each method locks both accounts first, so whatever two players do to each other at the same
/// moment happens one after the other. They give null when it is done (or was already), else an error code.
/// </summary>
internal sealed class FriendService(AppDbContext db, TimeProvider time)
{
    public const int MaxFriends = 100;

    /// <summary>Most requests of one account that wait for an answer, and most that one account is shown.</summary>
    public const int MaxSent = 50;

    public const int MaxBlocked = 500;

    public async Task<string?> RequestAsync(Guid me, string characterName, CancellationToken cancellationToken)
    {
        var key = Names.KeyOf(characterName);
        var other = await db.Characters.Where(c => c.NameKey == key).Select(c => (Guid?)c.AccountId).SingleOrDefaultAsync(cancellationToken);
        return other is { } id
            ? await ChangeAsync(me, id, () => RequestAsync(me, id, cancellationToken), cancellationToken)
            : ApiErrorCodes.UnknownPlayer;
    }

    private async Task<string?> RequestAsync(Guid me, Guid other, CancellationToken cancellationToken)
    {
        // The other one has to see who is asking.
        if (!await db.Accounts.AnyAsync(a => a.Id == me && a.SelectedCharacterId != null, cancellationToken))
        {
            return ApiErrorCodes.UnknownCharacter;
        }

        if (await AccountRows.HasBlockAsync(db, me, other, cancellationToken))
        {
            return ApiErrorCodes.Blocked;
        }

        if (await KindAsync(me, other, cancellationToken) is not null)
        {
            return null; // friends, or asked before
        }

        // Both want it: that is an answer.
        if (await KindAsync(other, me, cancellationToken) == RelationKinds.Requested)
        {
            return await BefriendAsync(me, other, cancellationToken);
        }

        if (await IsFullAsync(me, RelationKinds.Requested, MaxSent, cancellationToken)
            || await IsFullAsync(me, RelationKinds.Friend, MaxFriends, cancellationToken))
        {
            return ApiErrorCodes.NotAllowed;
        }

        Add(me, other, RelationKinds.Requested);
        return null;
    }

    public Task<string?> AnswerAsync(Guid me, Guid other, bool accept, CancellationToken cancellationToken) =>
        ChangeAsync(me, other, async () =>
        {
            if (await KindAsync(other, me, cancellationToken) == RelationKinds.Requested)
            {
                if (accept)
                {
                    return await BefriendAsync(me, other, cancellationToken);
                }

                await RemoveAsync(other, me, cancellationToken);
                return null;
            }

            // Nothing to answer: fine when it already is as wished (a repeated answer), else the request was taken back.
            return !accept || await KindAsync(me, other, cancellationToken) == RelationKinds.Friend ? null : ApiErrorCodes.UnknownPlayer;
        }, cancellationToken);

    /// <summary>Ends a friendship or takes back an own request, and blocks when asked to. Invitations between the two go with it.</summary>
    public Task<string?> EndAsync(Guid me, Guid other, bool isBlock, CancellationToken cancellationToken) =>
        ChangeAsync(me, other, async () =>
        {
            var kind = await KindAsync(me, other, cancellationToken);
            if (isBlock && kind != RelationKinds.Blocked
                && await IsFullAsync(me, RelationKinds.Blocked, MaxBlocked, cancellationToken))
            {
                return ApiErrorCodes.NotAllowed;
            }

            if (!isBlock && kind is null or RelationKinds.Blocked)
            {
                return null;
            }

            await RemoveAsync(me, other, cancellationToken);
            if (kind == RelationKinds.Friend || isBlock)
            {
                // Not the other one's block: that one is theirs.
                await db.AccountRelations
                    .Where(r => r.AccountId == other && r.OtherAccountId == me && r.Kind != RelationKinds.Blocked)
                    .ExecuteDeleteAsync(cancellationToken);
                await db.PartyInvites.Where(i =>
                        (i.AccountId == me && i.InvitedBy == other) || (i.AccountId == other && i.InvitedBy == me))
                    .ExecuteDeleteAsync(cancellationToken);
            }

            if (isBlock)
            {
                Add(me, other, RelationKinds.Blocked);
            }

            return null;
        }, cancellationToken);

    public Task<string?> UnblockAsync(Guid me, Guid other, CancellationToken cancellationToken) =>
        ChangeAsync(me, other, async () =>
        {
            if (await KindAsync(me, other, cancellationToken) == RelationKinds.Blocked)
            {
                await RemoveAsync(me, other, cancellationToken);
            }

            return null;
        }, cancellationToken);

    private async Task<string?> ChangeAsync(Guid me, Guid other, Func<Task<string?>> change, CancellationToken cancellationToken)
    {
        if (me == other)
        {
            return ApiErrorCodes.NotAllowed;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!(await AccountRows.LockAsync(db, [me, other], cancellationToken)).Contains(other))
        {
            return ApiErrorCodes.UnknownPlayer;
        }

        if (await change() is { } code)
        {
            return code;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    private Task<string?> KindAsync(Guid from, Guid to, CancellationToken cancellationToken) =>
        db.AccountRelations.Where(r => r.AccountId == from && r.OtherAccountId == to).Select(r => r.Kind)
            .SingleOrDefaultAsync(cancellationToken)!;

    private async Task<bool> IsFullAsync(Guid account, string kind, int max, CancellationToken cancellationToken) =>
        await db.AccountRelations.CountAsync(r => r.AccountId == account && r.Kind == kind, cancellationToken) >= max;

    /// <summary>The other one has asked.</summary>
    private async Task<string?> BefriendAsync(Guid me, Guid other, CancellationToken cancellationToken)
    {
        if (await IsFullAsync(me, RelationKinds.Friend, MaxFriends, cancellationToken)
            || await IsFullAsync(other, RelationKinds.Friend, MaxFriends, cancellationToken))
        {
            return ApiErrorCodes.NotAllowed;
        }

        await RemoveAsync(other, me, cancellationToken);
        Add(me, other, RelationKinds.Friend);
        Add(other, me, RelationKinds.Friend);
        return null;
    }

    private Task<int> RemoveAsync(Guid from, Guid to, CancellationToken cancellationToken) =>
        db.AccountRelations.Where(r => r.AccountId == from && r.OtherAccountId == to).ExecuteDeleteAsync(cancellationToken);

    private void Add(Guid from, Guid to, string kind) => db.AccountRelations.Add(new AccountRelation
    {
        AccountId = from, OtherAccountId = to, Kind = kind, CreatedAt = time.GetUtcNow(),
    });
}
