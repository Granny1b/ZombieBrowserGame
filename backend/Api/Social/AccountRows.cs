using Game.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Game.Api.Social;

/// <summary>
/// Locks for everything about friends and parties (ADR 019). Order: party rows by id, then account rows by id; never a game
/// server's run or a join ticket. Two requests that touch the same account or party then run one after the other.
/// </summary>
internal static class AccountRows
{
    /// <summary>
    /// Locks these accounts until the end of the transaction and gives the ids of those that exist. The weaker lock on purpose:
    /// other transactions may go on pointing at the accounts (foreign keys), and a join, which takes the strong one, waits.
    /// </summary>
    public static async Task<HashSet<Guid>> LockAsync(AppDbContext db, Guid[] ids, CancellationToken cancellationToken) =>
        [.. await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM accounts WHERE id = ANY({ids}) ORDER BY id FOR NO KEY UPDATE")
            .ToListAsync(cancellationToken)];

    public static Task<bool> HasBlockAsync(AppDbContext db, Guid one, Guid two, CancellationToken cancellationToken) =>
        db.AccountRelations.AnyAsync(r => r.Kind == RelationKinds.Blocked
            && ((r.AccountId == one && r.OtherAccountId == two) || (r.AccountId == two && r.OtherAccountId == one)), cancellationToken);
}
