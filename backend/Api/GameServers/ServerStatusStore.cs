using Game.Contracts.GameServer;

namespace Game.Api.GameServers;

/// <summary>
/// A day of every game server's own numbers, in memory only (ADR 036): an API that starts again starts with empty curves.
/// Two minutes make one point, which keeps the worst of them, so that a short trouble stays visible.
/// </summary>
internal sealed class ServerStatusStore(TimeProvider time)
{
    public const int PointSeconds = 120;
    public const int Points = 24 * 3600 / PointSeconds;

    /// <summary>More server ids than this: the one that was silent for longest is forgotten.</summary>
    public const int MaxServers = 16;

    private readonly object _lock = new();
    private readonly Dictionary<string, Day> _days = [];

    /// <summary>Two minutes of one server. <paramref name="Slot"/> = seconds since 1970 / <see cref="PointSeconds"/>.</summary>
    private readonly record struct Point(
        long Slot, int Players, int Zombies, float TicksPerSecond, float TickP99Ms, float TickMaxMs,
        float KilobytesIn, float KilobytesOut, int Statuses, int MemoryMb, int JournalWaiting);

    private sealed class Day
    {
        public readonly Point[] Ring = new Point[Points];
        public ServerStatusRequest Last = new();
        public DateTimeOffset LastAt;
    }

    public static bool IsSane(ServerStatusRequest s)
    {
        ReadOnlySpan<float> numbers =
        [
            s.players, s.places, s.zombies, s.seconds, s.ticksPerSecond, s.tickP50Ms, s.tickP99Ms, s.tickMaxMs,
            s.kilobytesInPerSecond, s.kilobytesOutPerSecond, s.memoryMb, s.journalWaiting,
        ];
        foreach (var number in numbers)
        {
            if (!(number is >= 0 and < 1e9f)) // also NaN
            {
                return false;
            }
        }

        return true;
    }

    public void Add(string serverId, ServerStatusRequest status)
    {
        var now = time.GetUtcNow();
        lock (_lock)
        {
            if (!_days.TryGetValue(serverId, out var day))
            {
                if (_days.Count >= MaxServers)
                {
                    _days.Remove(_days.MinBy(d => d.Value.LastAt).Key);
                }

                _days[serverId] = day = new Day();
            }

            day.Last = status;
            day.LastAt = now;
            var slot = now.ToUnixTimeSeconds() / PointSeconds;
            ref var point = ref day.Ring[slot % Points];
            var old = point.Slot == slot ? point : new Point(slot, 0, 0, float.MaxValue, 0, 0, 0, 0, 0, 0, 0);
            var n = old.Statuses;
            point = new Point(
                slot,
                Math.Max(old.Players, status.players),
                Math.Max(old.Zombies, status.zombies),
                Math.Min(old.TicksPerSecond, status.ticksPerSecond),
                Math.Max(old.TickP99Ms, status.tickP99Ms),
                Math.Max(old.TickMaxMs, status.tickMaxMs),
                (old.KilobytesIn * n + status.kilobytesInPerSecond) / (n + 1), // traffic: the mean
                (old.KilobytesOut * n + status.kilobytesOutPerSecond) / (n + 1),
                n + 1,
                Math.Max(old.MemoryMb, status.memoryMb),
                Math.Max(old.JournalWaiting, status.journalWaiting));
        }
    }

    /// <summary>Every server heard from within a day, by id. The time a point stands for is <c>From + index * PointSeconds</c>.</summary>
    public List<ServerDay> Read()
    {
        var now = time.GetUtcNow();
        var newest = now.ToUnixTimeSeconds() / PointSeconds;
        var oldest = newest - Points + 1;
        lock (_lock)
        {
            return _days.Where(d => now - d.Value.LastAt < TimeSpan.FromDays(1))
                .OrderBy(d => d.Key.Length).ThenBy(d => d.Key, StringComparer.Ordinal)
                .Select(d =>
                {
                    var (id, day) = d;
                    double?[] Curve(Func<Point, double> number, int digits = 0)
                    {
                        var curve = new double?[Points];
                        for (var i = 0; i < Points; i++)
                        {
                            var point = day.Ring[(oldest + i) % Points];
                            curve[i] = point.Slot == oldest + i ? Math.Round(number(point), digits) : null;
                        }

                        return curve;
                    }

                    return new ServerDay(
                        id,
                        day.LastAt,
                        day.Last.players,
                        day.Last.places,
                        day.Last.zombies,
                        Math.Round(day.Last.ticksPerSecond, 1),
                        Math.Round(day.Last.tickP50Ms, 1),
                        Math.Round(day.Last.tickP99Ms, 1),
                        Math.Round(day.Last.tickMaxMs, 1),
                        Math.Round(day.Last.kilobytesInPerSecond, 1),
                        Math.Round(day.Last.kilobytesOutPerSecond, 1),
                        day.Last.memoryMb,
                        day.Last.journalWaiting,
                        DateTimeOffset.FromUnixTimeSeconds(oldest * PointSeconds),
                        PointSeconds,
                        new ServerCurves(
                            Curve(p => p.Players),
                            Curve(p => p.Zombies),
                            Curve(p => p.TicksPerSecond, 1),
                            Curve(p => p.TickP99Ms, 1),
                            Curve(p => p.TickMaxMs, 1),
                            Curve(p => p.KilobytesIn, 1),
                            Curve(p => p.KilobytesOut, 1),
                            Curve(p => p.MemoryMb),
                            Curve(p => p.JournalWaiting)));
                })
                .ToList();
        }
    }
}

/// <summary>One server on the dashboard: its last status, and its day.</summary>
internal sealed record ServerDay(
    string ServerId, DateTimeOffset At, int Players, int Places, int Zombies, double TicksPerSecond,
    double TickP50Ms, double TickP99Ms, double TickMaxMs, double KilobytesIn, double KilobytesOut, int MemoryMb, int JournalWaiting,
    DateTimeOffset From, int PointSeconds, ServerCurves Curves);

/// <summary>One number per point, null where the server said nothing. The worst of the two minutes; traffic is their mean.</summary>
internal sealed record ServerCurves(
    double?[] Players, double?[] Zombies, double?[] TicksPerSecond, double?[] TickP99Ms, double?[] TickMaxMs,
    double?[] KilobytesIn, double?[] KilobytesOut, double?[] MemoryMb, double?[] JournalWaiting);
