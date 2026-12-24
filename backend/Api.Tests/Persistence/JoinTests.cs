using System.Net;
using Game.Contracts.Api;
using Game.Contracts.Characters;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Game.Contracts.Social;
using Microsoft.EntityFrameworkCore;
using static Game.Api.Tests.Persistence.Journal;

namespace Game.Api.Tests.Persistence;

/// <summary>Characters, runs of game servers, join tickets (ADR 010 P4, P5) against a real PostgreSQL.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class JoinTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task RefusedAsync(TestServer server, string ticket, string code, string? requestId = null, long? journalSeq = null)
    {
        using var response = await server.RedeemAsync(ticket, requestId, journalSeq);
        Assert.Equal((HttpStatusCode.Conflict, code), (response.StatusCode, (await response.ReadAsync<ApiErrorResponse>(Ct)).code));
    }

    private static Task NoTicketAsync(TestApi api, Player player, string character, string server, HttpStatusCode status, string code) =>
        api.RefusedAsync(status, code, HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.CharacterJoin, character),
            new JoinTicketRequest { serverId = server }, player.Access);

    // ------------------------------------------------------------------ characters

    [Fact]
    public async Task Characters_CreateSelectAndTheLimit()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var player = await api.RegisterAsync();
        var first = await api.CreateCharacterAsync(player, "Ann");
        api.Clock.Advance(1);
        var second = await api.CreateCharacterAsync(player, "Bob");
        await api.RefusedAsync(HttpStatusCode.Conflict, ApiErrorCodes.NameTaken, HttpMethod.Post, ApiRoutes.Characters,
            new CreateCharacterRequest { name = "aNN" }, player.Access);
        api.Clock.Advance(1);
        await api.CreateCharacterAsync(player);
        await api.RefusedAsync(HttpStatusCode.Conflict, ApiErrorCodes.TooManyCharacters, HttpMethod.Post, ApiRoutes.Characters,
            new CreateCharacterRequest { name = "Dora" }, player.Access);

        var list = await api.OkAsync<CharacterListResponse>(HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.CharacterSelect, first), null, player.Access);

        Assert.Equal((first, 3, 3), (list.selectedCharacterId, list.maxCharacters, list.characters.Length));
        Assert.Equal([first, second], list.characters.Take(2).Select(c => c.id));
        Assert.Equal(("Ann", 0, false), (list.characters[0].name, list.characters[0].deaths, list.characters[0].inWorld));
    }

    /// <summary>In the chat they would look like the game itself. Who had such a name before keeps it, and can be found by it.</summary>
    [Fact]
    public async Task Characters_NamesOfTheGame_AreNotForNewOnes()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (ann, bob) = (await api.PersonAsync(), await api.PersonAsync());
        foreach (var name in new[] { "You", "SERVER", "system", "Admin", "Moderator", "zombie" })
        {
            await api.RefusedAsync(HttpStatusCode.Conflict, ApiErrorCodes.NameTaken, HttpMethod.Post, ApiRoutes.Characters,
                new CreateCharacterRequest { name = name }, ann.Player.Access);
        }

        await api.CreateCharacterAsync(ann.Player, "Zombie2");
        await api.DbAsync(db => db.Characters.Where(c => c.Id == Guid.Parse(bob.Character))
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.Name, "Zombie").SetProperty(c => c.NameKey, "zombie"), Ct));
        Assert.Equal("Zombie", (await api.CharactersAsync(bob.Player)).characters.Single().name);
        var sent = (await api.SocialAsync(ann, ApiRoutes.SocialFriendRequest, new SocialNameRequest { characterName = "zombie" })).sent;
        Assert.Equal("Zombie", Assert.Single(sent).characterName);
    }

    [Fact]
    public async Task Characters_ManyAtOnce_NotMoreThanTheLimit()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var player = await api.RegisterAsync();
        var tries = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => api.SendAsync(
            HttpMethod.Post, ApiRoutes.Characters, new CreateCharacterRequest { name = TestApi.NewName() }, player.Access)));

        Assert.Equal(3, tries.Count(t => t.StatusCode == HttpStatusCode.Created));
        Assert.Equal(3, (await api.CharactersAsync(player)).characters.Length);
    }

    /// <summary>G4: every route that names a character, with somebody else's.</summary>
    [Fact]
    public async Task Characters_OfAnotherAccount_DoNotExist()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        await api.StartServerAsync();
        var (owner, thief) = (await api.RegisterAsync(), await api.RegisterAsync());
        var character = await api.CreateCharacterAsync(owner);
        await api.CreateCharacterAsync(thief);
        foreach (var id in new[] { character, NewId(), "nonsense" })
        {
            await api.RefusedAsync(HttpStatusCode.NotFound, ApiErrorCodes.UnknownCharacter, HttpMethod.Get, ApiRoutes.WithId(ApiRoutes.Character, id), null, thief.Access);
            await api.RefusedAsync(HttpStatusCode.NotFound, ApiErrorCodes.UnknownCharacter, HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.CharacterSelect, id), null, thief.Access);
            await NoTicketAsync(api, thief, id, "1", HttpStatusCode.NotFound, ApiErrorCodes.UnknownCharacter);
        }

        Assert.DoesNotContain((await api.CharactersAsync(thief)).characters, c => c.id == character);
    }

    // ------------------------------------------------------------------ tickets

    [Fact]
    public async Task Join_NewCharacter_HasNothingAndGetsAKit()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var server = await api.StartServerAsync();
        var player = await api.RegisterAsync();
        var character = await api.CreateCharacterAsync(player, "Ann");

        var answer = await server.JoinAsync(player, character);

        Assert.Equal((false, player.AccountId, character, "Ann"), (answer.resumed, answer.accountId, answer.characterId, answer.characterName));
        Assert.Equal((false, true, 200), (answer.hasState, answer.kitDue, answer.stashSlots));
        Assert.Empty(answer.items);
        Assert.Empty(answer.stash);
        Assert.True((await api.CharactersAsync(player)).characters.Single().inWorld);
    }

    [Fact]
    public async Task Ticket_WorksOnce_ButTheSameRequestMayBeRepeated()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var server = await api.StartServerAsync();
        var player = await api.RegisterAsync();
        var character = await api.CreateCharacterAsync(player);
        var ticket = await api.TicketAsync(player, character);
        var request = NewId();

        string first;
        using (var response = await server.RedeemAsync(ticket, request))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            first = await response.Content.ReadAsStringAsync(Ct);
        }

        api.Clock.Advance(300); // the answer got lost, and it took a while
        using (var again = await server.RedeemAsync(ticket, request))
        {
            Assert.Equal(first, await again.Content.ReadAsStringAsync(Ct));
        }

        await RefusedAsync(server, ticket, ApiErrorCodes.TicketRefused); // somebody else with the same ticket
        await server.StoreAsync(Left(character));
        await RefusedAsync(server, ticket, ApiErrorCodes.TicketRefused, request); // that visit is over
        Assert.False((await api.CharactersAsync(player)).characters.Single().inWorld);
    }

    [Fact]
    public async Task Ticket_WrongOldReplacedOrForAnotherServer_IsRefused()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (one, two) = (await api.StartServerAsync("1"), await api.StartServerAsync("2"));
        var player = await api.RegisterAsync();
        var character = await api.CreateCharacterAsync(player);

        var ticket = await api.TicketAsync(player, character, "1");
        await RefusedAsync(two, ticket, ApiErrorCodes.TicketRefused);
        await RefusedAsync(one, ticket[..^1] + (ticket[^1] == 'A' ? 'B' : 'A'), ApiErrorCodes.TicketRefused);
        await RefusedAsync(one, "nonsense", ApiErrorCodes.TicketRefused);

        var newer = await api.TicketAsync(player, character, "1");
        await RefusedAsync(one, ticket, ApiErrorCodes.TicketRefused); // replaced by the newer one

        api.Clock.Advance(60);
        await RefusedAsync(one, newer, ApiErrorCodes.TicketRefused); // a minute old
        await one.JoinAsync(player, character);
    }

    [Fact]
    public async Task Ticket_ForAServerThatIsNotRunning_IsNotGiven()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var player = await api.RegisterAsync();
        var character = await api.CreateCharacterAsync(player);
        await NoTicketAsync(api, player, character, "1", HttpStatusCode.Conflict, ApiErrorCodes.ServerOffline);
        await NoTicketAsync(api, player, character, "../1", HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest);

        await api.StartServerAsync();
        await api.TicketAsync(player, character);
        api.Clock.Advance(121);
        await NoTicketAsync(api, player, character, "1", HttpStatusCode.Conflict, ApiErrorCodes.ServerOffline);
    }

    [Fact]
    public async Task Join_BeforeTheJournalIsThere_Waits()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        await server.StoreAsync(Found(NewId(), Ammo, character, 0, 30));

        // The player leaves and comes back, and the journal with the leaving is still on its way.
        var ticket = await api.TicketAsync(player, character);
        await RefusedAsync(server, ticket, ApiErrorCodes.JournalBehind, journalSeq: server.Seq + 2);
        await server.StoreAsync(Item(NewId(), Vest, "pickup", Ground(1, 70), Worn(character, 4, 70)), Left(character));
        using var response = await server.RedeemAsync(ticket);
        var answer = await response.ReadAsync<RedeemTicketResponse>(Ct);

        Assert.False(answer.resumed);
        Assert.Equal([Vest, Ammo], answer.items.Select(i => i.definitionId));
    }

    [Fact]
    public async Task Join_AgainWhileStillStandingThere_Resumes()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        await server.StoreAsync(Found(NewId(), Ammo, character, 0, 30));

        var answer = await server.JoinAsync(player, character);

        Assert.True(answer.resumed);
        Assert.Single(answer.items);
        Assert.Equal(1, await api.DbAsync(db => db.WorldSessions.CountAsync(Ct)));
    }

    /// <summary>V3: the double login.</summary>
    [Fact]
    public async Task Account_IsInOneWorldOnly()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (one, two) = (await api.StartServerAsync("1"), await api.StartServerAsync("2"));
        var player = await api.RegisterAsync();
        var (a, b) = (await api.CreateCharacterAsync(player), await api.CreateCharacterAsync(player));
        await one.JoinAsync(player, b);

        // Tickets from before that: the last check is at the door.
        await RefusedAsync(two, await api.PlantTicketAsync(player, a, "2"), ApiErrorCodes.InWorld);
        await RefusedAsync(two, await api.PlantTicketAsync(player, b, "2"), ApiErrorCodes.InWorld);
        await RefusedAsync(one, await api.PlantTicketAsync(player, a, "1"), ApiErrorCodes.InWorld);
        foreach (var (character, server) in new[] { (a, "1"), (a, "2"), (b, "2") })
        {
            await NoTicketAsync(api, player, character, server, HttpStatusCode.Conflict, ApiErrorCodes.InWorld);
        }

        await one.StoreAsync(Left(b));
        await two.JoinAsync(player, a);
    }

    [Fact]
    public async Task Checkpoint_IsWhereTheNextVisitStarts_OnTheSameMap()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        var answer = await server.StoreAsync(State(character, 10), State(character, 20.5f, 4250), State(character, 1e9f), Left(character));
        Assert.Equal(1, answer.skippedStates);

        var there = await server.JoinAsync(player, character);
        Assert.Equal((true, 20.5f, 2f, 3f, 90f, 4250),
            (there.hasState, there.state.x, there.state.y, there.state.z, there.state.yaw, there.state.healthCentiHp));
        await server.StoreAsync(Left(character));

        var elsewhere = await api.StartServerAsync("2", "another_map");
        Assert.False((await elsewhere.JoinAsync(player, character)).hasState);
    }

    /// <summary>
    /// ADR 023 S8: food, water and bleeding come back with the place. A checkpoint without them (an older game server) keeps
    /// them, a wrong one is skipped, and a death makes them full again.
    /// </summary>
    [Fact]
    public async Task Needs_AreSavedWithTheCheckpoint_AndADeathFillsThemUp()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        (int, int, bool) Needs(RedeemTicketResponse answer) => (answer.state.food, answer.state.water, answer.state.bleeding);

        var answer = await server.StoreAsync(State(character, 300, 0, true), State(character, 1001, 10, false), Left(character));
        Assert.Equal(1, answer.skippedStates);
        var back = await server.JoinAsync(player, character);
        Assert.Equal((true, true, (300, 0, true)), (back.hasState, back.state.hasNeeds, Needs(back)));

        await server.StoreAsync(State(character, 9), Left(character)); // from a game server that knows no needs: its 0 is not starving
        back = await server.JoinAsync(player, character);
        Assert.Equal((9f, true, (300, 0, true)), (back.state.x, back.state.hasNeeds, Needs(back)));

        await server.StoreAsync(State(character, 50, 60, true), Died(character), Left(character));
        Assert.Equal((1000, 1000, false), await api.DbAsync(db => db.Characters.Where(c => c.Id == Guid.Parse(character))
            .Select(c => new ValueTuple<int, int, bool>(c.Food, c.Water, c.Bleeding)).SingleAsync(TestContext.Current.CancellationToken)));
        Assert.False((await server.JoinAsync(player, character)).hasState);

        // The first checkpoint of the new life, after one without needs, is a new life's.
        await server.StoreAsync(State(character, 4), Left(character));
        back = await server.JoinAsync(player, character);
        Assert.Equal((4f, true, (1000, 1000, false)), (back.state.x, back.state.hasNeeds, Needs(back)));
    }

    // ------------------------------------------------------------------ runs

    [Fact]
    public async Task Restart_EndsTheOldRun_AndItsWorldIsGone()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (old, player, character) = await api.PlayingAsync();
        var (kept, dropped) = (NewId(), NewId());
        await old.StoreAsync(Found(kept, Ammo, character, 0, 30), Found(dropped, Ammo, character, 1, 20),
            Item(dropped, Ammo, "drop", Pack(character, 1, 20), Ground(20)), State(character, 7));

        var next = await api.StartServerAsync();

        var (status, answer) = await old.SendAsync(old.Seq + 1, Left(character)); // the old process is still alive
        Assert.Equal((HttpStatusCode.Conflict, ApiErrorCodes.RunEnded, old.Seq), (status, answer.code, answer.lastSeq));
        Assert.False((await api.CharactersAsync(player)).characters.Single().inWorld);
        await RefusedAsync(old, await api.TicketAsync(player, character), ApiErrorCodes.RunEnded);
        var back = await next.JoinAsync(player, character);
        Assert.Equal((kept, 7f), (Assert.Single(back.items).itemId, back.state.x));
        Assert.Equal(1, await api.DbAsync(db => db.ItemInstances.CountAsync(Ct)));
        await api.AssertAuditTellsAllAsync();
        await next.RefusedAsync(Item(dropped, Ammo, "pickup", Ground(20), Pack(character, 1, 20))); // gone is gone
    }

    [Fact]
    public async Task SilentServer_LosesItsPlayersAfterTwoMinutes()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (one, player, character) = await api.PlayingAsync("1");
        var two = await api.StartServerAsync("2");
        api.Clock.Advance(110);
        Assert.Equal(HttpStatusCode.OK, (await one.SendAsync(one.Seq + 1)).Status); // an empty batch: still there
        await two.SendAsync(1);
        api.Clock.Advance(110);
        await NoTicketAsync(api, player, character, "2", HttpStatusCode.Conflict, ApiErrorCodes.InWorld);
        await two.SendAsync(1);

        api.Clock.Advance(11);
        await two.JoinAsync(player, character);

        Assert.Equal(ApiErrorCodes.RunEnded, (await one.SendAsync(one.Seq + 1, State(character))).Answer.code);
    }

    /// <summary>After an API outage no server counts as silent before it had a chance to say something.</summary>
    [Fact]
    public async Task ApiWasDown_ServersKeepTheirPlayers()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        api.Clock.Advance(3600);
        await using var restarted = api.Another();

        Assert.True((await restarted.CharactersAsync(await AgainAsync(restarted, player))).characters.Single().inWorld);
        Assert.Equal(HttpStatusCode.OK, (await server.SendAsync(1, State(character))).Status);
    }

    /// <summary>The API stays up and PostgreSQL is gone for ten minutes: a player who is first back does not end the run.</summary>
    [Fact]
    public async Task DatabaseWasDown_ServersKeepTheirPlayers()
    {
        using var relay = new Relay(await postgres.CreateDatabaseAsync(Ct));
        await using var api = new TestApi(relay.ConnectionString);
        var (server, player, character) = await api.PlayingAsync();

        relay.Cut = true;
        api.Clock.Advance(600);
        await Assert.ThrowsAnyAsync<Exception>(() => server.SendAsync(1, State(character)));
        relay.Cut = false;

        player = await AgainAsync(api, player);
        Assert.True((await api.CharactersAsync(player)).characters.Single().inWorld);
        Assert.Equal(HttpStatusCode.OK, (await server.SendAsync(1, State(character))).Status);
        api.Clock.Advance(121); // and then it counts again
        Assert.False((await api.CharactersAsync(player)).characters.Single().inWorld);
    }

    /// <summary>A server that was silent for long and asks itself does not end its own run.</summary>
    [Fact]
    public async Task SilentServer_ThatLetsSomebodyIn_IsNotLost()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        api.Clock.Advance(300);
        using var response = await server.RedeemAsync(await api.PlantTicketAsync(player, character, "1"));
        Assert.True((await response.ReadAsync<RedeemTicketResponse>(Ct)).resumed);
        await server.StoreAsync(Left(character));
    }

    private static async Task<Player> AgainAsync(TestApi api, Player player)
    {
        var answer = await api.OkAsync<Contracts.Accounts.AuthResponse>(HttpMethod.Post, ApiRoutes.AuthRefresh,
            new Contracts.Accounts.RefreshRequest { refreshToken = player.Refresh }, null);
        return player with { Access = answer.accessToken, Refresh = answer.refreshToken };
    }

    [Theory]
    [InlineData(0)]
    [InlineData(12)]
    public async Task Ticket_NamesTheContentVersionTheServerPlaysWith(long version)
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var run = await api.OkAsync<StartRunResponse>(HttpMethod.Post, ApiRoutes.GameServerRuns,
            new StartRunRequest { serverId = "1", mapId = "map", build = "", contentVersion = version }, TestApi.ServiceToken);
        Assert.Equal(Game.Api.GameServers.JournalService.ExtraKinds, run.kinds);

        var player = await api.RegisterAsync();
        var ticket = await api.OkAsync<JoinTicketResponse>(HttpMethod.Post,
            ApiRoutes.WithId(ApiRoutes.CharacterJoin, await api.CreateCharacterAsync(player)),
            new JoinTicketRequest { serverId = "1" }, player.Access);
        Assert.Equal(version, ticket.contentVersion);
    }

    [Fact]
    public async Task StartRun_BadRequest_Is400()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        await api.RefusedAsync(HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest, HttpMethod.Post, ApiRoutes.GameServerRuns,
            new StartRunRequest { serverId = "1", mapId = "map", build = "", contentVersion = -1 }, TestApi.ServiceToken);
        foreach (var (server, map) in new[] { ("", "map"), (null, "map"), ("A", "map"), ("1 2", "map"), (new string('1', 33), "map"), ("1", ""), ("1", "a b") })
        {
            await api.RefusedAsync(HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest, HttpMethod.Post, ApiRoutes.GameServerRuns,
                new StartRunRequest { serverId = server!, mapId = map, build = "" }, TestApi.ServiceToken);
        }
    }
}
