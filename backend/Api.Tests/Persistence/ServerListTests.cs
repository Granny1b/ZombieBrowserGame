using System.Net;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Game.Contracts.Servers;

namespace Game.Api.Tests.Persistence;

/// <summary>The list of servers for players, and what a server says about itself (ADR 036).</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class ServerListTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<ServerDto[]> ListAsync(TestApi api, Player player) =>
        (await api.OkAsync<ServerListResponse>(HttpMethod.Get, ApiRoutes.Servers, null, player.Access)).servers;

    [Fact]
    public async Task TheList_HasTheServersThatRun_WithTheirPlayers()
    {
        await using var api = await TestApi.CreateAsync(postgres, new()
        {
            ["Servers:1:Name"] = "Alder Vale", ["Servers:1:Places"] = "24", ["Servers:10:Places"] = "many",
        });
        var watcher = await api.RegisterAsync();
        Assert.Empty(await ListAsync(api, watcher));
        api.Clock.Advance(3);

        await api.StartServerAsync("10", "map_b");
        var (server, player, _) = await api.PlayingAsync();
        var list = await ListAsync(api, watcher);
        Assert.Equal(["1", "10"], list.Select(s => s.id));
        Assert.Equal(("Alder Vale", "alder_vale", 1, 24), (list[0].name, list[0].mapId, list[0].players, list[0].places));
        Assert.Equal(("Server 10", "map_b", 0, 0), (list[1].name, list[1].mapId, list[1].players, list[1].places));

        using (var raw = await api.SendAsync(HttpMethod.Get, ApiRoutes.Servers, null, watcher.Access))
        {
            var text = await raw.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain(player.Name, text, StringComparison.Ordinal);
            Assert.DoesNotContain(server.RunId, text, StringComparison.Ordinal);
        }

        // Kept for three seconds: the second join shows after them.
        var other = await api.RegisterAsync();
        await server.JoinAsync(other, await api.CreateCharacterAsync(other));
        Assert.Equal(1, (await ListAsync(api, watcher))[0].players);
        api.Clock.Advance(3);
        Assert.Equal(2, (await ListAsync(api, watcher))[0].players);

        // Started again: only the new run counts.
        await api.StartServerAsync();
        api.Clock.Advance(3);
        Assert.Equal(["1", "10"], (await ListAsync(api, watcher)).Select(s => s.id));
        Assert.Equal(0, (await ListAsync(api, watcher))[0].players);
    }

    [Fact]
    public async Task AServer_ThatIsSilent_IsNotInTheList()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var watcher = await api.RegisterAsync();
        var one = await api.StartServerAsync("1");
        await api.StartServerAsync("2");
        api.Clock.Advance(100);
        await one.StoreAsync();
        api.Clock.Advance(21); // 121 s without a word from server 2
        Assert.Equal(["1"], (await ListAsync(api, watcher)).Select(s => s.id));
    }

    [Fact]
    public async Task AStatus_IsForAnOpenRun()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var first = await api.StartServerAsync();
        var second = await api.StartServerAsync();
        var status = new ServerStatusRequest { players = 3, places = 24, ticksPerSecond = 30 };
        using (var response = await SendAsync(api, second.RunId, status))
        {
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        await RefusedAsync(HttpStatusCode.Conflict, ApiErrorCodes.RunEnded, first.RunId, status);
        await RefusedAsync(HttpStatusCode.NotFound, ApiErrorCodes.RunEnded, Journal.NewId(), status);

        Task RefusedAsync(HttpStatusCode code, string why, string run, object body) =>
            api.RefusedAsync(code, why, HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.GameServerStatus, run), body, TestApi.ServiceToken);
    }

    [Theory]
    [InlineData("{\"players\":-1}")]
    [InlineData("{\"tickP99Ms\":1e30}")]
    [InlineData("{\"players\":\"many\"}")]
    [InlineData("[]")]
    [InlineData("null")]
    public async Task AStatus_WithNonsense_Is400(string body)
    {
        await using var api = new TestApi(ContentTestClient.NoDatabase);
        await api.RefusedAsync(HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest, HttpMethod.Post,
            ApiRoutes.WithId(ApiRoutes.GameServerStatus, Journal.NewId()), body, TestApi.ServiceToken);
    }

    /// <summary>A status says nothing about the saves: only the journal keeps a run from counting as lost.</summary>
    [Fact]
    public async Task AStatus_DoesNotKeepARunAlive()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var watcher = await api.RegisterAsync();
        var server = await api.StartServerAsync();
        api.Clock.Advance(119);
        using (await SendAsync(api, server.RunId, new ServerStatusRequest()))
        {
        }

        api.Clock.Advance(2);
        Assert.Empty(await ListAsync(api, watcher));
    }

    private static Task<HttpResponseMessage> SendAsync(TestApi api, string run, ServerStatusRequest status) =>
        api.SendAsync(HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.GameServerStatus, run), status, TestApi.ServiceToken);
}
