using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Game.Api.Data;
using Game.Api.Ops;
using Game.Api.Reports;
using Game.Api.Tests.Ops;
using Game.Api.Tests.Persistence;
using Game.Contracts.Accounts;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.Reports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Game.Api.Tests.Persistence.Journal;

namespace Game.Api.Tests.Reports;

/// <summary>Bug reports from the player to the dashboard (ADR 041), against a real PostgreSQL.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class ReportTests(PostgresFixture postgres)
{
    private const string Hidden = "<img src=x onerror=alert(1)>";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<TestApi> ApiAsync(PostgresFixture postgres, params (string Key, string Value)[] settings)
    {
        var all = settings.ToDictionary(s => s.Key, s => (string?)s.Value);
        all.TryAdd("RateLimits:ReportTriesPerTenMinutes", "100000");
        all.TryAdd("RateLimits:ReportsPerAddressPerDay", "100000"); // all tests come from one
        return TestApi.CreateAsync(postgres, all);
    }

    private static ReportRequest Report(string text = "The door is shut", string? picture = JpegPictureTests.Baseline) => new()
    {
        text = text, build = "0.4.1", contentHash = "0123456789abcdef0123456789abcdef", device = "ANGLE (Some card), Chrome", framesPerSecond = 59.5f,
        log = "[Map] aldervale\nconnect to 203.0.113.7:7770", picture = picture,
    };

    private static Task<HttpResponseMessage> SendAsync(TestApi api, Player player, object body) =>
        api.SendAsync(HttpMethod.Post, ApiRoutes.Reports, body, player.Access);

    private static async Task<Guid> StoredAsync(TestApi api, Player player, ReportRequest report)
    {
        using var response = await SendAsync(api, player, report);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode} {text}");
        return Guid.Parse((await response.ReadAsync<ReportResponse>(Ct)).id);
    }

    private static Task RefusedAsync(TestApi api, Player player, object body) => api.RefusedAsync(
        HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest, HttpMethod.Post, ApiRoutes.Reports, body, player.Access);

    private static async Task<HttpResponseMessage> DashboardAsync(TestApi api, string route)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, route);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", OpsAccessTests.OpsKey);
        return await api.Http.SendAsync(request, Ct);
    }

    private static async Task<T> SeenAsync<T>(TestApi api, string route)
    {
        using var response = await DashboardAsync(api, route);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {route}: {(int)response.StatusCode} {text}");
        return JsonSerializer.Deserialize<T>(text, Json)!;
    }

    private static string With(string route, Guid id) => route.Replace("{id:guid}", id.ToString(), StringComparison.Ordinal);

    [Fact]
    public async Task AReport_IsSeenOnTheDashboard_Cleaned_WithPictureAndLog()
    {
        await using var api = await ApiAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        var report = Report(Hidden + " mail me at some.body@example.org\nsecond line\0\u202Eevil");
        report.characterId = character;
        report.serverId = server.ServerId;
        report.mapId = "aldervale";
        (report.x, report.y, report.z) = (1.5f, 2f, -30f);
        report.device += " https://example.org";
        var id = await StoredAsync(api, player, report);

        var row = Assert.Single((await SeenAsync<OpsReportList>(api, ApiRoutes.OpsReports)).Reports);
        Assert.Equal((id, Guid.Parse(player.AccountId), player.Name, (Guid?)Guid.Parse(character), true, true),
            (row.Id, row.AccountId, row.AccountName, row.CharacterId, row.HasPicture, row.HasLog));
        Assert.Equal((await api.CharactersAsync(player)).characters[0].name, row.CharacterName);

        var seen = await SeenAsync<OpsReportDetail>(api, With(ApiRoutes.OpsReport, id));
        Assert.Equal(Hidden + " mail me at [e-mail]\nsecond lineevil", seen.Text); // as text, exactly as written
        Assert.Equal("[Map] aldervale\nconnect to [address]", seen.Log);
        Assert.Equal("ANGLE (Some card), Chrome [address]", seen.Device);
        Assert.Equal(report.contentHash, seen.Content);
        Assert.Equal((Guid?)Guid.Parse(server.RunId), seen.RunId);
        Assert.Equal((1.5f, 2f, -30f, "aldervale"), (seen.X, seen.Y, seen.Z, seen.Report.MapId));
        Assert.Equal(1, (await SeenAsync<OpsOverview>(api, ApiRoutes.OpsOverview)).ReportsLastDay);

        using var picture = await DashboardAsync(api, With(ApiRoutes.OpsReportPicture, id));
        Assert.Equal(HttpStatusCode.OK, picture.StatusCode);
        Assert.Equal("image/jpeg", picture.Content.Headers.ContentType?.ToString());
        Assert.Equal("nosniff", picture.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.StartsWith("default-src 'none'; sandbox", picture.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Equal("no-store", picture.Headers.CacheControl?.ToString());
        Assert.Equal(JpegPicture.Read(Convert.FromBase64String(JpegPictureTests.Baseline)), await picture.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task WithoutAPicture_AndFromTheMenu()
    {
        await using var api = await ApiAsync(postgres);
        var player = await api.RegisterAsync();
        var id = await StoredAsync(api, player, new ReportRequest { text = "No picture" });
        var seen = await SeenAsync<OpsReportDetail>(api, With(ApiRoutes.OpsReport, id));
        Assert.Equal((false, false, (string?)null, (string?)null, (Guid?)null), (seen.Report.HasPicture, seen.Report.HasLog, seen.Log, seen.Report.MapId, seen.RunId));
        using var picture = await DashboardAsync(api, With(ApiRoutes.OpsReportPicture, id));
        Assert.Equal(HttpStatusCode.NotFound, picture.StatusCode);
        using var unknown = await DashboardAsync(api, With(ApiRoutes.OpsReport, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    /// <summary>A client can say anything about itself: only what the API can check is stored as a fact.</summary>
    [Fact]
    public async Task WhatAClientClaims_IsNotBelieved()
    {
        await using var api = await ApiAsync(postgres);
        var (server, _, character) = await api.PlayingAsync();
        var other = await api.RegisterAsync();
        var report = Report();
        report.characterId = character; // somebody else's
        report.serverId = server.ServerId; // where this account is not
        report.contentHash = "<b>";
        report.mapId = string.Concat(Enumerable.Repeat("mm ", 160));
        report.build = string.Concat(Enumerable.Repeat("bb ", 160));
        report.device = string.Concat(Enumerable.Repeat("dd ", 160));
        var body = JsonSerializer.Serialize(report, HealthJson.ContractJson)
            .Replace("\"framesPerSecond\":59.5", "\"framesPerSecond\":1e99", StringComparison.Ordinal)
            .Replace("\"x\":0", "\"x\":-1e99", StringComparison.Ordinal);
        using var response = await SendAsync(api, other, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = Guid.Parse((await response.ReadAsync<ReportResponse>(Ct)).id);
        var seen = await SeenAsync<OpsReportDetail>(api, With(ApiRoutes.OpsReport, id));
        Assert.Equal((null, null, "", 0f, 0f), (seen.Report.CharacterId, seen.RunId, seen.Content, seen.X, seen.Report.FramesPerSecond));
        Assert.Equal((Character.MapIdMaxLength, GameServerRun.BuildMaxLength, BugReport.DeviceMaxLength),
            (seen.Report.MapId!.Length, seen.Report.Build.Length, seen.Device.Length));
    }

    [Fact]
    public async Task WhatIsWrong_IsRefused()
    {
        await using var api = await ApiAsync(postgres);
        var player = await api.RegisterAsync();
        await RefusedAsync(api, player, Report(""));
        await RefusedAsync(api, player, Report(" \n "));
        await RefusedAsync(api, player, Report("\u202E\0"));
        await RefusedAsync(api, player, Report(new string('a', ReportRules.MaxTextLength + 1)));
        await RefusedAsync(api, player, Report(picture: "not base64!"));
        await RefusedAsync(api, player, Report(picture: Convert.ToBase64String("<html><script>alert(1)</script>"u8)));
        await RefusedAsync(api, player, Report(picture: Convert.ToBase64String(new byte[ReportRules.MaxPictureBytes + 1])));
        var long_ = Report();
        long_.log = new string('a', ReportRules.MaxLogLength + 1);
        await RefusedAsync(api, player, long_);
        await RefusedAsync(api, player, "[]");
        await RefusedAsync(api, player, "{\"text\":\"\\ud800\"}");
        Assert.Equal(0, await api.DbAsync(db => db.BugReports.CountAsync(Ct)));

        // The largest that is allowed, also when cleaning makes it longer.
        var most = Report(string.Concat(Enumerable.Repeat("a@b ", ReportRules.MaxTextLength / 4)));
        most.log = string.Concat(Enumerable.Repeat("a@b\n", ReportRules.MaxLogLength / 4));
        var id = await StoredAsync(api, player, most);
        var seen = await SeenAsync<OpsReportDetail>(api, With(ApiRoutes.OpsReport, id));
        Assert.InRange(seen.Text.Length, 900, ReportRules.MaxTextLength);
        Assert.InRange(seen.Log!.Length, 39_000, ReportRules.MaxLogLength);
        Assert.DoesNotContain("a@b", seen.Text + seen.Log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnlyAPlayerWhoIsLoggedIn_CanSend()
    {
        await using var api = await ApiAsync(postgres);
        await api.RefusedAsync(HttpStatusCode.Unauthorized, ApiErrorCodes.Unauthorized, HttpMethod.Post, ApiRoutes.Reports, Report(), null);
        await api.RefusedAsync(HttpStatusCode.Unauthorized, ApiErrorCodes.Unauthorized, HttpMethod.Post, ApiRoutes.Reports, Report(), OpsAccessTests.OpsKey);
        // And nobody reads them through the player's route.
        var player = await api.RegisterAsync();
        using var read = await api.SendAsync(HttpMethod.Get, ApiRoutes.Reports, null, player.Access);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, read.StatusCode);
    }

    [Fact]
    public async Task ThreeInTenMinutes_AndTenADay_AlsoAfterARestart()
    {
        await using var api = await ApiAsync(postgres);
        var player = await api.RegisterAsync();
        var other = await api.RegisterAsync();
        var small = Report(picture: null);

        async Task WaitAsync(TestApi where, int from, int to)
        {
            using var response = await SendAsync(where, player, small);
            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            Assert.InRange(response.Headers.RetryAfter!.Delta!.Value.TotalSeconds, from, to);
        }

        for (var i = 0; i < 3; i++)
        {
            await StoredAsync(api, player, small);
            api.Clock.Advance(60);
        }

        await WaitAsync(api, 419, 420); // the first one was three minutes ago
        await StoredAsync(api, other, small); // each for itself
        await using (var again = api.Another(new Dictionary<string, string?> { ["RateLimits:ReportTriesPerTenMinutes"] = "100000" }))
        {
            await WaitAsync(again, 419, 420);
        }

        // An access token is good for a few minutes only.
        async Task AgainAsync()
        {
            var login = await api.OkAsync<AuthResponse>(
                HttpMethod.Post, ApiRoutes.AuthLogin, new CredentialsRequest { name = player.Name, password = "correct horse" }, null);
            player = player with { Access = login.accessToken };
        }

        api.Clock.Advance(421);
        for (var i = 0; i < 7; i++)
        {
            await AgainAsync();
            await StoredAsync(api, player, small);
            api.Clock.Advance(601);
        }

        await AgainAsync();
        await WaitAsync(api, 20 * 3600, 24 * 3600);
        Assert.Equal(11, await api.DbAsync(db => db.BugReports.CountAsync(Ct)));
        api.Clock.Advance(24 * 3600);
        await AgainAsync();
        await StoredAsync(api, player, small);
    }

    [Fact]
    public async Task ManyAtOnce_AreCountedOneAfterTheOther()
    {
        await using var api = await ApiAsync(postgres);
        var player = await api.RegisterAsync();
        var answers = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => SendAsync(api, player, Report(picture: null))));
        Assert.Equal(3, answers.Count(a => a.StatusCode == HttpStatusCode.Created));
        Assert.Equal(9, answers.Count(a => a.StatusCode == HttpStatusCode.TooManyRequests));
        Assert.Equal(3, await api.DbAsync(db => db.BugReports.CountAsync(Ct)));
    }

    /// <summary>Refused ones count too, before the body is read.</summary>
    [Fact]
    public async Task ManyWrongOnes_AreStoppedAsWell()
    {
        await using var api = await ApiAsync(postgres, ("RateLimits:ReportTriesPerTenMinutes", "4"));
        var player = await api.RegisterAsync();
        for (var i = 0; i < 4; i++)
        {
            await RefusedAsync(api, player, "no json");
        }

        await api.RefusedAsync(HttpStatusCode.TooManyRequests, ApiErrorCodes.TooManyRequests, HttpMethod.Post, ApiRoutes.Reports, "no json", player.Access);
    }

    /// <summary>One address can make many accounts. Also counted before the body is read.</summary>
    [Fact]
    public async Task ManyAccountsOfOneAddress_ShareALimit()
    {
        await using var api = await ApiAsync(postgres, ("RateLimits:ReportsPerAddressPerDay", "4"));
        var first = await api.RegisterAsync();
        for (var i = 0; i < 3; i++)
        {
            await StoredAsync(api, first, Report(picture: null));
        }

        await StoredAsync(api, await api.RegisterAsync(), Report(picture: null));
        await api.RefusedAsync(
            HttpStatusCode.TooManyRequests, ApiErrorCodes.TooManyRequests, HttpMethod.Post, ApiRoutes.Reports, "no json", (await api.RegisterAsync()).Access);
        Assert.Equal(4, await api.DbAsync(db => db.BugReports.CountAsync(Ct)));
    }

    /// <summary>The answer got lost and the player presses Send again: one report, also when its account may send no more.</summary>
    [Fact]
    public async Task TheSameReportTwice_IsStoredOnce()
    {
        await using var api = await ApiAsync(postgres);
        var (player, other) = (await api.RegisterAsync(), await api.RegisterAsync());
        var report = Report();
        report.id = Guid.NewGuid().ToString();
        var id = Guid.Parse(report.id);
        var many = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => StoredAsync(api, player, report)));
        Assert.All(many, stored => Assert.Equal(id, stored));
        await StoredAsync(api, player, Report());
        await StoredAsync(api, player, Report());
        report.picture = null;
        Assert.Equal(id, await StoredAsync(api, player, report));
        Assert.Equal(3, await api.DbAsync(db => db.BugReports.CountAsync(Ct)));

        // Somebody else's id: a report of its own, and the first one is untouched.
        report.text = "Mine";
        var mine = await StoredAsync(api, other, report);
        Assert.NotEqual(id, mine);
        Assert.Equal("The door is shut", (await SeenAsync<OpsReportDetail>(api, With(ApiRoutes.OpsReport, id))).Text);
        Assert.Equal("Mine", (await SeenAsync<OpsReportDetail>(api, With(ApiRoutes.OpsReport, mine))).Text);

        foreach (var none in new[] { "", "door", Guid.Empty.ToString() })
        {
            var from = await api.RegisterAsync();
            report.id = none;
            Assert.NotEqual(await StoredAsync(api, from, report), await StoredAsync(api, from, report));
        }
    }

    [Fact]
    public async Task OldPicturesAndLogsGo_TheTextStaysAYear()
    {
        await using var api = await ApiAsync(postgres);
        var player = await api.RegisterAsync();
        var id = await StoredAsync(api, player, Report());
        var cleanup = api.Factory.Services.GetRequiredService<ReportCleanup>();
        Task<BugReport?> StoredNowAsync() => api.DbAsync(db => db.BugReports.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, Ct));

        api.Clock.Advance(30 * 86400 - 60);
        await cleanup.RoundAsync(Ct);
        var before = await StoredNowAsync();
        Assert.NotNull(before!.Picture);
        Assert.NotNull(before.Log);

        api.Clock.Advance(120);
        await cleanup.RoundAsync(Ct);
        var after = await StoredNowAsync();
        Assert.Null(after!.Picture);
        Assert.Null(after.Log);
        Assert.Equal("The door is shut", after.Text);

        api.Clock.Advance(336 * 86400);
        await cleanup.RoundAsync(Ct);
        Assert.Null(await StoredNowAsync());
    }

    /// <summary>The round is really started with the API, and a database that is away does not stop it.</summary>
    [Fact]
    public async Task TheCleanUp_RunsByItself_AndSurvivesAnError()
    {
        await using var api = await ApiAsync(postgres);
        Assert.Contains(api.Factory.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>(), s => s is ReportCleanup);
        await using var broken = new TestApi(ContentTestClient.NoDatabase);
        await broken.Factory.Services.GetRequiredService<ReportCleanup>().RoundAsync(Ct);
    }

    [Fact]
    public async Task OnlyTheNewestPicturesAndLogsAreKept()
    {
        await using var api = await ApiAsync(postgres, ("Reports:MaxPictures", "2"), ("Reports:MaxLogs", "3"));
        var ids = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            ids.Add(await StoredAsync(api, await api.RegisterAsync(), Report()));
            api.Clock.Advance(1);
        }

        var stored = (await SeenAsync<OpsReportList>(api, ApiRoutes.OpsReports)).Reports;
        ids.Reverse();
        Assert.Equal(ids, stored.Select(r => r.Id));
        Assert.Equal([true, true, false, false, false], stored.Select(r => r.HasPicture));
        Assert.Equal([true, true, true, false, false], stored.Select(r => r.HasLog));
    }

    /// <summary>Who sends many loses its own pictures first, and only when there are too many of all.</summary>
    [Fact]
    public async Task OneAccount_DoesNotPushOutThePicturesOfOthers()
    {
        await using var api = await ApiAsync(
            postgres, ("Reports:MaxPictures", "7"), ("Reports:MaxLogs", "14"), ("Reports:PerTenMinutes", "1000"), ("Reports:PerDay", "1000"));
        var (one, many) = (await api.RegisterAsync(), await api.RegisterAsync());
        async Task<Guid> NextAsync(Player player)
        {
            api.Clock.Advance(1);
            return await StoredAsync(api, player, Report());
        }

        var others = new List<Guid> { await NextAsync(one), await NextAsync(one) };
        var own = new List<Guid>();
        async Task<(int Pictures, int Logs)> OwnAsync()
        {
            var stored = (await SeenAsync<OpsReportList>(api, ApiRoutes.OpsReports)).Reports.ToDictionary(r => r.Id);
            Assert.All(others, id => Assert.True(stored[id].HasPicture && stored[id].HasLog));
            var (pictures, logs) = (own.Count(id => stored[id].HasPicture), own.Count(id => stored[id].HasLog));
            Assert.All(own.TakeLast(pictures), id => Assert.True(stored[id].HasPicture)); // its newest
            Assert.All(own.TakeLast(logs), id => Assert.True(stored[id].HasLog));
            return (pictures, logs);
        }

        for (var i = 0; i < 5; i++)
        {
            own.Add(await NextAsync(many));
        }

        Assert.Equal((5, 5), await OwnAsync()); // room for all
        for (var i = 0; i < 9; i++)
        {
            own.Add(await NextAsync(many));
        }

        Assert.Equal((5, 12), await OwnAsync());
        others.Add(await NextAsync(await api.RegisterAsync()));
        others.Add(await NextAsync(await api.RegisterAsync()));
        Assert.Equal((3, 10), await OwnAsync());
    }

    [Fact]
    public async Task OnlyTheNewestReportsAreKept()
    {
        await using var api = await ApiAsync(postgres, ("Reports:MaxReports", "2"));
        var ids = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            ids.Add(await StoredAsync(api, await api.RegisterAsync(), Report(picture: null)));
            api.Clock.Advance(1);
        }

        Assert.Equal([ids[3], ids[2]], (await SeenAsync<OpsReportList>(api, ApiRoutes.OpsReports)).Reports.Select(r => r.Id));
    }

    [Fact]
    public async Task TheList_IsPagedByKey_AlsoWhenTwoCameAtTheSameMoment()
    {
        await using var api = await ApiAsync(postgres);
        var account = Guid.Parse((await api.RegisterAsync()).AccountId);
        await api.DbAsync(async db =>
        {
            for (var i = 0; i < OpsReader.PageSize + 3; i++)
            {
                db.BugReports.Add(new BugReport { Id = Guid.NewGuid(), AccountId = account, At = api.Clock.GetUtcNow(), Text = "same moment", Build = "", ContentHash = "", Device = "" });
            }

            return await db.SaveChangesAsync(Ct);
        });
        var first = await SeenAsync<OpsReportList>(api, ApiRoutes.OpsReports);
        var second = await SeenAsync<OpsReportList>(api, $"{ApiRoutes.OpsReports}?before={Uri.EscapeDataString(first.Next!.Value.ToString("O"))}&beforeId={first.NextId}");
        Assert.Equal((OpsReader.PageSize, 3, (DateTimeOffset?)null), (first.Reports.Count, second.Reports.Count, second.Next));
        Assert.Empty(first.Reports.Select(r => r.Id).Intersect(second.Reports.Select(r => r.Id)));
        using var wrong = await DashboardAsync(api, ApiRoutes.OpsReports + "?before=yesterday");
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
    }

    /// <summary>"Item changes" shows this character only, in this time only, from the runs and from the menu.</summary>
    [Fact]
    public async Task ItemChanges_ShowWhatOneCharacterGotAndGaveInATime()
    {
        await using var api = await ApiAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        var before = NewId();
        await server.StoreAsync(Found(before, "weapon.ak47", character, 0));
        api.Clock.Advance(3600);
        var from = api.Clock.GetUtcNow();
        var inside = NewId();
        await server.StoreAsync(Found(inside, "weapon.pistol_light", character, 1));
        var menu = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        await api.DbAsync(async db =>
        {
            foreach (var (id, owner) in new[] { (menu, Guid.Parse(character)), (foreign, Guid.NewGuid()) })
            {
                db.ItemAudit.Add(new ItemAuditEntry
                {
                    ItemId = id, DefinitionId = "weapon.ak47", Reason = "move", FromOwner = "stash", FromId = Guid.Parse(player.AccountId),
                    ToOwner = "character", ToId = owner, First = true, At = from.AddSeconds(1), AttachmentsBefore = null, AttachmentsAfter = "attachment.silencer",
                });
            }

            return await db.SaveChangesAsync(Ct);
        });
        api.Clock.Advance(60);

        static string At(DateTimeOffset time) => Uri.EscapeDataString(time.ToString("O"));
        var route = $"{OpsEndpoints.ItemChanges}?character={character}";
        var hour = await SeenAsync<OpsItemChanges>(api, $"{route}&from={At(from)}&to={At(from.AddMinutes(1))}");
        Assert.Equal([menu, Guid.Parse(inside)], hour.Changes.Select(c => c.ItemId));
        Assert.Equal(("attachment.silencer", null, (Guid?)null), (hour.Changes[0].PartsAfter, hour.Changes[0].PartsBefore, hour.Changes[0].RunId));
        Assert.True(hour.Names.ContainsKey(Guid.Parse(server.RunId)));
        Assert.Null(hour.Next);
        Assert.Equal(3, (await SeenAsync<OpsItemChanges>(api, route)).Changes.Count); // the last day
        Assert.Single((await SeenAsync<OpsItemChanges>(api, $"{route}&beforeId={hour.Changes[1].Id}")).Changes); // older than that one

        // At most a month at once.
        var month = await SeenAsync<OpsItemChanges>(api, $"{route}&from={At(from.AddYears(-1))}&to={At(from)}");
        Assert.Equal(TimeSpan.FromDays(OpsReader.MaxSpanDays), month.To - month.From);
        foreach (var wrong in new[] { OpsEndpoints.ItemChanges, route + "&from=x", $"{route}&from={At(from)}&to={At(from.AddDays(-1))}", OpsEndpoints.ItemChanges + "?character=1" })
        {
            using var response = await DashboardAsync(api, wrong);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using var nobody = await DashboardAsync(api, $"{OpsEndpoints.ItemChanges}?character={Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, nobody.StatusCode);
    }

    /// <summary>Only Kestrel keeps to the size limit, so this one runs on a real port.</summary>
    [Fact]
    public async Task ABodyAboveTheLimit_IsNotRead()
    {
        await using var normal = await ApiAsync(postgres);
        var player = await normal.RegisterAsync();
        await using var factory = new ApiFactory(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = await normal.DbAsync(db => Task.FromResult(db.Database.GetConnectionString()!)),
            ["Auth:JwtSecret"] = TestApi.JwtSecret,
            ["Auth:GameServerServiceToken"] = TestApi.ServiceToken,
        }, normal.Clock);
        factory.UseKestrel(0);
        factory.StartServer();
        using var http = new HttpClient { BaseAddress = factory.ClientOptions.BaseAddress };
        http.DefaultRequestHeaders.Authorization = new("Bearer", player.Access);
        http.DefaultRequestHeaders.ExpectContinue = true;
        foreach (var (bytes, tooLarge) in new[] { (ReportRules.MaxBodyBytes + 1, true), (ReportRules.MaxBodyBytes - 100, false) })
        {
            using var body = new StringContent(new string(' ', bytes) + "{\"text\":", Encoding.UTF8, "application/json");
            using var response = await http.PostAsync(ApiRoutes.Reports, body, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(tooLarge, (await response.Content.ReadAsStringAsync(Ct)).Contains("too large", StringComparison.Ordinal));
        }
    }
}
