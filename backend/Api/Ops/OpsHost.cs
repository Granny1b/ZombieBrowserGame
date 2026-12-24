using System.Text.Json;
using Game.Api.GameServers;
using Microsoft.Extensions.Options;

namespace Game.Api.Ops;

// The server's own facts (ADR 022 D6): infra/scripts/ops-snapshot.sh writes host.json once a minute and
// infra/scripts/restore-test.sh writes restore-test.json once a week, into a folder the API sees read-only. The API never
// asks Docker or the machine itself: it reads these two files, and believes nothing in them it does not check.

/// <summary>What <c>host.json</c> holds (version 1). Only the API reads it, so it is not a contract.</summary>
internal sealed record OpsHostFile(
    int Version,
    DateTimeOffset WrittenAt,
    long UptimeSeconds,
    int Cpus,
    double[]? Load,
    OpsMemory? Memory,
    OpsDisk[]? Disks,
    OpsContainer[]? Containers,
    OpsReleases? Releases,
    OpsBackup[]? Backups,
    OpsGameServerFile[]? GameServers,
    string[]? Errors);

/// <summary>The newest stats line of one game-server container, as the container logged it.</summary>
internal sealed record OpsGameServerFile(string Service, DateTimeOffset? StatsAt, string? StatsLine);

internal sealed record OpsMemory(long TotalBytes, long AvailableBytes);

internal sealed record OpsDisk(string Path, long TotalBytes, long FreeBytes);

/// <summary>
/// A container of the compose project. <paramref name="Health"/> is empty when it has no health check. Only for a game server
/// that Docker has started again in the last day: how often since the container was made, when last, and whether the server
/// had said that everything is stored right before (<paramref name="EndedWell"/>: a planned restart, not a crash).
/// </summary>
internal sealed record OpsContainer(
    string Service, string State, string? Health, string? Status, int Restarts = 0, DateTimeOffset? StartedAt = null, bool EndedWell = false);

internal sealed record OpsReleases(string? Current, string? Previous, string[]? All);

internal sealed record OpsBackup(string Name, long Bytes, DateTimeOffset At);

/// <summary>What <c>restore-test.json</c> holds (version 1).</summary>
internal sealed record OpsRestoreTest(
    int Version,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    bool Ok,
    string? Backup,
    string? LastMigration,
    int Tables,
    string? Message);

/// <summary>
/// The numbers the dashboard shows from a stats line. Only these: the line also has every player's position, which the
/// dashboard never shows (ADR 022, "Never").
/// </summary>
internal sealed record OpsGameServerStats(
    string Service,
    DateTimeOffset? At,
    string? Problem,
    string? ServerId,
    double? UptimeS,
    int? Clients,
    int? Players,
    int? Dummies,
    int? Objects,
    double? TicksPerS,
    double? TickP50Ms,
    double? TickP99Ms,
    double? TickMaxMs,
    double? InBps,
    double? OutBps,
    double? MonoUsedMB,
    double? UnityReservedMB);

/// <summary>The snapshot as the dashboard shows it.</summary>
internal sealed record OpsHost(
    DateTimeOffset WrittenAt,
    long UptimeSeconds,
    int Cpus,
    IReadOnlyList<double> Load,
    OpsMemory? Memory,
    IReadOnlyList<OpsDisk> Disks,
    IReadOnlyList<OpsContainer> Containers,
    OpsReleases? Releases,
    IReadOnlyList<OpsBackup> Backups,
    IReadOnlyList<OpsGameServerStats> GameServers,
    IReadOnlyList<string> Errors);

/// <summary>
/// Both files as read just now. <paramref name="Configured"/> false = <c>Ops:HostDir</c> is empty. A problem says why a file
/// could not be used (missing, too big, not version 1, not JSON).
/// </summary>
internal sealed record OpsHostState(
    bool Configured,
    OpsHost? Host,
    string? HostProblem,
    OpsRestoreTest? RestoreTest,
    string? RestoreProblem);

/// <summary>
/// The server page: the snapshot, every alert, the limits the alerts use (so the page colours the same way), and from the
/// API's memory (ADR 036) what the game servers said about themselves and how long answers take.
/// </summary>
internal sealed record OpsHostView(
    DateTimeOffset ServerTime,
    bool Configured,
    OpsHost? Host,
    string? HostProblem,
    OpsRestoreTest? RestoreTest,
    string? RestoreProblem,
    IReadOnlyList<OpsAlert> Alerts,
    OpsLimits Limits,
    IReadOnlyList<ServerDay> Servers,
    IReadOnlyList<RouteTimes> Routes);

internal sealed record OpsLimits(int DiskFreeMinPercent, int MemoryFreeMinPercent, int MinTicksPerSecond);

/// <summary>Reads the two files. Singleton: it keeps nothing between calls.</summary>
internal sealed class OpsHostReader(IOptionsMonitor<OpsOptions> options)
{
    public const string HostFile = "host.json";
    public const string RestoreTestFile = "restore-test.json";
    public const int MaxFileBytes = 1024 * 1024;
    public const int MaxStatsLineChars = 256 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public OpsHostState Read()
    {
        var dir = options.CurrentValue.HostDir;
        if (string.IsNullOrWhiteSpace(dir))
        {
            return new OpsHostState(false, null, null, null, null);
        }

        var (hostFile, hostProblem) = Load<OpsHostFile>(Path.Combine(dir, HostFile));
        var (restore, restoreProblem) = Load<OpsRestoreTest>(Path.Combine(dir, RestoreTestFile));
        if (hostFile is { Version: not 1 } wrongHost)
        {
            (hostFile, hostProblem) = (null, $"{HostFile} is version {wrongHost.Version}, this API reads version 1.");
        }

        if (restore is { Version: not 1 } wrongRestore)
        {
            (restore, restoreProblem) = (null, $"{RestoreTestFile} is version {wrongRestore.Version}, this API reads version 1.");
        }

        OpsHost? host = null;
        if (hostFile is not null)
        {
            try
            {
                host = ToHost(hostFile);
            }
            catch (Exception e) when (e is NullReferenceException or ArgumentException or InvalidOperationException)
            {
                hostProblem = $"{HostFile} has content this API cannot use ({e.GetType().Name}).";
            }
        }

        return new OpsHostState(true, host, hostProblem, restore, restoreProblem);
    }

    private static (T? Value, string? Problem) Load<T>(string path)
        where T : class
    {
        var name = Path.GetFileName(path);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return (null, $"There is no {name} yet.");
            }

            if (info.Length > MaxFileBytes)
            {
                return (null, $"{name} is bigger than {MaxFileBytes / 1024} KB.");
            }

            var value = JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), Json);
            return value is null ? (null, $"{name} is empty.") : (value, null);
        }
        catch (JsonException)
        {
            return (null, $"{name} is not the expected JSON.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, $"{name} cannot be read ({e.GetType().Name}).");
        }
    }

    /// <summary>
    /// The file as the dashboard shows it. System.Text.Json does not enforce the records' nullability, so every list drops
    /// what is null or has no name: one bad entry must not take the page or the alerts down.
    /// </summary>
    private static OpsHost ToHost(OpsHostFile file) => new(
        file.WrittenAt,
        file.UptimeSeconds,
        file.Cpus,
        file.Load?.Take(3).ToList() ?? [],
        file.Memory,
        file.Disks?.Where(d => d is { Path: not null }).Take(10).ToList() ?? [],
        file.Containers?.Where(c => c is { Service: not null }).Select(c => c with { State = c.State ?? "unknown" }).Take(50).ToList() ?? [],
        file.Releases is { } releases ? releases with { All = releases.All?.Where(r => r is not null).Take(20).ToArray() } : null,
        file.Backups?.Where(b => b is { Name: not null }).OrderByDescending(b => b.At).Take(60).ToList() ?? [],
        file.GameServers?.Where(g => g is { Service: not null }).Take(10).Select(Stats).ToList() ?? [],
        file.Errors?.Where(e => e is not null).Take(20).ToList() ?? []);

    /// <summary>Picks the numbers out of one stats line. A line that is not what the game server writes is a problem, not an error.</summary>
    internal static OpsGameServerStats Stats(OpsGameServerFile file)
    {
        var none = new OpsGameServerStats(
            file.Service, file.StatsAt, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null);
        if (string.IsNullOrEmpty(file.StatsLine))
        {
            return none with { Problem = "No stats line in the last minutes." };
        }

        if (file.StatsLine.Length > MaxStatsLineChars)
        {
            return none with { Problem = "The stats line is too long." };
        }

        try
        {
            using var document = JsonDocument.Parse(file.StatsLine);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "type") != "server-stats")
            {
                return none with { Problem = "The stats line is not a server-stats line." };
            }

            return none with
            {
                ServerId = Number(root, "serverId") is { } id ? id.ToString(System.Globalization.CultureInfo.InvariantCulture) : Text(root, "serverId"),
                UptimeS = Number(root, "uptimeS"),
                Clients = Whole(root, "clients"),
                Players = Whole(root, "players"),
                Dummies = Whole(root, "dummies"),
                Objects = Whole(root, "objects"),
                TicksPerS = Number(root, "ticksPerS"),
                TickP50Ms = Number(root, "tickMs", "p50"),
                TickP99Ms = Number(root, "tickMs", "p99"),
                TickMaxMs = Number(root, "tickMs", "max"),
                InBps = Number(root, "net", "inBps"),
                OutBps = Number(root, "net", "outBps"),
                MonoUsedMB = Number(root, "memMB", "monoUsed"),
                UnityReservedMB = Number(root, "memMB", "unityReserved"),
            };
        }
        catch (JsonException)
        {
            return none with { Problem = "The stats line is not JSON." };
        }
    }

    private static JsonElement? Find(JsonElement root, string[] path)
    {
        var at = root;
        foreach (var name in path)
        {
            if (at.ValueKind != JsonValueKind.Object || !at.TryGetProperty(name, out at))
            {
                return null;
            }
        }

        return at;
    }

    private static double? Number(JsonElement root, params string[] path) =>
        Find(root, path) is { ValueKind: JsonValueKind.Number } e && e.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;

    private static int? Whole(JsonElement root, params string[] path) =>
        Find(root, path) is { ValueKind: JsonValueKind.Number } e && e.TryGetInt32(out var i) ? i : null;

    private static string? Text(JsonElement root, params string[] path) =>
        Find(root, path) is { ValueKind: JsonValueKind.String } e ? e.GetString() : null;
}
