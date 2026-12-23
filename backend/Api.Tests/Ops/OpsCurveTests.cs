using System.Net.Http.Headers;
using System.Text.Json;
using Game.Api.GameServers;
using Game.Api.Ops;
using Game.Api.Tests.Persistence;
using Game.Contracts.Api;
using Game.Contracts.GameServer;
using Microsoft.Extensions.DependencyInjection;

namespace Game.Api.Tests.Ops;

/// <summary>The curves of the game servers and the times of the answers (ADR 036). In memory: no database.</summary>
public sealed class OpsCurveTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly TestClock _clock = new();

    [Fact]
    public void APoint_KeepsTheWorstOfItsTwoMinutes_AndTheMeanOfTheTraffic()
    {
        var store = new ServerStatusStore(_clock);
        AlignTo(120);
        store.Add("1", new ServerStatusRequest { players = 5, ticksPerSecond = 30, tickP99Ms = 8, kilobytesOutPerSecond = 100 });
        _clock.Advance(15);
        store.Add("1", new ServerStatusRequest { players = 4, ticksPerSecond = 22.04f, tickP99Ms = 41.26f, kilobytesOutPerSecond = 200 });
        _clock.Advance(15);
        store.Add("1", new ServerStatusRequest { players = 4, ticksPerSecond = 30, tickP99Ms = 9, kilobytesOutPerSecond = 300 });

        var day = Assert.Single(store.Read());
        Assert.Equal(("1", 4, 30d), (day.ServerId, day.Players, day.TicksPerSecond)); // the newest one
        Assert.Equal((5, 22, 41.3, 200), (day.Curves.Players[^1], day.Curves.TicksPerSecond[^1], day.Curves.TickP99Ms[^1], day.Curves.KilobytesOut[^1]));
        Assert.Null(day.Curves.Players[^2]);
        Assert.Equal(ServerStatusStore.Points, day.Curves.Players.Length);
    }

    [Fact]
    public void ADay_ForgetsWhatIsOlder_AndShowsAGapWhereNothingCame()
    {
        var store = new ServerStatusStore(_clock);
        AlignTo(120);
        store.Add("1", new ServerStatusRequest { players = 7 });
        _clock.Advance(3600);
        store.Add("1", new ServerStatusRequest { players = 8 });
        var curve = store.Read()[0].Curves.Players;
        Assert.Equal((7, null, 8), (curve[^31], curve[^30], curve[^1]));

        _clock.Advance(24 * 3600 - 3600); // the first point is exactly a day old now, and its place in the ring is due
        curve = store.Read()[0].Curves.Players;
        Assert.Equal(8, Assert.Single(curve, p => p is not null));
        Assert.Equal(8, curve[^(1 + 23 * 30)]);

        _clock.Advance(3600);
        Assert.Empty(store.Read());
    }

    [Fact]
    public void ManyServerIds_DoNotFillTheMemory()
    {
        var store = new ServerStatusStore(_clock);
        for (var i = 0; i < ServerStatusStore.MaxServers + 5; i++)
        {
            store.Add("s" + i, new ServerStatusRequest());
            _clock.Advance(1);
        }

        var kept = store.Read().Select(d => d.ServerId).ToList();
        Assert.Equal(ServerStatusStore.MaxServers, kept.Count);
        Assert.DoesNotContain("s4", kept);
        Assert.Contains("s5", kept);
    }

    [Fact]
    public void AnswerTimes_ForTheHourAndTheDay()
    {
        var store = new RequestTimeStore(_clock);
        for (var i = 0; i < 98; i++)
        {
            store.Add("GET /a", TimeSpan.FromMilliseconds(10), false);
        }

        store.Add("GET /a", TimeSpan.FromMilliseconds(500), true);
        store.Add("GET /a", TimeSpan.FromMilliseconds(500), false);
        store.Add("GET /b", TimeSpan.FromMilliseconds(1), false);
        var times = store.Read();
        Assert.Equal(["GET /a", "GET /b"], times.Select(t => t.Route)); // slowest first
        var day = times[0].Day;
        Assert.Equal((100, 500, 1), (day.Answers, day.MaxMs, day.Failed));
        Assert.InRange(day.P50Ms, 10, 12.5);
        Assert.InRange(day.P99Ms, 400, 500);
        Assert.Equal(1, times[1].Day.P99Ms); // never above the slowest

        _clock.Advance(2 * 3600);
        store.Add("GET /a", TimeSpan.FromHours(1), false); // longer than the last step
        times = store.Read();
        Assert.Equal((101, 1), (times[0].Day.Answers, times[0].Hour.Answers));
        Assert.Equal(0, times[1].Hour.Answers);

        _clock.Advance(24 * 3600);
        Assert.Empty(store.Read());
    }

    /// <summary>A route takes "gEt" too: counted by what the caller typed, every spelling would be a new entry.</summary>
    [Fact]
    public async Task AnotherSpellingOfTheMethod_IsTheSameRoute()
    {
        await using var api = new TestApi(ContentTestClient.NoDatabase);
        foreach (var method in new[] { "GET", "gEt", "geT" })
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), ApiRoutes.HealthLive);
            using var response = await api.Http.SendAsync(request, TestContext.Current.CancellationToken);
            Assert.True(response.IsSuccessStatusCode, $"{method}: {response.StatusCode}");
        }

        var route = Assert.Single(api.Factory.Services.GetRequiredService<RequestTimeStore>().Read());
        Assert.Equal(("GET " + ApiRoutes.HealthLive, 3L), (route.Route, route.Day.Answers));
    }

    [Fact]
    public async Task TheHostAnswer_HasTheCurvesAndTheTimes_WithoutADatabaseOrAnAddress()
    {
        await using var api = new TestApi(ContentTestClient.NoDatabase, settings: new() { ["Auth:OpsToken"] = OpsAccessTests.OpsKey });
        api.Factory.Services.GetRequiredService<ServerStatusStore>().Add("1", new ServerStatusRequest { players = 3, places = 24 });
        var secret = Journal.NewId();
        using (await api.SendAsync(HttpMethod.Get, ApiRoutes.WithId(ApiRoutes.Character, secret)))
        using (await api.SendAsync(HttpMethod.Get, "/api/nothing/" + secret))
        {
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, ApiRoutes.OpsHost);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", OpsAccessTests.OpsKey);
        using var response = await api.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var view = JsonSerializer.Deserialize<OpsHostView>(text, Json)!;
        Assert.Equal((3, 24), (Assert.Single(view.Servers).Players, view.Servers[0].Places));
        Assert.Equal(1, Assert.Single(view.Routes, r => r.Route == RequestTimeStore.NoRoute).Day.Answers);
        Assert.Contains(view.Routes, r => r.Route.StartsWith("GET ", StringComparison.Ordinal) && r.Route.Contains("characters/{id", StringComparison.Ordinal));
        Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
    }

    private void AlignTo(int seconds) => _clock.Advance(seconds - (int)(_clock.GetUtcNow().ToUnixTimeSeconds() % seconds));
}
