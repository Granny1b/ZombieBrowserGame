using System.Globalization;
using Game.Api.GameServers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Game.Api.Ops;

/// <summary>
/// Something that needs a look (ADR 022 D7). <paramref name="Key"/> stays the same while the problem lasts, so it is sent
/// once when it starts and once when it ends. <paramref name="Title"/> is all that leaves the machine (to the webhook):
/// never a player's name. <paramref name="Detail"/> and <paramref name="Link"/> are for the dashboard only.
/// </summary>
internal sealed record OpsAlert(string Key, string Level, string Title, string? Detail, string? Link);

internal static class OpsAlertLevels
{
    /// <summary>Players lose something now, or will when nobody acts: a save was refused, a backup is missing.</summary>
    public const string Critical = "critical";

    /// <summary>Not broken yet.</summary>
    public const string Warning = "warning";

    /// <summary>Shown, never sent: a part of the dashboard that is not set up.</summary>
    public const string Info = "info";
}

/// <summary>What the database says, for the alerts: the open runs, and the refusals and crashes of the last day.</summary>
internal sealed record OpsAlertFacts(
    IReadOnlyList<OpsRunRow> OpenRuns, IReadOnlyList<OpsRefusalRow> RecentRefusals, IReadOnlyList<OpsCrashRow> RecentCrashes);

/// <summary>
/// A run that ended with players in it without storing them: the next start of its server closed it. After a clean end (a
/// deploy, a planned restart) the players have left before. <paramref name="At"/> is that next start.
/// </summary>
internal sealed record OpsCrashRow(Guid RunId, string ServerId, DateTimeOffset At, int Players);

/// <summary>
/// One check: the alerts of now, and the starts of the keys that could not be judged this time (the database or a file
/// could not be read, the snapshot is old). An alert already sent under such a key has not ended: nobody could look.
/// </summary>
internal sealed record OpsAlertRound(IReadOnlyList<OpsAlert> Alerts, IReadOnlyList<string> Unjudged);

/// <summary>The rules. No database, no files, no clock of its own, so every rule is tested alone.</summary>
internal static class OpsAlertRules
{
    /// <summary>Services that must always run. A game server must run once it exists.</summary>
    public static readonly string[] RequiredServices = ["postgres", "api", "proxy"];

    public const string DatabaseKey = "api-database";

    /// <summary>These happened, they do not last: sent once, never as ended.</summary>
    public static readonly string[] EventKeys = ["refusal:", CrashKey, EmptyCrashKey];

    private const string CrashKey = "crash:";
    private const string EmptyCrashKey = "crash-empty:"; // of its own, or a crash with players later in that hour is not sent

    /// <summary>A server that is up this long after its container started again has told the API about the new run.</summary>
    private static readonly TimeSpan StartTakes = TimeSpan.FromMinutes(10);

    /// <summary>Every alert of now. <paramref name="facts"/> null = the database could not be read.</summary>
    public static List<OpsAlert> Evaluate(OpsHostState host, OpsAlertFacts? facts, DateTimeOffset now, OpsOptions o)
    {
        var alerts = new List<OpsAlert>();

        if (facts is null)
        {
            alerts.Add(new OpsAlert(
                DatabaseKey,
                OpsAlertLevels.Critical,
                "The API cannot read its database",
                "Lost game servers and refused saves cannot be seen until it can. Look at the postgres container.",
                "#/server"));
            facts = new OpsAlertFacts([], [], []);
        }

        foreach (var run in facts.OpenRuns.Where(r => r.Lost))
        {
            alerts.Add(new OpsAlert(
                $"run-lost:{run.Id}",
                OpsAlertLevels.Critical,
                $"Game server {run.ServerId} has been silent since {Utc(run.LastSeenAt)}",
                "Its players can take their characters to another server. Look at the container and its log.",
                "#/run/" + run.Id));
        }

        foreach (var refusal in facts.RecentRefusals)
        {
            alerts.Add(new OpsAlert(
                $"refusal:{refusal.Id}",
                OpsAlertLevels.Critical,
                $"A save was refused (refusal #{refusal.Id}); that game server stopped saving",
                refusal.Error,
                "#/refusal/" + refusal.Id));
        }

        CrashAlerts(facts.RecentCrashes, host.Host, now, alerts);

        if (!host.Configured)
        {
            alerts.Add(new OpsAlert(
                "host-off", OpsAlertLevels.Info, "The server snapshot is not set up", "Ops:HostDir is empty (infra/README.md 2.4).", "#/server"));
            return Sorted(alerts);
        }

        if (host.Host is not { } snapshot)
        {
            alerts.Add(new OpsAlert("host-missing", OpsAlertLevels.Warning, "There is no server snapshot", host.HostProblem, "#/server"));
        }
        else
        {
            HostAlerts(snapshot, now, o, alerts);
        }

        RestoreAlerts(host, now, o, alerts);
        return Sorted(alerts);
    }

    /// <summary>
    /// The starts of the keys <see cref="Evaluate"/> could not judge with these inputs: their absence says nothing, so an
    /// alert under them that was sent must not be sent as ended.
    /// </summary>
    public static List<string> Unjudged(OpsHostState host, OpsAlertFacts? facts, DateTimeOffset now, OpsOptions o)
    {
        var unjudged = new List<string>();
        if (facts is null)
        {
            unjudged.AddRange(["run-lost:", "refusal:", CrashKey, EmptyCrashKey]);
        }

        if (!host.Configured)
        {
            return unjudged;
        }

        if (host.Host is not { } snapshot)
        {
            unjudged.AddRange(["backup-", "disk:", "memory", "container:", "containers-unknown", "stats:", "slow:", CrashKey, EmptyCrashKey]);
        }
        else if (IsStale(snapshot, now, o))
        {
            unjudged.AddRange(["container:", "containers-unknown", "stats:", "slow:"]);
        }
        else if (snapshot.Containers.Count == 0)
        {
            unjudged.AddRange(["container:", "stats:", "slow:", CrashKey, EmptyCrashKey]);
        }

        if (host.RestoreTest is null)
        {
            unjudged.AddRange(["restore-failed", "restore-old"]);
        }

        return unjudged;
    }

    /// <summary>
    /// A game server that crashed and was started again (Docker does that at once, so nothing else sees it). One alert per
    /// server and hour: a server that crashes every minute is one problem, not sixty. Runs that ended with players in them tell
    /// it best; the container's own count finds the crashes that threw nobody out. An old snapshot is good enough: it happened.
    /// </summary>
    private static void CrashAlerts(IReadOnlyList<OpsCrashRow> runs, OpsHost? host, DateTimeOffset now, List<OpsAlert> alerts)
    {
        var told = new HashSet<string>(StringComparer.Ordinal);
        foreach (var hour in runs.GroupBy(c => CrashKey + HourOf(c.ServerId, c.At)))
        {
            var first = hour.MinBy(c => c.At)!;
            told.Add(hour.Key);
            alerts.Add(new OpsAlert(
                hour.Key,
                OpsAlertLevels.Critical,
                $"Game server {first.ServerId} went down with players in it and started again at {Utc(first.At)}",
                $"{hour.Count()} time(s) in that hour; {hour.Sum(c => c.Players)} player(s) were thrown out and may be up to a minute back. Look at its log.",
                "#/run/" + first.RunId));
        }

        foreach (var container in host?.Containers ?? [])
        {
            if (!IsGameServer(container.Service) || container is not { Restarts: > 0, EndedWell: false, StartedAt: { } at }
                || now - at >= TimeSpan.FromDays(1))
            {
                continue;
            }

            var server = container.Service[(container.Service.IndexOf('-', StringComparison.Ordinal) + 1)..]; // gameserver-1 has the id 1
            var isTold = runs.Any(r => r.ServerId == server && r.At >= at && r.At - at < StartTakes); // maybe in the next hour
            if (!isTold && !told.Contains(CrashKey + HourOf(server, at)))
            {
                alerts.Add(new OpsAlert(
                    EmptyCrashKey + HourOf(server, at),
                    OpsAlertLevels.Warning,
                    $"Game server {server} crashed and was started again at {Utc(at)}",
                    $"Docker has started this container again {container.Restarts} time(s). Look at its log.",
                    "#/server"));
            }
        }

        static string HourOf(string server, DateTimeOffset at) =>
            $"{server}:{at.UtcDateTime.ToString("yyyyMMddHH", CultureInfo.InvariantCulture)}";
    }

    private static bool IsStale(OpsHost host, DateTimeOffset now, OpsOptions o) =>
        now - host.WrittenAt > TimeSpan.FromSeconds(o.SnapshotMaxAgeSeconds);

    private static void HostAlerts(OpsHost host, DateTimeOffset now, OpsOptions o, List<OpsAlert> alerts)
    {
        var age = now - host.WrittenAt;
        var stale = IsStale(host, now, o);
        if (stale)
        {
            alerts.Add(new OpsAlert(
                "host-stale",
                OpsAlertLevels.Warning,
                $"The server snapshot is {Minutes(age)} old",
                "The cron job of ops-snapshot.sh stopped. Containers and game servers are not judged from an old snapshot.",
                "#/server"));
        }

        if (host.Backups.Count == 0)
        {
            alerts.Add(new OpsAlert("backup-none", OpsAlertLevels.Critical, "There is no database backup", null, "#/server"));
        }
        else if (now - host.Backups.Max(b => b.At) is var backupAge && backupAge > TimeSpan.FromHours(o.BackupMaxAgeHours))
        {
            alerts.Add(new OpsAlert(
                "backup-old",
                OpsAlertLevels.Critical,
                $"The newest database backup is {Hours(backupAge)} old",
                "The nightly backup did not run. Look at ~/backups/zombiegrandz/backup.log.",
                "#/server"));
        }

        foreach (var disk in host.Disks.Where(d => d.TotalBytes > 0))
        {
            var free = 100.0 * disk.FreeBytes / disk.TotalBytes;
            if (free < o.DiskFreeMinPercent)
            {
                alerts.Add(new OpsAlert(
                    $"disk:{disk.Path}",
                    OpsAlertLevels.Critical,
                    $"Disk {disk.Path} has only {free.ToString("0", CultureInfo.InvariantCulture)} % free",
                    null,
                    "#/server"));
            }
        }

        if (host.Memory is { TotalBytes: > 0 } memory
            && 100.0 * memory.AvailableBytes / memory.TotalBytes < o.MemoryFreeMinPercent)
        {
            alerts.Add(new OpsAlert(
                "memory",
                OpsAlertLevels.Warning,
                $"Only {(100.0 * memory.AvailableBytes / memory.TotalBytes).ToString("0", CultureInfo.InvariantCulture)} % of the memory is free",
                null,
                "#/server"));
        }

        if (stale)
        {
            return; // what ran a while ago says nothing about now; backups and disks change slowly, so they are kept
        }

        if (host.Containers.Count == 0)
        {
            // docker compose ps failed (the script names it in errors): one warning, not "every container is missing".
            alerts.Add(new OpsAlert(
                "containers-unknown",
                OpsAlertLevels.Warning,
                "The snapshot has no containers: docker compose ps failed",
                string.Join("\n", host.Errors),
                "#/server"));
            return;
        }

        var byService = host.Containers.GroupBy(c => c.Service).ToDictionary(g => g.Key, g => g.First());
        foreach (var service in RequiredServices.Concat(byService.Keys.Where(IsGameServer).Order(StringComparer.Ordinal)))
        {
            if (!byService.TryGetValue(service, out var container) || container.State != "running")
            {
                alerts.Add(new OpsAlert(
                    $"container:{service}",
                    OpsAlertLevels.Critical,
                    $"Container {service} is {(container is null ? "missing" : container.State)}",
                    container?.Status,
                    "#/server"));
            }
            else if (container.Health == "unhealthy")
            {
                alerts.Add(new OpsAlert(
                    $"container:{service}", OpsAlertLevels.Critical, $"Container {service} is unhealthy", container.Status, "#/server"));
            }
        }

        foreach (var stats in host.GameServers)
        {
            if (!byService.TryGetValue(stats.Service, out var container) || container.State != "running")
            {
                continue; // the container alert says it already
            }

            // Against the time of the snapshot, not of now: how late the snapshot is, is host-stale's business.
            if (stats.At is not { } at || host.WrittenAt - at > TimeSpan.FromSeconds(o.StatsMaxAgeSeconds))
            {
                alerts.Add(new OpsAlert(
                    $"stats:{stats.Service}",
                    OpsAlertLevels.Warning,
                    $"{stats.Service} wrote no stats line for {(stats.At is { } seen ? Minutes(host.WrittenAt - seen) : "a while")}",
                    stats.Problem ?? "It may hang. Look at its log.",
                    "#/server"));
            }
            else if (stats.TicksPerS is { } ticks && ticks < o.MinTicksPerSecond)
            {
                alerts.Add(new OpsAlert(
                    $"slow:{stats.Service}",
                    OpsAlertLevels.Warning,
                    $"{stats.Service} runs {ticks.ToString("0.0", CultureInfo.InvariantCulture)} ticks a second, not 30",
                    "It cannot keep up: players feel it as lag.",
                    "#/server"));
            }
        }
    }

    private static void RestoreAlerts(OpsHostState host, DateTimeOffset now, OpsOptions o, List<OpsAlert> alerts)
    {
        if (host.RestoreTest is not { } test)
        {
            alerts.Add(new OpsAlert(
                "restore-none",
                OpsAlertLevels.Warning,
                "No restore test of a backup yet",
                (host.RestoreProblem is null ? "" : host.RestoreProblem + " ") + "restore-test.sh runs weekly once its cron job is installed.",
                "#/server"));
            return;
        }

        if (!test.Ok)
        {
            alerts.Add(new OpsAlert(
                "restore-failed",
                OpsAlertLevels.Critical,
                $"The restore test of {Utc(test.FinishedAt)} failed: the backup may not be usable",
                test.Message,
                "#/server"));
        }
        else if (now - test.FinishedAt is var age && age > TimeSpan.FromDays(o.RestoreTestMaxAgeDays))
        {
            alerts.Add(new OpsAlert(
                "restore-old",
                OpsAlertLevels.Warning,
                $"The last restore test is {(int)age.TotalDays} days old",
                "The weekly cron job of restore-test.sh did not run.",
                "#/server"));
        }
    }

    public static bool IsGameServer(string service) => service.StartsWith("gameserver", StringComparison.Ordinal);

    private static List<OpsAlert> Sorted(List<OpsAlert> alerts) =>
        alerts.OrderBy(a => a.Level switch { OpsAlertLevels.Critical => 0, OpsAlertLevels.Warning => 1, _ => 2 })
            .ThenBy(a => a.Key, StringComparer.Ordinal)
            .ToList();

    private static string Utc(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    private static string Minutes(TimeSpan span) => $"{Math.Max(1, (int)span.TotalMinutes)} min";

    private static string Hours(TimeSpan span) => $"{(int)span.TotalHours} h";
}

/// <summary>The alerts of now: the database facts and the files. Scoped, like <see cref="OpsReader"/>.</summary>
internal sealed partial class OpsAlertSource(
    OpsReader reader, OpsHostReader host, ServerStatusStore statuses, RequestTimeStore routes,
    IOptionsMonitor<OpsOptions> options, TimeProvider time, ILogger<OpsAlertSource> log)
{
    public const int MaxRefusals = 20;
    public const int MaxCrashes = 100;

    /// <summary>For a caller already inside <see cref="OpsReader.ReadAsync{T}"/> (the overview, which needs the database anyway).</summary>
    public async Task<IReadOnlyList<OpsAlert>> EvaluateAsync(CancellationToken ct) =>
        OpsAlertRules.Evaluate(host.Read(), await reader.AlertFactsAsync(ct), time.GetUtcNow(), options.CurrentValue);

    /// <summary>On its own, for the sender: the files are judged even when the database cannot be read.</summary>
    public async Task<OpsAlertRound> CurrentAsync(CancellationToken ct)
    {
        var state = host.Read();
        var facts = await FactsAsync(ct);
        var now = time.GetUtcNow();
        var o = options.CurrentValue;
        return new OpsAlertRound(OpsAlertRules.Evaluate(state, facts, now, o), OpsAlertRules.Unjudged(state, facts, now, o));
    }

    /// <summary>On its own: the server page, which works without the database (that is when it is needed most).</summary>
    public async Task<OpsHostView> HostViewAsync(CancellationToken ct)
    {
        var state = host.Read();
        var facts = await FactsAsync(ct);
        var now = time.GetUtcNow();
        var alerts = OpsAlertRules.Evaluate(state, facts, now, options.CurrentValue);
        var o = options.CurrentValue;
        return new OpsHostView(
            now,
            state.Configured,
            state.Host,
            state.HostProblem,
            state.RestoreTest,
            state.RestoreProblem,
            alerts,
            new OpsLimits(o.DiskFreeMinPercent, o.MemoryFreeMinPercent, o.MinTicksPerSecond),
            statuses.Read(),
            routes.Read());
    }

    /// <summary>The database facts in one read-only transaction; null when they cannot be read (any reason: it is down, slow, ...).</summary>
    private async Task<OpsAlertFacts?> FactsAsync(CancellationToken ct)
    {
        try
        {
            return await reader.ReadAsync(reader.AlertFactsAsync, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogFactsFailed(log, e.GetType().Name);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The alerts could not read the database: {Error}")]
    private static partial void LogFactsFailed(ILogger logger, string error);
}
