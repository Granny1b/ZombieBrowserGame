using System.Collections.Concurrent;

namespace Game.Api.Auth;

/// <summary>
/// Which accounts were heard from lately (ADR 019). In memory only: after a restart everybody is offline until their next
/// request, a few seconds later.
/// </summary>
internal sealed class Presence(TimeProvider time)
{
    /// <summary>The menu asks every 3 seconds and the game every 5, so this forgives a few lost requests.</summary>
    public static readonly TimeSpan OnlineFor = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<Guid, long> _lastSeen = new();
    private long _nextCleaning;

    public void Seen(Guid accountId)
    {
        var now = time.GetUtcNow().UtcTicks;
        _lastSeen[accountId] = now;

        // Now and then out with the old ones, by one request at a time.
        var next = Interlocked.Read(ref _nextCleaning);
        if (now >= next && Interlocked.CompareExchange(ref _nextCleaning, now + TimeSpan.TicksPerMinute, next) == next)
        {
            foreach (var entry in _lastSeen.Where(e => now - e.Value > OnlineFor.Ticks))
            {
                _lastSeen.TryRemove(entry); // only if it was not seen again meanwhile
            }
        }
    }

    public bool IsOnline(Guid accountId) =>
        _lastSeen.TryGetValue(accountId, out var seen) && time.GetUtcNow().UtcTicks - seen <= OnlineFor.Ticks;

    /// <summary>How many are remembered.</summary>
    internal int Count => _lastSeen.Count;
}
