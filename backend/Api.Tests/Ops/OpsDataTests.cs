using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Game.Api.Auth;
using Game.Api.Data;
using Game.Api.Ops;
using Game.Api.Tests.Persistence;
using Game.Contracts.Api;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Game.Api.Tests.Persistence.Journal;

namespace Game.Api.Tests.Ops;

/// <summary>What the developer dashboard reads (ADR 022), against a real PostgreSQL.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class OpsDataTests(PostgresFixture postgres)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<TestApi> ApiAsync(PostgresFixture postgres) =>
        TestApi.CreateAsync(postgres, new Dictionary<string, string?> { ["Auth:OpsToken"] = OpsAccessTests.OpsKey });

    /// <summary>A dashboard answer that must work. No answer may carry a hash of any kind.</summary>
    private static async Task<T> ReadAsync<T>(TestApi api, string route) =>
        JsonSerializer.Deserialize<T>(await RawAsync(api, route), Json)!;

    private static async Task<string> RawAsync(TestApi api, string route)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, route);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", OpsAccessTests.OpsKey);
        request.Headers.Add(StaticTokens.PublicSiteHeader, "false");
        using var response = await api.Http.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {route}: {(int)response.StatusCode} {text}");
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.DoesNotContain("hash", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("argon", text, StringComparison.OrdinalIgnoreCase);
        return text;
    }

    private static async Task<HttpStatusCode> StatusAsync(TestApi api, string route)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, route);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", OpsAccessTests.OpsKey);
        using var response = await api.Http.SendAsync(request, Ct);
        return response.StatusCode;
    }

    private static string With(string route, object id) =>
        route.Replace("{id:guid}", id.ToString(), StringComparison.Ordinal).Replace("{id:long}", id.ToString(), StringComparison.Ordinal);

    [Fact]
    public async Task TheDashboard_ShowsAPlayerTheirItemsAndTheRun()
    {
        await using var api = await ApiAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        var item = NewId();
        await server.StoreAsync(Found(item, "weapon.ak47", character, 0));
        var error = await server.RefusedAsync(Found(item, "weapon.ak47", character, 1)); // it is not on the ground any more
        await using (var said = new StringWriter())
        {
            Assert.Equal(0, await AccountCommands.RunAsync(api.Factory.Services, ["role", player.Name, "admin"], said));
        }

        var accountId = Guid.Parse(player.AccountId);
        var characterId = Guid.Parse(character);
        var runId = Guid.Parse(server.RunId);

        // Overview
        var overview = await ReadAsync<OpsOverview>(api, ApiRoutes.OpsOverview);
        Assert.Equal((1, 1, 1, 1, 1), (overview.Counts.Accounts, overview.Counts.Admins, overview.Counts.Characters, overview.Counts.InWorldNow, overview.Counts.Items));
        var open = Assert.Single(overview.OpenRuns);
        Assert.Equal((runId, 1, false), (open.Id, open.InWorld, open.Lost));
        Assert.Equal(1, overview.RefusalsLastDay);
        Assert.Equal(error, overview.LatestRefusal?.Error);
        Assert.Contains(overview.Tables, t => t.Name == "item_audit");

        // Runs and the one run
        var runs = await ReadAsync<OpsRunList>(api, ApiRoutes.OpsRuns);
        Assert.Equal(runId, Assert.Single(runs.Runs).Id);
        Assert.Null(runs.Next);
        var run = await ReadAsync<OpsRunDetail>(api, With(ApiRoutes.OpsRun, runId));
        var session = Assert.Single(run.Sessions);
        Assert.Equal((accountId, player.Name, characterId, (DateTimeOffset?)null), (session.AccountId, session.AccountName, session.CharacterId, session.EndedAt));
        var refusal = Assert.Single(run.Refusals);

        // Refusals
        Assert.Equal(refusal.Id, Assert.Single((await ReadAsync<OpsRefusalList>(api, ApiRoutes.OpsRefusals)).Refusals).Id);
        var detail = await ReadAsync<OpsRefusalDetail>(api, With(ApiRoutes.OpsRefusal, refusal.Id));
        Assert.Contains(item, detail.Payload, StringComparison.Ordinal);
        Assert.Equal((detail.PayloadChars, server.ServerId), (detail.PayloadShownChars, detail.ServerId));

        // Players: by the start of the account name, the character's name, and either id
        foreach (var q in new[] { player.Name[..3].ToLowerInvariant(), player.Name.ToUpperInvariant(), character, player.AccountId })
        {
            var found = await ReadAsync<OpsPlayerList>(api, ApiRoutes.OpsPlayers + "?q=" + Uri.EscapeDataString(q));
            var hit = Assert.Single(found.Players);
            Assert.Equal((accountId, "admin", true), (hit.AccountId, hit.Role, hit.InWorld));
            Assert.Equal(characterId, Assert.Single(hit.Characters).Id);
        }

        Assert.Empty((await ReadAsync<OpsPlayerList>(api, ApiRoutes.OpsPlayers + "?q=nobody-is-called-this")).Players);

        // The account
        var account = await ReadAsync<OpsAccountDetail>(api, With(ApiRoutes.OpsAccount, accountId));
        Assert.Equal(1, Assert.Single(account.Characters).Items);
        Assert.Equal(1, account.LoginsActive);
        Assert.Single(account.Sessions);
        Assert.Equal("role_admin", Assert.Single(account.Moderation).Action);
        Assert.Null(account.Party);

        // Items of the character, and the item's history
        var items = await ReadAsync<OpsItemList>(api, ApiRoutes.OpsItems + $"?owner=character&id={character}");
        Assert.Equal((1, Guid.Parse(item)), (items.Total, Assert.Single(items.Items).Id));
        Assert.Equal($"{(await api.CharactersAsync(player)).characters[0].name} ({player.Name})", items.OwnerName);
        var history = await ReadAsync<OpsItemDetail>(api, With(ApiRoutes.OpsItem, item));
        Assert.Equal(characterId, history.Item?.CharacterId);
        var first = Assert.Single(history.History);
        Assert.True(first.First);
        Assert.Equal((characterId, runId), (first.ToId, first.RunId));
        Assert.True(history.Names.ContainsKey(characterId));
        Assert.True(history.Names.ContainsKey(runId));

        // Moderation
        var log = await ReadAsync<OpsModerationList>(api, ApiRoutes.OpsModeration);
        Assert.Equal((accountId, player.Name, (Guid?)null), (Assert.Single(log.Entries).TargetAccountId, log.Entries[0].TargetName, log.Entries[0].ActorAccountId));

        // Things that are not there
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(api, With(ApiRoutes.OpsRun, Guid.NewGuid())));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(api, With(ApiRoutes.OpsAccount, Guid.NewGuid())));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(api, With(ApiRoutes.OpsRefusal, 999999)));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(api, ApiRoutes.OpsItems + $"?owner=nobody&id={character}"));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(api, ApiRoutes.OpsItems + "?owner=character&id=x"));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(api, ApiRoutes.OpsPlayers + "?q=" + new string('a', OpsReader.MaxQueryLength + 1)));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(api, ApiRoutes.OpsRuns + "?before=yesterday"));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(api, ApiRoutes.OpsRefusals + "?beforeId=-1"));
        var gone = await ReadAsync<OpsItemDetail>(api, With(ApiRoutes.OpsItem, Guid.NewGuid()));
        Assert.Null(gone.Item);
        Assert.Empty(gone.History);
    }

    [Fact]
    public async Task Lists_ArePagedByKey()
    {
        await using var api = await ApiAsync(postgres);
        for (var i = 0; i < OpsReader.PageSize + 3; i++)
        {
            var person = await api.PersonAsync();
            await using var said = new StringWriter();
            Assert.Equal(0, await AccountCommands.RunAsync(api.Factory.Services, ["mute", person.Player.Name, "5", "test"], said));
        }

        var first = await ReadAsync<OpsModerationList>(api, ApiRoutes.OpsModeration);
        Assert.Equal(OpsReader.PageSize, first.Entries.Count);
        Assert.NotNull(first.Next);
        var second = await ReadAsync<OpsModerationList>(api, ApiRoutes.OpsModeration + "?beforeId=" + first.Next);
        Assert.Equal(3, second.Entries.Count);
        Assert.Null(second.Next);
        Assert.Empty(first.Entries.Select(e => e.Id).Intersect(second.Entries.Select(e => e.Id)));

        var players = await ReadAsync<OpsPlayerList>(api, ApiRoutes.OpsPlayers + "?q=login_"); // PersonAsync names every account login_...
        Assert.Equal(OpsReader.PageSize, players.Players.Count);
        Assert.True(players.More);
    }

    [Fact]
    public async Task TheServerPage_ShowsTheSnapshot_AndTheAlerts_WithoutPositions()
    {
        var dir = Directory.CreateTempSubdirectory("zgz-ops-").FullName;
        try
        {
            await using var api = await TestApi.CreateAsync(postgres, new Dictionary<string, string?>
            {
                ["Auth:OpsToken"] = OpsAccessTests.OpsKey,
                ["Ops:HostDir"] = dir,
            });
            var missing = await ReadAsync<OpsHostView>(api, ApiRoutes.OpsHost);
            Assert.True(missing.Configured);
            Assert.Null(missing.Host);
            Assert.Equal(["host-missing", "restore-none"], missing.Alerts.Select(a => a.Key));

            var now = api.Clock.GetUtcNow();
            await File.WriteAllTextAsync(Path.Combine(dir, OpsHostReader.HostFile), OpsAlertTests.HostJson(now), Ct);
            await File.WriteAllTextAsync(Path.Combine(dir, OpsHostReader.RestoreTestFile), OpsAlertTests.RestoreJson(now, ok: false), Ct);
            var (server, _, character) = await api.PlayingAsync();
            var item = NewId();
            await server.StoreAsync(Found(item, "weapon.ak47", character, 0));
            await server.RefusedAsync(Found(item, "weapon.ak47", character, 1));

            var view = await ReadAsync<OpsHostView>(api, ApiRoutes.OpsHost);
            Assert.Equal(2, Assert.Single(view.Host!.GameServers).Players);
            Assert.False(view.RestoreTest!.Ok);
            Assert.Equal(["restore-failed"], view.Alerts.Where(a => !a.Key.StartsWith("refusal:", StringComparison.Ordinal)).Select(a => a.Key));
            var refusal = Assert.Single(view.Alerts, a => a.Key.StartsWith("refusal:", StringComparison.Ordinal));
            Assert.Equal(OpsAlertLevels.Critical, refusal.Level);

            var overview = await ReadAsync<OpsOverview>(api, ApiRoutes.OpsOverview);
            Assert.Equal(view.Alerts.Select(a => a.Key), overview.Alerts.Select(a => a.Key));

            // The stats line has every player's position; no answer may.
            var text = await RawAsync(api, ApiRoutes.OpsHost);
            Assert.DoesNotContain("101.5", text, StringComparison.Ordinal);
            Assert.DoesNotContain("\"pos\"", text, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>A run that the next start had to close with somebody in it was a crash; after a clean end everybody has left.</summary>
    [Fact]
    public async Task AGameServerThatCrashedWithPlayers_IsAnAlert_ACleanRestartIsNot()
    {
        await using var api = await ApiAsync(postgres);
        async Task<List<string>> CrashesAsync() => (await ReadAsync<OpsOverview>(api, ApiRoutes.OpsOverview)).Alerts
            .Where(a => a.Key.StartsWith("crash:", StringComparison.Ordinal)).Select(a => a.Link!).ToList();

        var (clean, player, character) = await api.PlayingAsync();
        await clean.StoreAsync(Left(character));
        api.Clock.Advance(60);
        var crashed = await api.StartServerAsync();
        await api.StartServerAsync("2");
        Assert.Empty(await CrashesAsync());

        await crashed.JoinAsync(player, character);
        api.Clock.Advance(60);
        await api.StartServerAsync();
        Assert.Equal(["#/run/" + crashed.RunId], await CrashesAsync());

        api.Clock.Advance(86400);
        Assert.Empty(await CrashesAsync());
    }

    [Fact]
    public async Task Runs_ThatStartedAtTheSameMoment_AreAllOnSomePage()
    {
        await using var api = await ApiAsync(postgres);
        var started = new HashSet<Guid>();
        for (var i = 0; i < OpsReader.PageSize + 3; i++)
        {
            started.Add(Guid.Parse((await api.StartServerAsync($"s{i}")).RunId)); // the test clock stands still: one start time for all
        }

        var seen = new List<Guid>();
        var route = ApiRoutes.OpsRuns;
        for (var pages = 0; pages < 5; pages++)
        {
            var page = await ReadAsync<OpsRunList>(api, route);
            seen.AddRange(page.Runs.Select(r => r.Id));
            if (page.Next is null)
            {
                break;
            }

            route = ApiRoutes.OpsRuns + "?before=" + Uri.EscapeDataString(page.Next.Value.ToString("O")) + "&beforeId=" + page.NextId;
        }

        Assert.Equal(started.Count, seen.Count);
        Assert.Equal(started.OrderBy(x => x), seen.OrderBy(x => x));

        // A time with an offset is the same moment in UTC, not an error.
        var later = Uri.EscapeDataString(api.Clock.GetUtcNow().AddHours(1).ToOffset(TimeSpan.FromHours(2)).ToString("O"));
        Assert.Equal(OpsReader.PageSize, (await ReadAsync<OpsRunList>(api, ApiRoutes.OpsRuns + "?before=" + later)).Runs.Count);
    }

    [Fact]
    public async Task AnExactName_IsAlwaysShown_HoweverManyStartWithIt()
    {
        await using var api = await ApiAsync(postgres);
        for (var i = 0; i < OpsReader.PageSize + 5; i++)
        {
            await api.RegisterAsync($"kat_{i:D2}");
        }

        var owner = await api.RegisterAsync("Zorro");
        await api.CreateCharacterAsync(owner, "Kat");
        var found = await ReadAsync<OpsPlayerList>(api, ApiRoutes.OpsPlayers + "?q=kat");
        Assert.Equal((OpsReader.PageSize, true), (found.Players.Count, found.More));
        Assert.Equal("Zorro", found.Players[0].Name);
        Assert.Equal("kat_00", found.Players[1].Name);
    }

    [Fact]
    public async Task TheReader_CannotWrite_AndStopsSlowQueries()
    {
        await using var api = await ApiAsync(postgres);
        await api.RegisterAsync();
        await using var scope = api.Factory.Services.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<OpsReader>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var write = await Assert.ThrowsAsync<PostgresException>(() =>
            reader.ReadAsync(ct => db.Database.ExecuteSqlRawAsync("DELETE FROM moderation_log", ct), Ct));
        Assert.Equal(PostgresErrorCodes.ReadOnlySqlTransaction, write.SqlState);

        var slow = await Assert.ThrowsAsync<PostgresException>(() =>
            reader.ReadAsync(ct => db.Database.SqlQueryRaw<int>("SELECT 1 AS \"Value\" FROM pg_sleep(10)").ToListAsync(ct), Ct));
        Assert.Equal(PostgresErrorCodes.QueryCanceled, slow.SqlState);

        // The connection is fine afterwards, and the timeout ended with the transaction.
        Assert.Equal(
            "0",
            Assert.Single(await db.Database.SqlQueryRaw<string>("SELECT current_setting('statement_timeout') AS \"Value\"").ToListAsync(Ct)));
        Assert.Equal(1, await api.DbAsync(d => d.Accounts.CountAsync(Ct)));
        Assert.Equal(1, await reader.ReadAsync(ct => db.Accounts.CountAsync(ct), Ct));
    }
}
