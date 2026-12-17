using System.Net;
using Game.Contracts.Api;
using Game.Contracts.Characters;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Game.Contracts.Stash;
using Microsoft.EntityFrameworkCore;
using static Game.Api.Tests.Persistence.Journal;

namespace Game.Api.Tests.Persistence;

/// <summary>
/// Two things at the same moment (ADR 010 G1, V3). A race does not happen every time, so each is tried many times; what must
/// hold has to hold every time.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class ConcurrencyTests(PostgresFixture postgres)
{
    private const int Tries = 15;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> CodeAsync(HttpResponseMessage response) =>
        response.IsSuccessStatusCode ? "ok" : (await response.ReadAsync<ApiErrorResponse>(Ct)).code;

    private static async Task<string[]> CodesAsync(params Task<HttpResponseMessage>[] calls)
    {
        var codes = new List<string>();
        foreach (var response in await Task.WhenAll(calls))
        {
            codes.Add(await CodeAsync(response));
        }

        return [.. codes];
    }

    private static Task<HttpResponseMessage> MoveAsync(TestApi api, string route, Player player, string character, string item) =>
        api.SendAsync(HttpMethod.Post, route, new StashMoveRequest { characterId = character, itemId = item }, player.Access);

    [Fact]
    public async Task TwoServers_SameCharacterAtOnce_OneGetsIt()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (one, two) = (await api.StartServerAsync("1"), await api.StartServerAsync("2"));
        for (var i = 0; i < Tries; i++)
        {
            var player = await api.RegisterAsync();
            var character = await api.CreateCharacterAsync(player);
            var (a, b) = (await api.PlantTicketAsync(player, character, "1"), await api.PlantTicketAsync(player, character, "2"));

            var codes = await CodesAsync(one.RedeemAsync(a), two.RedeemAsync(b));

            Assert.Equal([ApiErrorCodes.InWorld, "ok"], codes.Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public async Task OneTicket_ManyTimesAtOnce_WorksOnce()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var server = await api.StartServerAsync();
        for (var i = 0; i < Tries; i++)
        {
            var player = await api.RegisterAsync();
            var ticket = await api.TicketAsync(player, await api.CreateCharacterAsync(player));

            var codes = await CodesAsync([.. Enumerable.Range(0, 5).Select(_ => server.RedeemAsync(ticket))]);

            Assert.Equal(1, codes.Count(c => c == "ok"));
            Assert.Equal(4, codes.Count(c => c == ApiErrorCodes.TicketRefused));
        }
    }

    /// <summary>A game server that asks again before the first answer came: the same answer each time, and one session.</summary>
    [Fact]
    public async Task OneTicket_SameRequestManyTimesAtOnce_IsOneJoin()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var server = await api.StartServerAsync();
        for (var i = 0; i < Tries; i++)
        {
            var player = await api.RegisterAsync();
            var ticket = await api.TicketAsync(player, await api.CreateCharacterAsync(player));
            var request = NewId();

            var codes = await CodesAsync([.. Enumerable.Range(0, 5).Select(_ => server.RedeemAsync(ticket, request))]);

            Assert.All(codes, c => Assert.Equal("ok", c));
        }

        Assert.Equal(Tries, await api.DbAsync(db => db.WorldSessions.CountAsync(Ct)));
    }

    [Fact]
    public async Task ManyCharacters_MadeAtOnce_StopAtTheLimit()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        for (var i = 0; i < Tries; i++)
        {
            var player = await api.RegisterAsync();

            var codes = await CodesAsync([.. Enumerable.Range(0, 6).Select(_ => api.SendAsync(
                HttpMethod.Post, ApiRoutes.Characters, new CreateCharacterRequest { name = TestApi.NewName() }, player.Access))]);

            Assert.Equal(3, codes.Count(c => c == "ok"));
            Assert.Equal(3, codes.Count(c => c == ApiErrorCodes.TooManyCharacters));
            Assert.Equal(3, (await api.CharactersAsync(player)).characters.Length);
        }
    }

    /// <summary>The same item into the stash and out of it, for two characters, all at once: it is in one place afterwards.</summary>
    [Fact]
    public async Task OneItem_MovedManyTimesAtOnce_IsInOnePlace()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, a) = await api.PlayingAsync();
        var b = await api.CreateCharacterAsync(player);
        var item = NewId();
        await server.StoreAsync(Found(item, Ammo, a, 0, 30), Left(a));
        for (var i = 0; i < Tries; i++)
        {
            var codes = await CodesAsync(
                MoveAsync(api, ApiRoutes.StashDeposit, player, a, item), MoveAsync(api, ApiRoutes.StashWithdraw, player, a, item),
                MoveAsync(api, ApiRoutes.StashDeposit, player, b, item), MoveAsync(api, ApiRoutes.StashWithdraw, player, b, item),
                MoveAsync(api, ApiRoutes.StashDeposit, player, a, item), MoveAsync(api, ApiRoutes.StashWithdraw, player, b, item));

            Assert.All(codes, c => Assert.True(c is "ok" or ApiErrorCodes.ItemGone, c));
            Assert.Equal(1, (await api.StashAsync(player)).Length + (await api.ItemsAsync(player, a)).Length + (await api.ItemsAsync(player, b)).Length);
        }

        await api.AssertAuditTellsAllAsync();
    }

    [Fact]
    public async Task ManyItems_DepositedAtOnce_GetASlotEach()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        var ids = Enumerable.Range(0, 8).Select(_ => NewId()).ToArray();
        await server.StoreAsync([.. ids.Select((id, slot) => Found(id, Ammo, character, slot, 5)), Left(character)]);

        var codes = await CodesAsync([.. ids.Select(id => MoveAsync(api, ApiRoutes.StashDeposit, player, character, id))]);

        Assert.All(codes, c => Assert.Equal("ok", c));
        Assert.Equal(Enumerable.Range(0, 8), (await api.StashAsync(player)).Select(i => i.slot));
    }

    /// <summary>The server loads the character while the menu moves its things: what it was told is what is stored.</summary>
    [Fact]
    public async Task Join_AgainstAMenuMove_OneWaitsForTheOther()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        var item = NewId();
        await server.StoreAsync(Found(item, Ammo, character, 0, 30), Left(character));
        for (var i = 0; i < Tries; i++)
        {
            var ticket = await api.TicketAsync(player, character);
            var route = (await api.StashAsync(player)).Length == 0 ? ApiRoutes.StashDeposit : ApiRoutes.StashWithdraw;
            var joining = server.RedeemAsync(ticket);
            var moving = MoveAsync(api, route, player, character, item);

            var told = await (await joining).ReadAsync<RedeemTicketResponse>(Ct);
            Assert.True(await CodeAsync(await moving) is "ok" or ApiErrorCodes.InWorld);
            Assert.Equal((told.stash.Length, told.items.Length),
                ((await api.StashAsync(player)).Length, (await api.ItemsAsync(player, character)).Length));
            Assert.Equal(1, told.stash.Length + told.items.Length);
            await server.StoreAsync(Left(character));
        }
    }

    [Fact]
    public async Task OneBatch_ManyTimesAtOnce_IsAppliedOnce()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        for (var i = 0; i < Tries; i++)
        {
            var first = i + 1;
            var found = Found(NewId(), Ammo, character, i, 30);
            var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => server.SendAsync(first, found)));
            Assert.All(answers, a => Assert.Equal((HttpStatusCode.OK, (long)first), (a.Status, a.Answer.lastSeq)));
        }

        Assert.Equal(Tries, (await api.ItemsAsync(player, character)).Length);
        await api.AssertAuditTellsAllAsync();
    }

    /// <summary>Several processes with the same server id.</summary>
    [Fact]
    public async Task OneServer_StartedManyTimesAtOnce_HasOneRun()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var runs = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => api.StartServerAsync()));

        Assert.Equal(1, await api.DbAsync(db => db.GameServerRuns.CountAsync(r => r.EndedAt == null, Ct)));
        var answers = await Task.WhenAll(runs.Select(r => r.SendAsync(1)));
        Assert.Equal(1, answers.Count(a => a.Status == HttpStatusCode.OK));
    }

    /// <summary>A restart while the old process still sends: the batch is in completely or not at all, and never afterwards.</summary>
    [Fact]
    public async Task Restart_AgainstABatch_OneWaitsForTheOther()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var server = await api.StartServerAsync();
        var player = await api.RegisterAsync();
        var character = await api.CreateCharacterAsync(player);
        for (var i = 0; i < Tries; i++)
        {
            var had = (await server.JoinAsync(player, character)).items.Length;
            var sending = server.SendAsync(server.Seq + 1,
                Found(NewId(), Ammo, character, i * 2, 30), Found(NewId(), Ammo, character, (i * 2) + 1, 30));
            var starting = api.StartServerAsync();
            var (status, _) = await sending;
            server = await starting;

            var has = (await api.ItemsAsync(player, character)).Length;
            Assert.Equal(status == HttpStatusCode.OK ? had + 2 : had, has);
            Assert.False((await api.CharactersAsync(player)).characters.Single().inWorld);
        }

        await api.AssertAuditTellsAllAsync();
    }

    /// <summary>The players of a lost server all come back in the same second.</summary>
    [Fact]
    public async Task LostServer_ManyPlayersAtOnce_AllGetOut()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var lost = await api.StartServerAsync("1");
        var players = new List<(Player Player, string Character)>();
        for (var i = 0; i < 8; i++)
        {
            var player = await api.RegisterAsync();
            players.Add((player, await api.CreateCharacterAsync(player)));
            await lost.JoinAsync(player, players[^1].Character);
            await lost.StoreAsync(Found(NewId(), Ammo, players[^1].Character, 0, 30));
        }

        api.Clock.Advance(200);
        var two = await api.StartServerAsync("2");
        var loaded = await Task.WhenAll(players.Select(p => two.JoinAsync(p.Player, p.Character)));

        Assert.All(loaded, l => Assert.Single(l.items));
        Assert.Equal(ApiErrorCodes.RunEnded, (await lost.SendAsync(lost.Seq + 1)).Answer.code);
        Assert.Equal("lost", await api.DbAsync(db => db.GameServerRuns.Where(r => r.ServerId == "1").Select(r => r.EndReason).SingleAsync(Ct)));
    }
}
