using System.Collections.Concurrent;
using Game.Contracts.Api;

namespace Game.Api.Ops;

/// <summary>How long the API's answers take, per route, for the dashboard (ADR 036). In memory only.</summary>
internal static class RequestTimes
{
    /// <summary>
    /// Who hangs up after this long has waited in vain: an answer takes milliseconds. Well below the 10 s after which the game and
    /// the game server give up (ApiHttp.TimeoutSeconds): their clock starts earlier than ours, with the connection.
    /// </summary>
    internal static readonly TimeSpan LongWait = TimeSpan.FromSeconds(5);

    /// <summary>The same for a bug report, which the game gives 60 s: a slow line needs most of them for the picture alone.</summary>
    internal static readonly TimeSpan LongReportWait = TimeSpan.FromSeconds(55);

    internal const string ReportRoute = "POST " + ApiRoutes.Reports;

    /// <summary>Before every route, so it sees each answer once.</summary>
    public static void UseRequestTimes(this WebApplication app)
    {
        var store = app.Services.GetRequiredService<RequestTimeStore>();
        var time = app.Services.GetRequiredService<TimeProvider>();
        app.Use((http, next) => MeasureAsync(http, next, store, time));
    }

    internal static async Task MeasureAsync(HttpContext http, RequestDelegate next, RequestTimeStore store, TimeProvider time)
    {
        const long StillThere = long.MinValue;
        var start = time.GetTimestamp();
        var goneAt = StillThere;
        // When the caller hung up, not when the work ended: not every route stops at once.
        using var watch = http.RequestAborted.Register(() => Volatile.Write(ref goneAt, time.GetTimestamp()));
        var failed = true; // an exception that gets this far becomes a 500 further out
        try
        {
            await next(http);
            failed = http.Response.StatusCode >= 500;
        }
        finally
        {
            var end = time.GetTimestamp();
            var route = NameOf(http.GetEndpoint());
            if (!http.RequestAborted.IsCancellationRequested)
            {
                store.Add(route, time.GetElapsedTime(start, end), failed);
            }
            else
            {
                // A page that was closed says nothing about how fast the answer would have been. Who waited long and got nothing does,
                // whatever became of the work.
                var gone = Volatile.Read(ref goneAt);
                if (IsLongWait(route, time.GetElapsedTime(start, gone == StillThere ? end : gone)))
                {
                    store.Add(route, time.GetElapsedTime(start, end), failed: true);
                }
            }
        }
    }

    private static bool IsLongWait(string route, TimeSpan waited) => waited >= (route == ReportRoute ? LongReportWait : LongWait);

    /// <summary>
    /// The method and the route as they are written in the code, never as they were asked for: an address has ids in it, "gEt"
    /// reaches a GET route too, and a stranger could fill the memory with new ones.
    /// </summary>
    private static string NameOf(Endpoint? endpoint) =>
        endpoint is RouteEndpoint { RoutePattern.RawText: { } route }
            ? $"{(endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is [var method, ..] ? method : "any")} {route}"
            : RequestTimeStore.NoRoute;
}

/// <summary>What the dashboard shows of one route: the last 24 hours, and the last hour or two of them.</summary>
internal sealed record RouteTimes(string Route, RouteTime Day, RouteTime Hour);

/// <param name="Answers">How many.</param>
/// <param name="P50Ms">Half of them were faster than this (to about a quarter exact).</param>
/// <param name="P99Ms">99 of 100 were faster than this.</param>
/// <param name="MaxMs">The slowest.</param>
/// <param name="Failed">Answered with a 500 or higher, or not before the caller gave up after a long wait.</param>
internal sealed record RouteTime(long Answers, double P50Ms, double P99Ms, double MaxMs, long Failed);

/// <summary>Counts per route and hour, in steps that grow by a quarter: 0.1 ms to about 100 s.</summary>
internal sealed class RequestTimeStore(TimeProvider time)
{
    public const string NoRoute = "(no such route)";
    private const int Hours = 24;
    private const int Steps = 64;
    private const double FirstMs = 0.1;
    private const double Growth = 1.25;

    private readonly ConcurrentDictionary<string, Hour[]> _routes = new(StringComparer.Ordinal);

    private sealed class Hour
    {
        public long Number = -1;
        public readonly int[] Counts = new int[Steps];
        public double MaxMs;
        public long Failed;
    }

    private long Now => time.GetUtcNow().ToUnixTimeSeconds() / 3600;

    public void Add(string route, TimeSpan took, bool failed)
    {
        var hours = _routes.GetOrAdd(route, _ => Enumerable.Range(0, Hours).Select(_ => new Hour()).ToArray());
        var now = Now;
        var ms = took.TotalMilliseconds;
        lock (hours)
        {
            var hour = hours[now % Hours];
            if (hour.Number != now)
            {
                hour.Number = now;
                Array.Clear(hour.Counts);
                hour.MaxMs = 0;
                hour.Failed = 0;
            }

            hour.Counts[StepOf(ms)]++;
            hour.MaxMs = Math.Max(hour.MaxMs, ms);
            hour.Failed += failed ? 1 : 0;
        }
    }

    /// <summary>Slowest first (by the 99th of 100 in the last day).</summary>
    public List<RouteTimes> Read()
    {
        var now = Now;
        var all = new List<RouteTimes>();
        foreach (var (route, hours) in _routes)
        {
            lock (hours)
            {
                var day = Sum(hours, now - Hours + 1);
                if (day.Answers > 0)
                {
                    all.Add(new RouteTimes(route, day, Sum(hours, now - 1)));
                }
            }
        }

        return all.OrderByDescending(r => r.Day.P99Ms).ThenBy(r => r.Route, StringComparer.Ordinal).ToList();
    }

    private static int StepOf(double ms) =>
        ms <= FirstMs ? 0 : Math.Min(Steps - 1, (int)Math.Ceiling(Math.Log(ms / FirstMs, Growth)));

    private static RouteTime Sum(Hour[] hours, long from)
    {
        var counts = new long[Steps];
        double max = 0;
        long failed = 0, answers = 0;
        foreach (var hour in hours.Where(h => h.Number >= from))
        {
            for (var i = 0; i < Steps; i++)
            {
                counts[i] += hour.Counts[i];
                answers += hour.Counts[i];
            }

            max = Math.Max(max, hour.MaxMs);
            failed += hour.Failed;
        }

        double At(double share)
        {
            var wanted = (long)Math.Ceiling(answers * share);
            long seen = 0;
            for (var i = 0; i < Steps; i++)
            {
                seen += counts[i];
                if (seen >= wanted && seen > 0)
                {
                    return Math.Round(Math.Min(max, FirstMs * Math.Pow(Growth, i)), 1);
                }
            }

            return 0;
        }

        return new RouteTime(answers, At(0.5), At(0.99), Math.Round(max, 1), failed);
    }
}
