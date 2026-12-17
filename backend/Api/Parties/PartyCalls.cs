using System.Collections.Concurrent;

namespace Game.Api.Parties;

/// <summary>
/// Who is to go in now, because their party has started (ADR 019). In memory only: after a restart of the API a member
/// presses a button instead.
/// <para>
/// Changed only by who holds the lock on the party, before the transaction ends. So a call and an answer to it cannot
/// overtake each other, and a start that fails after all calls nobody: its number was never stored. (A join ends a call
/// without that lock, after it is stored; so a start looks once more who is in the world after it has called.)
/// </para>
/// </summary>
internal sealed class PartyCalls(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<Guid, Call> _calls = new();

    public void Start(Guid partyId, int startNo, IEnumerable<Guid> accounts)
    {
        var now = time.GetUtcNow();
        foreach (var old in _calls.Where(c => c.Value.Until <= now))
        {
            _calls.TryRemove(old); // only if it is still the old one
        }

        foreach (var account in accounts)
        {
            _calls[account] = new Call(partyId, startNo, now + Lifetime);
        }
    }

    /// <summary>The account has said something newer, has gone in, or is out of the party.</summary>
    public void End(Guid account) => _calls.TryRemove(account, out _);

    /// <param name="account">Who asks.</param>
    /// <param name="partyId">Its party.</param>
    /// <param name="startNo">The number of the party's last start.</param>
    public bool IsCalled(Guid account, Guid partyId, int startNo) =>
        _calls.TryGetValue(account, out var call) && call.PartyId == partyId && call.StartNo == startNo && time.GetUtcNow() < call.Until;

    /// <summary>How many are remembered.</summary>
    internal int Count => _calls.Count;

    private sealed record Call(Guid PartyId, int StartNo, DateTimeOffset Until);
}
