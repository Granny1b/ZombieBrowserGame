namespace Game.Api.Http;

/// <summary>
/// So many per key in a window that begins with the key's first one. Not the framework's fixed window: that one always names
/// the whole window as the wait, never what is left of it, and the menu tells the wait to the player.
/// </summary>
internal sealed class WindowLimiter(int permits, TimeSpan window, TimeProvider time)
{
    private readonly int _permits = Math.Max(1, permits);
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (DateTimeOffset Start, int Count)> _windows = new(StringComparer.Ordinal);
    private DateTimeOffset _swept = time.GetUtcNow();

    /// <summary>Counts one. Null = go on, else how long until there is room again.</summary>
    public TimeSpan? Take(string key) => Look(key, 1);

    /// <summary>The same without counting.</summary>
    public TimeSpan? Peek(string key) => Look(key, 0);

    private TimeSpan? Look(string key, int count)
    {
        lock (_gate)
        {
            var now = time.GetUtcNow(); // in here: an earlier reading that gets in later would look like a clock set back
            Sweep(now);
            var entry = _windows.TryGetValue(key, out var known) && !IsOver(known.Start, now) ? known : (Start: now, Count: 0);
            if (entry.Count >= _permits)
            {
                return entry.Start + window - now;
            }

            if (count > 0)
            {
                _windows[key] = (entry.Start, entry.Count + count);
            }

            return null;
        }
    }

    // A clock that was set back must not make anybody wait longer.
    private bool IsOver(DateTimeOffset start, DateTimeOffset now) => now - start >= window || now < start;

    /// <summary>Once per window, so that addresses seen once are not kept for ever.</summary>
    private void Sweep(DateTimeOffset now)
    {
        if (!IsOver(_swept, now))
        {
            return;
        }

        _swept = now;
        foreach (var (key, entry) in _windows)
        {
            if (IsOver(entry.Start, now))
            {
                _windows.Remove(key);
            }
        }
    }
}
