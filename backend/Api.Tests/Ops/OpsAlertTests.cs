using System.Net;
using System.Text;
using System.Text.Json;
using Game.Api.Ops;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Game.Api.Tests.Ops;

/// <summary>The alert rules, the snapshot files and the webhook (ADR 022 D6, D7). No database, no Docker.</summary>
public sealed class OpsAlertTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly OpsAlertFacts NoFacts = new([], [], []);
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private readonly string _dir = Directory.CreateTempSubdirectory("zgz-ops-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ------------------------------------------------------------------ a healthy server, and one thing wrong at a time

    internal static OpsHost Healthy(DateTimeOffset now) => new(
        now.AddSeconds(-30),
        3600,
        4,
        [0.1, 0.2, 0.3],
        new OpsMemory(8_000, 4_000),
        [new OpsDisk("/", 100, 50)],
        [
            new OpsContainer("postgres", "running", "healthy", "Up 3 hours (healthy)"),
            new OpsContainer("api", "running", "healthy", "Up 1 hour (healthy)"),
            new OpsContainer("proxy", "running", "", "Up 3 hours"),
            new OpsContainer("gameserver-1", "running", "healthy", "Up 2 hours (healthy)"),
            new OpsContainer("bots", "exited", "", "Exited (0) 2 days ago"), // started by hand: never an alert
        ],
        new OpsReleases("20261218-060041", "20261217-170650", ["20261218-060041", "20261217-170650"]),
        [new OpsBackup("zgz-zgz-20261218T033000Z.sql.gz", 10_000, now.AddHours(-8))],
        [StatsOf("gameserver-1", now.AddSeconds(-5), 30)],
        []);

    private static OpsGameServerStats StatsOf(string service, DateTimeOffset? at, double ticks) =>
        OpsHostReader.Stats(new OpsGameServerFile(service, at, $$"""{"type":"server-stats","serverId":1,"ticksPerS":{{ticks}}}"""));

    private static OpsRestoreTest GoodRestore(DateTimeOffset now) =>
        new(1, now.AddDays(-2).AddMinutes(-3), now.AddDays(-2), true, "zgz-zgz-20261216T033000Z.sql.gz", "20261217_Social", 23, "ok");

    private static OpsHostState State(OpsHost? host, OpsRestoreTest? restore) =>
        new(true, host, host is null ? "There is no host.json yet." : null, restore, restore is null ? "There is no restore-test.json yet." : null);

    private static List<OpsAlert> Alerts(OpsHost? host, OpsRestoreTest? restore = null, OpsAlertFacts? facts = null) =>
        OpsAlertRules.Evaluate(State(host, restore ?? GoodRestore(Now)), facts ?? NoFacts, Now, new OpsOptions());

    private static string Only(List<OpsAlert> alerts, string level)
    {
        var alert = Assert.Single(alerts);
        Assert.Equal(level, alert.Level);
        return alert.Key;
    }

    [Fact]
    public void AHealthyServer_HasNoAlert() => Assert.Empty(Alerts(Healthy(Now)));

    [Fact]
    public void WithoutAFolder_TheOnlyAlertIsAnInfo()
    {
        var alerts = OpsAlertRules.Evaluate(new OpsHostState(false, null, null, null, null), NoFacts, Now, new OpsOptions());
        Assert.Equal("host-off", Only(alerts, OpsAlertLevels.Info));
    }

    [Fact]
    public void Backups_MustBeYoungerThan26Hours()
    {
        Assert.Empty(Alerts(Healthy(Now) with { Backups = [new OpsBackup("b", 1, Now.AddHours(-25))] }));
        Assert.Equal("backup-old", Only(Alerts(Healthy(Now) with { Backups = [new OpsBackup("b", 1, Now.AddHours(-27))] }), OpsAlertLevels.Critical));
        Assert.Equal("backup-none", Only(Alerts(Healthy(Now) with { Backups = [] }), OpsAlertLevels.Critical));
    }

    [Fact]
    public void ADisk_NeedsFifteenPercentFree_AndMemoryTen()
    {
        Assert.Empty(Alerts(Healthy(Now) with { Disks = [new OpsDisk("/", 100, 16)] }));
        Assert.Equal("disk:/", Only(Alerts(Healthy(Now) with { Disks = [new OpsDisk("/", 100, 14)] }), OpsAlertLevels.Critical));
        Assert.Equal("memory", Only(Alerts(Healthy(Now) with { Memory = new OpsMemory(100, 9) }), OpsAlertLevels.Warning));
    }

    [Theory]
    [InlineData("api", "exited", "")]
    [InlineData("postgres", "running", "unhealthy")]
    [InlineData("gameserver-1", "restarting", "")]
    public void AContainerThatIsNotRunningWell_IsCritical(string service, string state, string health)
    {
        var host = Healthy(Now);
        host = host with
        {
            Containers = host.Containers.Select(c => c.Service == service ? c with { State = state, Health = health } : c).ToList(),
        };
        Assert.Equal("container:" + service, Only(Alerts(host), OpsAlertLevels.Critical)); // a stopped game server: no stats alert on top
    }

    [Fact]
    public void AMissingRequiredContainer_IsCritical()
    {
        var host = Healthy(Now);
        Assert.Equal(
            "container:proxy",
            Only(Alerts(host with { Containers = host.Containers.Where(c => c.Service != "proxy").ToList() }), OpsAlertLevels.Critical));
    }

    [Fact]
    public void AGameServer_MustWriteStats_AndKeepUp()
    {
        Assert.Equal(
            "stats:gameserver-1",
            Only(Alerts(Healthy(Now) with { GameServers = [StatsOf("gameserver-1", Now.AddMinutes(-4), 30)] }), OpsAlertLevels.Warning));
        Assert.Equal(
            "stats:gameserver-1",
            Only(Alerts(Healthy(Now) with { GameServers = [StatsOf("gameserver-1", null, 30)] }), OpsAlertLevels.Warning));
        Assert.Equal(
            "slow:gameserver-1",
            Only(Alerts(Healthy(Now) with { GameServers = [StatsOf("gameserver-1", Now.AddSeconds(-5), 20)] }), OpsAlertLevels.Warning));
    }

    [Fact]
    public void AnOldSnapshot_OrNone_IsAWarning()
    {
        Assert.Equal("host-stale", Only(Alerts(Healthy(Now) with { WrittenAt = Now.AddMinutes(-6) }), OpsAlertLevels.Warning));
        Assert.Equal("host-missing", Only(Alerts(null), OpsAlertLevels.Warning));

        // An old snapshot judges no container and no game server: only that it is old.
        var old = Healthy(Now) with
        {
            WrittenAt = Now.AddMinutes(-30),
            Containers = [new OpsContainer("api", "exited", "", "Exited")],
            GameServers = [StatsOf("gameserver-1", Now.AddMinutes(-31), 10)],
        };
        Assert.Equal("host-stale", Only(Alerts(old), OpsAlertLevels.Warning));
    }

    [Fact]
    public void TheStatsLine_IsJudgedAgainstTheSnapshotTime_NotNow()
    {
        // A snapshot 4 min late (not stale yet) with a line written just before it: the game server is fine.
        var late = Healthy(Now) with { WrittenAt = Now.AddMinutes(-4), GameServers = [StatsOf("gameserver-1", Now.AddMinutes(-4).AddSeconds(-5), 30)] };
        Assert.Empty(Alerts(late));
    }

    [Fact]
    public void WithoutTheDatabase_TheFilesAreStillJudged_AndRunsAndRefusalsAreUnjudged()
    {
        var state = State(Healthy(Now) with { Disks = [new OpsDisk("/", 100, 5)] }, GoodRestore(Now));
        var alerts = OpsAlertRules.Evaluate(state, null, Now, new OpsOptions());
        Assert.Equal([OpsAlertRules.DatabaseKey, "disk:/"], alerts.Select(a => a.Key));
        Assert.Equal(["run-lost:", "refusal:", "crash:", "crash-empty:"], OpsAlertRules.Unjudged(state, null, Now, new OpsOptions()));
        Assert.Empty(OpsAlertRules.Unjudged(state, NoFacts, Now, new OpsOptions()));
    }

    [Fact]
    public void WhatASnapshotCannotSay_IsUnjudged()
    {
        var o = new OpsOptions();
        Assert.Equal(
            ["container:", "containers-unknown", "stats:", "slow:"],
            OpsAlertRules.Unjudged(State(Healthy(Now) with { WrittenAt = Now.AddMinutes(-6) }, GoodRestore(Now)), NoFacts, Now, o));
        Assert.Equal(
            ["container:", "stats:", "slow:", "crash:", "crash-empty:"],
            OpsAlertRules.Unjudged(State(Healthy(Now) with { Containers = [] }, GoodRestore(Now)), NoFacts, Now, o));
        Assert.Equal(
            ["backup-", "disk:", "memory", "container:", "containers-unknown", "stats:", "slow:", "crash:", "crash-empty:", "restore-failed", "restore-old"],
            OpsAlertRules.Unjudged(State(null, null), NoFacts, Now, o));
        Assert.Empty(OpsAlertRules.Unjudged(new OpsHostState(false, null, null, null, null), NoFacts, Now, o));
    }

    [Fact]
    public void SettingsOutOfRange_StopTheApiAtStart()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Ops:AlertConfirmRounds"] = "0" }).Build());
        services.AddLogging();
        services.AddOps();
        using var provider = services.BuildServiceProvider();
        var e = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptionsMonitor<OpsOptions>>().CurrentValue);
        Assert.Contains("AlertConfirmRounds", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NoContainersAtAll_IsOneWarning_NotEveryContainerMissing()
    {
        var alerts = Alerts(Healthy(Now) with { Containers = [], Errors = ["containers: docker compose ps failed"] });
        Assert.Equal("containers-unknown", Only(alerts, OpsAlertLevels.Warning));
        Assert.Equal("containers: docker compose ps failed", alerts[0].Detail);
    }

    [Fact]
    public void TheRestoreTest_MustWork_AndBeAtMostEightDaysOld()
    {
        var host = Healthy(Now);
        Assert.Equal(
            "restore-none",
            Only(OpsAlertRules.Evaluate(State(host, null), NoFacts, Now, new OpsOptions()), OpsAlertLevels.Warning));
        Assert.Equal("restore-failed", Only(Alerts(host, GoodRestore(Now) with { Ok = false }), OpsAlertLevels.Critical));
        Assert.Equal(
            "restore-old",
            Only(Alerts(host, GoodRestore(Now) with { FinishedAt = Now.AddDays(-9) }), OpsAlertLevels.Warning));
    }

    [Fact]
    public void ALostRun_AndARefusal_AreCritical_WorstFirst()
    {
        var run = Guid.NewGuid();
        var facts = new OpsAlertFacts(
            [
                new OpsRunRow(run, "1", "aldervale", "b", Now.AddHours(-2), Now.AddMinutes(-5), 10, null, null, 3, Lost: true),
                new OpsRunRow(Guid.NewGuid(), "2", "aldervale", "b", Now.AddHours(-2), Now, 10, null, null, 3, Lost: false),
            ],
            [new OpsRefusalRow(7, run, 11, "entry 1: before: a number is out of range", Now.AddHours(-1))],
            []);
        var alerts = Alerts(Healthy(Now) with { WrittenAt = Now.AddMinutes(-6) }, facts: facts);
        Assert.Equal([$"refusal:7", $"run-lost:{run}", "host-stale"], alerts.Select(a => a.Key));
        Assert.Equal("#/refusal/7", alerts[0].Link);
        Assert.Equal("#/run/" + run, alerts[1].Link);
    }

    // ------------------------------------------------------------------ a game server that crashed and was started again

    private static OpsAlertFacts Crashed(params DateTimeOffset[] at) =>
        new([], [], at.Select(a => new OpsCrashRow(Guid.NewGuid(), "1", a, 3)).ToList());

    /// <summary>The healthy server, whose game server Docker has started again: it runs, it is healthy, and it writes stats.</summary>
    private static OpsHost StartedAgain(DateTimeOffset at, bool endedWell = false, int restarts = 1, string service = "gameserver-1")
    {
        var host = Healthy(Now);
        return host with
        {
            Containers = host.Containers
                .Where(c => c.Service != service)
                .Append(new OpsContainer(service, "running", "healthy", "Up", restarts, at, endedWell)).ToList(),
        };
    }

    [Fact]
    public void ACrashWithPlayers_IsCritical_AlsoWithoutASnapshot()
    {
        var facts = Crashed(Now.AddMinutes(-50));
        var alert = Assert.Single(Alerts(Healthy(Now), facts: facts));
        Assert.Equal(("crash:1:2026121811", OpsAlertLevels.Critical), (alert.Key, alert.Level));
        Assert.Equal("Game server 1 went down with players in it and started again at 2026-12-18 11:10 UTC", alert.Title);
        Assert.Equal("#/run/" + facts.RecentCrashes[0].RunId, alert.Link);

        var off = OpsAlertRules.Evaluate(new OpsHostState(false, null, null, null, null), facts, Now, new OpsOptions());
        Assert.Equal([alert.Key, "host-off"], off.Select(a => a.Key));
    }

    [Fact]
    public void ACrashEveryMinute_IsOneAlertAnHour()
    {
        var everyMinute = Enumerable.Range(1, 90).Select(i => Now.AddMinutes(-i)).ToArray(); // 10:30 to 11:59
        Assert.Equal(["crash:1:2026121810", "crash:1:2026121811"], Alerts(Healthy(Now), facts: Crashed(everyMinute)).Select(a => a.Key));

        // The container says the same thing: not a second alert.
        Assert.Equal(2, Alerts(StartedAgain(Now.AddMinutes(-1), restarts: 90), facts: Crashed(everyMinute)).Count);

        // Started again just before the hour, and the API heard of it just after.
        Assert.Equal(
            "crash:1:2026121811",
            Only(Alerts(StartedAgain(Now.AddMinutes(-60).AddSeconds(-20)), facts: Crashed(Now.AddMinutes(-60).AddSeconds(20))), OpsAlertLevels.Critical));
    }

    [Fact]
    public void ACrashWithoutPlayers_IsAWarning()
    {
        var alert = Assert.Single(Alerts(StartedAgain(Now.AddMinutes(-30))));
        Assert.Equal(("crash-empty:1:2026121811", OpsAlertLevels.Warning), (alert.Key, alert.Level));
        Assert.Equal("Game server 1 crashed and was started again at 2026-12-18 11:30 UTC", alert.Title);

        // Also from an old snapshot, and beside another server's crash with players.
        Assert.Contains(alert.Key, Alerts(StartedAgain(Now.AddMinutes(-30)) with { WrittenAt = Now.AddMinutes(-20) }).Select(a => a.Key));
        Assert.Equal(
            ["crash:1:2026121811", "crash-empty:2:2026121811"],
            Alerts(StartedAgain(Now.AddMinutes(-30), service: "gameserver-2"), facts: Crashed(Now.AddMinutes(-30))).Select(a => a.Key));
    }

    [Fact]
    public void APlannedRestart_ADeploy_AndAnOldCrash_AreNoAlert()
    {
        Assert.Empty(Alerts(StartedAgain(Now.AddMinutes(-30), endedWell: true)));
        Assert.Empty(Alerts(StartedAgain(Now.AddMinutes(-30), restarts: 0))); // a new container counts from 0
        Assert.Empty(Alerts(StartedAgain(Now.AddHours(-25))));
        Assert.Empty(Alerts(StartedAgain(Now.AddMinutes(-30), service: "bots"))); // no game server
    }

    // ------------------------------------------------------------------ the files

    private OpsHostState ReadFolder(string? dir = null) =>
        new OpsHostReader(new FixedOptions<OpsOptions>(new OpsOptions { HostDir = dir ?? _dir })).Read();

    /// <summary>What ops-snapshot.sh writes; the stats line as the game server logs it, positions included.</summary>
    internal static string HostJson(DateTimeOffset now) =>
        $$$"""
        {"version":1,"writtenAt":"{{{now.AddSeconds(-20):O}}}","uptimeSeconds":7200,"cpus":4,"load":[0.25,0.5,0.75],
         "memory":{"totalBytes":8000000000,"availableBytes":4000000000},
         "disks":[{"path":"/","totalBytes":100000000000,"freeBytes":60000000000}],
         "containers":[{"service":"postgres","state":"running","health":"healthy","status":"Up"},
                       {"service":"api","state":"running","health":"healthy","status":"Up"},
                       {"service":"proxy","state":"running","health":"","status":"Up"},
                       {"service":"gameserver-1","state":"running","health":"healthy","status":"Up"}],
         "releases":{"current":"20261218-060041","previous":"20261217-170650","all":["20261218-060041","20261217-170650"]},
         "backups":[{"name":"zgz-zgz-20261218T033000Z.sql.gz","bytes":1200000,"at":"{{{now.AddHours(-3):O}}}"}],
         "gameServers":[{"service":"gameserver-1","statsAt":"{{{now.AddSeconds(-4):O}}}","statsLine":"{\"type\":\"server-stats\",\"serverId\":1,\"uptimeS\":7200.0,\"clients\":2,\"players\":2,\"dummies\":0,\"objects\":140,\"ticksPerS\":30.0,\"tickMs\":{\"p50\":1.2,\"p99\":4.5,\"max\":9.0},\"net\":{\"inBps\":2000,\"outBps\":40000},\"perClient\":[{\"id\":1,\"pos\":[101.5,2.0,-33.25]}],\"memMB\":{\"monoUsed\":80.5,\"unityReserved\":700.0}}"}],
         "errors":[]}
        """;

    internal static string RestoreJson(DateTimeOffset now, bool ok) =>
        $$"""{"version":1,"startedAt":"{{now.AddDays(-1).AddMinutes(-2):O}}","finishedAt":"{{now.AddDays(-1):O}}","ok":{{(ok ? "true" : "false")}},"backup":"zgz-zgz-20261217T033000Z.sql.gz","lastMigration":"20261217_Social","tables":23,"message":"ok"}""";

    [Fact]
    public void TheFiles_AreRead_AndOnlyTheNumbersOfTheStatsLineAreKept()
    {
        File.WriteAllText(Path.Combine(_dir, OpsHostReader.HostFile), HostJson(Now));
        File.WriteAllText(Path.Combine(_dir, OpsHostReader.RestoreTestFile), RestoreJson(Now, ok: true));
        var state = ReadFolder();

        Assert.True(state.Configured);
        Assert.Null(state.HostProblem);
        var host = Assert.IsType<OpsHost>(state.Host);
        Assert.Equal(4, host.Containers.Count);
        Assert.Equal("20261217-170650", host.Releases?.Previous);
        var stats = Assert.Single(host.GameServers);
        Assert.Equal((2, 2, 140, 30.0, 4.5, 700.0), (stats.Players, stats.Clients, stats.Objects, stats.TicksPerS, stats.TickP99Ms, stats.UnityReservedMB));
        Assert.Equal("1", stats.ServerId);
        Assert.True(state.RestoreTest?.Ok);
        Assert.Empty(OpsAlertRules.Evaluate(state, NoFacts, Now, new OpsOptions()));

        var json = JsonSerializer.Serialize(state, Web);
        Assert.DoesNotContain("\"pos\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("101.5", json, StringComparison.Ordinal);
        Assert.DoesNotContain("statsLine", json, StringComparison.Ordinal);
    }

    [Fact]
    public void FilesThatCannotBeUsed_AreProblems_NotErrors()
    {
        Assert.False(ReadFolder("").Configured);

        var missing = ReadFolder();
        Assert.Equal(("There is no host.json yet.", "There is no restore-test.json yet."), (missing.HostProblem, missing.RestoreProblem));

        File.WriteAllText(Path.Combine(_dir, OpsHostReader.HostFile), "{ not json");
        File.WriteAllText(Path.Combine(_dir, OpsHostReader.RestoreTestFile), RestoreJson(Now, true).Replace("\"version\":1", "\"version\":2", StringComparison.Ordinal));
        var bad = ReadFolder();
        Assert.Null(bad.Host);
        Assert.Equal("host.json is not the expected JSON.", bad.HostProblem);
        Assert.Equal("restore-test.json is version 2, this API reads version 1.", bad.RestoreProblem);

        File.WriteAllText(Path.Combine(_dir, OpsHostReader.HostFile), new string(' ', OpsHostReader.MaxFileBytes + 1));
        Assert.Equal("host.json is bigger than 1024 KB.", ReadFolder().HostProblem);
    }

    [Fact]
    public void EntriesThatAreNullOrNameless_AreLeftOut()
    {
        File.WriteAllText(
            Path.Combine(_dir, OpsHostReader.HostFile),
            $$$"""
            {"version":1,"writtenAt":"{{{Now:O}}}","uptimeSeconds":1,"cpus":1,"load":null,"memory":null,
             "disks":[null,{"path":null,"totalBytes":1,"freeBytes":0},{"path":"/","totalBytes":100,"freeBytes":50}],
             "containers":[null,{"state":"running"},{"service":"api","state":null},{"service":"postgres","state":"running"}],
             "releases":{"current":null,"previous":null,"all":[null,"20261218-060041"]},
             "backups":[null,{"bytes":1,"at":"{{{Now:O}}}"}],
             "gameServers":[null,{"statsAt":null,"statsLine":null}],
             "errors":[null,"x"]}
            """);
        var state = ReadFolder();
        Assert.Null(state.HostProblem);
        var host = state.Host!;
        Assert.Equal(["/"], host.Disks.Select(d => d.Path));
        Assert.Equal([("api", "unknown"), ("postgres", "running")], host.Containers.Select(c => (c.Service, c.State)));
        Assert.Equal(["20261218-060041"], host.Releases!.All!);
        Assert.Empty(host.Backups);
        Assert.Empty(host.GameServers);
        Assert.Equal(["x"], host.Errors);

        var keys = OpsAlertRules.Evaluate(state, NoFacts, Now, new OpsOptions()).Select(a => a.Key).ToList();
        Assert.Contains("container:api", keys);
        Assert.Contains("container:proxy", keys);
        Assert.Contains("backup-none", keys);
    }

    [Theory]
    [InlineData(null, "No stats line in the last minutes.")]
    [InlineData("not json", "The stats line is not JSON.")]
    [InlineData("""{"type":"something-else"}""", "The stats line is not a server-stats line.")]
    [InlineData("""[1,2]""", "The stats line is not a server-stats line.")]
    public void AStatsLineThatIsNotOne_IsAProblem(string? line, string problem) =>
        Assert.Equal(problem, OpsHostReader.Stats(new OpsGameServerFile("gameserver-1", Now, line)).Problem);

    // ------------------------------------------------------------------ the webhook

    private static OpsAlert Alert(string key, string level = OpsAlertLevels.Critical) =>
        new(key, level, "Title of " + key, "detail that stays home " + key, "#/");

    private static (OpsAlertSender Sender, Webhook Hook) Sender(
        string format = "text", string url = "https://hooks.example.test/x", int rounds = 1)
    {
        var hook = new Webhook();
        var sender = new OpsAlertSender(
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), // has no OpsAlertSource
            hook,
            new FixedOptions<OpsOptions>(new OpsOptions { AlertWebhookUrl = url, AlertWebhookFormat = format, AlertConfirmRounds = rounds }),
            TimeProvider.System,
            NullLogger<OpsAlertSender>.Instance);
        return (sender, hook);
    }

    [Fact]
    public async Task AProblem_IsSentWhenItStarts_AndWhenItIsSolved_OnlyOnce()
    {
        var (sender, hook) = Sender();
        Assert.True(await sender.SendChangesAsync([Alert("a"), Alert("b", OpsAlertLevels.Warning), Alert("c", OpsAlertLevels.Info)], Ct));
        var first = Assert.Single(hook.Bodies);
        Assert.Equal("text/plain", hook.ContentTypes[0]);
        Assert.StartsWith("ZombieGrandZ: 2 new problems\n[critical] Title of a\n[warning] Title of b", first, StringComparison.Ordinal);
        Assert.DoesNotContain("Title of c", first, StringComparison.Ordinal); // info is never sent
        Assert.DoesNotContain("detail", first, StringComparison.Ordinal); // only titles leave the machine

        Assert.True(await sender.SendChangesAsync([Alert("a"), Alert("b", OpsAlertLevels.Warning)], Ct));
        Assert.Single(hook.Bodies); // nothing changed, nothing sent

        Assert.True(await sender.SendChangesAsync([Alert("b", OpsAlertLevels.Warning)], Ct));
        Assert.Equal("ZombieGrandZ: 1 problem ended\n[ended] Title of a", hook.Bodies[1]);
        Assert.Equal(["b"], sender.Open);
    }

    [Fact]
    public async Task AProblem_MustLastTwoRounds_BeforeItIsSentOrEnded()
    {
        var (sender, hook) = Sender(rounds: 2);
        await sender.SendChangesAsync([Alert("slow")], Ct); // first round: not yet
        await sender.SendChangesAsync([], Ct); // gone again: forgotten
        await sender.SendChangesAsync([Alert("slow")], Ct);
        Assert.Empty(hook.Bodies);

        await sender.SendChangesAsync([Alert("slow")], Ct); // two in a row
        Assert.Equal("ZombieGrandZ: 1 new problem\n[critical] Title of slow", Assert.Single(hook.Bodies));

        await sender.SendChangesAsync([], Ct); // gone once
        await sender.SendChangesAsync([Alert("slow")], Ct); // back: it never ended
        await sender.SendChangesAsync([], Ct);
        Assert.Single(hook.Bodies);
        await sender.SendChangesAsync([], Ct); // gone twice in a row
        Assert.Equal("ZombieGrandZ: 1 problem ended\n[ended] Title of slow", hook.Bodies[1]);
        Assert.Empty(sender.Open);
    }

    [Fact]
    public async Task ARefusal_IsSent_ButNeverAsEnded()
    {
        var (sender, hook) = Sender();
        await sender.SendChangesAsync([Alert("refusal:7")], Ct);
        await sender.SendChangesAsync([], Ct); // a day later it leaves the list
        Assert.Single(hook.Bodies);
        Assert.Empty(sender.Open);
    }

    [Fact]
    public async Task ACrash_IsSentOnce_HoweverOftenItHappensInThatHour_AndNeverAsEnded()
    {
        var (sender, hook) = Sender(rounds: 2);
        for (var i = 1; i <= 5; i++)
        {
            var crashes = Enumerable.Range(0, i).Select(m => Now.AddMinutes(m - 30)).ToArray();
            await sender.SendChangesAsync(Alerts(Healthy(Now), facts: Crashed(crashes)), Ct);
        }

        await sender.SendChangesAsync([], Ct, ["crash:"]); // nobody could look
        await sender.SendChangesAsync([], Ct, ["crash:"]);
        Assert.Single(sender.Open);
        await sender.SendChangesAsync([], Ct);
        await sender.SendChangesAsync([], Ct);
        Assert.Empty(sender.Open);
        Assert.Equal(
            "ZombieGrandZ: 1 new problem\n[critical] Game server 1 went down with players in it and started again at 2026-12-18 11:30 UTC",
            Assert.Single(hook.Bodies));
    }

    [Fact]
    public async Task ACrashWithPlayers_IsSent_AlsoAfterAnEmptyOneInTheSameHour()
    {
        var (sender, hook) = Sender(rounds: 1);
        var empty = StartedAgain(Now.AddMinutes(-55));
        await sender.SendChangesAsync(Alerts(empty), Ct);
        await sender.SendChangesAsync(Alerts(empty, facts: Crashed(Now.AddMinutes(-20))), Ct);
        await sender.SendChangesAsync(Alerts(empty, facts: Crashed(Now.AddMinutes(-20))), Ct);
        Assert.Equal(2, hook.Bodies.Count);
        Assert.Contains("[warning] Game server 1 crashed", hook.Bodies[0], StringComparison.Ordinal);
        Assert.Contains("[critical] Game server 1 went down with players", hook.Bodies[1], StringComparison.Ordinal);
        Assert.DoesNotContain("solved", hook.Bodies[1], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WhatTheSnapshotSaysAboutARestart_IsRead_AndAnOlderScriptSaysNothing()
    {
        const string Plain = """{"service":"gameserver-1","state":"running","health":"healthy","status":"Up"}""";
        var path = Path.Combine(_dir, OpsHostReader.HostFile);
        File.WriteAllText(path, HostJson(Now));
        Assert.Contains(new OpsContainer("gameserver-1", "running", "healthy", "Up"), ReadFolder().Host!.Containers);

        File.WriteAllText(path, HostJson(Now).Replace(
            Plain, Plain[..^1] + ""","restarts":2,"startedAt":"2026-12-18T11:30:00Z","endedWell":true}""", StringComparison.Ordinal));
        Assert.Contains(
            new OpsContainer("gameserver-1", "running", "healthy", "Up", 2, Now.AddMinutes(-30), true), ReadFolder().Host!.Containers);
    }

    [Fact]
    public async Task WhenTheAlertsCannotBeWorkedOut_TheSenderSaysSo_AndKeepsWhatItSent()
    {
        var (sender, hook) = Sender();
        await sender.SendChangesAsync([Alert("disk:/")], Ct);
        await sender.CheckAsync(Ct); // its scope has no OpsAlertSource: working out the alerts fails
        Assert.Equal("ZombieGrandZ: 1 new problem\n[critical] The API cannot work out its alerts", hook.Bodies[1]);
        Assert.Equal([OpsAlertSender.BrokenKey, "disk:/"], sender.Open.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task WhatCouldNotBeJudged_IsNotSentAsEnded()
    {
        var (sender, hook) = Sender();
        await sender.SendChangesAsync([Alert("container:gameserver-1"), Alert("disk:/")], Ct);

        // An old snapshot: containers cannot be judged, disks can.
        await sender.SendChangesAsync([Alert("host-stale", OpsAlertLevels.Warning), Alert("disk:/")], Ct, ["container:", "stats:"]);
        Assert.Equal("ZombieGrandZ: 1 new problem\n[warning] Title of host-stale", hook.Bodies[1]);
        Assert.Equal(["container:gameserver-1", "disk:/", "host-stale"], sender.Open.Order(StringComparer.Ordinal));

        // Fresh again, and the container runs: now it has ended.
        await sender.SendChangesAsync([Alert("disk:/")], Ct, []);
        Assert.Equal("ZombieGrandZ: 2 problems ended\n[ended] Title of container:gameserver-1\n[ended] Title of host-stale", hook.Bodies[2]);
    }

    [Fact]
    public async Task TheWebhookUrl_NeverReachesTheLog()
    {
        const string Url = "https://hooks.example.test/api/webhooks/123/secret-part-of-the-url";
        var lines = new LogLines();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddLogging(b => b.AddProvider(lines).SetMinimumLevel(LogLevel.Trace));
        services.AddOps();
        var hook = new Webhook();
        services.AddHttpClient(OpsAlertSender.ClientName).ConfigurePrimaryHttpMessageHandler(() => hook);
        services.AddHttpClient("control").ConfigurePrimaryHttpMessageHandler(() => hook); // default logging, to prove the capture works
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IHttpClientFactory>();

        var sender = new OpsAlertSender(
            provider.GetRequiredService<IServiceScopeFactory>(),
            factory,
            new FixedOptions<OpsOptions>(new OpsOptions { AlertWebhookUrl = Url, AlertConfirmRounds = 1 }),
            TimeProvider.System,
            provider.GetRequiredService<ILogger<OpsAlertSender>>());
        Assert.True(await sender.SendChangesAsync([Alert("a")], Ct));
        hook.Status = HttpStatusCode.BadGateway;
        Assert.False(await sender.SendChangesAsync([Alert("b")], Ct));
        Assert.Equal(2, hook.Bodies.Count);
        Assert.DoesNotContain(lines.All, l => l.Contains("secret-part", StringComparison.Ordinal));
        Assert.Contains(lines.All, l => l.Contains("502", StringComparison.Ordinal)); // the sender's own line, without the URL

        using (var response = await factory.CreateClient("control").PostAsync(new Uri(Url), null, Ct))
        {
            Assert.Contains(lines.All, l => l.Contains("secret-part", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task AFailedPost_IsTriedAgain()
    {
        var (sender, hook) = Sender();
        hook.Status = HttpStatusCode.InternalServerError;
        Assert.False(await sender.SendChangesAsync([Alert("a")], Ct));
        Assert.Empty(sender.Open);

        hook.Status = HttpStatusCode.NoContent;
        Assert.True(await sender.SendChangesAsync([Alert("a")], Ct));
        Assert.Equal(2, hook.Bodies.Count);
        Assert.Equal(hook.Bodies[0], hook.Bodies[1]);
        Assert.Equal(["a"], sender.Open);
    }

    [Theory]
    [InlineData("discord", "content")]
    [InlineData("slack", "text")]
    public async Task ChatWebhooks_GetJson(string format, string field)
    {
        var (sender, hook) = Sender(format);
        await sender.SendChangesAsync([Alert("a")], Ct);
        Assert.Equal("application/json", hook.ContentTypes[0]);
        using var json = JsonDocument.Parse(hook.Bodies[0]);
        Assert.Equal("ZombieGrandZ: 1 new problem\n[critical] Title of a", json.RootElement.GetProperty(field).GetString());
    }

    [Theory]
    [InlineData("http://hooks.example.test/x")]
    [InlineData("not a url")]
    public async Task OnlyHttps_IsUsed(string url)
    {
        var (sender, hook) = Sender(url: url);
        Assert.False(await sender.SendChangesAsync([Alert("a")], Ct));
        Assert.Empty(hook.Bodies);
    }

    [Fact]
    public void ALongMessage_IsCut()
    {
        var many = Enumerable.Range(0, 40).Select(i => Alert($"k{i:D2}") with { Title = new string('x', 200) }).ToList();
        var text = OpsAlertSender.Message(many, []);
        Assert.Equal(OpsAlertSender.MaxChars, text.Length); // 15 lines of 200 are more than fits
        Assert.EndsWith("xxx...", text, StringComparison.Ordinal);
        Assert.StartsWith("ZombieGrandZ: 40 new problems", text, StringComparison.Ordinal);

        var some = Enumerable.Range(0, 20).Select(i => Alert($"k{i:D2}")).ToList();
        Assert.EndsWith("... and 5 more on the dashboard", OpsAlertSender.Message(some, []), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ fakes

    internal sealed class FixedOptions<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class LogLines : ILoggerProvider
    {
        private readonly List<string> _lines = [];

        public IReadOnlyList<string> All
        {
            get
            {
                lock (_lines)
                {
                    return [.. _lines];
                }
            }
        }

        public ILogger CreateLogger(string categoryName) => new Logger(this);

        public void Dispose()
        {
        }

        private sealed class Logger(LogLines owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (owner._lines)
                {
                    owner._lines.Add(formatter(state, exception));
                }
            }
        }
    }

    private sealed class Webhook : HttpMessageHandler, IHttpClientFactory
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public List<string> Bodies { get; } = [];

        public List<string?> ContentTypes { get; } = [];

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            ContentTypes.Add(request.Content?.Headers.ContentType?.MediaType);
            return new HttpResponseMessage(Status) { Content = new StringContent("", Encoding.UTF8) };
        }
    }
}
