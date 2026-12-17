using System.Net;
using Game.Api.Auth;
using Game.Contracts.Api;
using Game.Contracts.Characters;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Game.Contracts.Social;
using Microsoft.EntityFrameworkCore;
using static Game.Api.Tests.Persistence.Journal;

namespace Game.Api.Tests.Persistence;

/// <summary>Roles, what a game server is told about its players, and mutes and bans (ADR 019) against a real PostgreSQL.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class ModerationTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(int Exit, string Said)> RoleAsync(TestApi api, params string[] args)
    {
        await using var said = new StringWriter();
        return (await RoleCommand.RunAsync(api.Factory.Services, args, said), said.ToString());
    }

    private static async Task MakeAdminAsync(TestApi api, Person person) =>
        Assert.Equal(0, (await RoleAsync(api, person.Player.Name, "admin")).Exit);

    private static string PlayersOf(string run) => ApiRoutes.WithId(ApiRoutes.GameServerPlayers, run);

    private static async Task<PlayerStandingDto[]> PlayersAsync(TestApi api, TestServer server) =>
        (await api.OkAsync<RunPlayersResponse>(HttpMethod.Get, PlayersOf(server.RunId), null, TestApi.ServiceToken)).players;

    private static string Text(PlayerStandingDto p) => string.Join('|', p.accountId, p.characterId, p.role, p.partyId, p.mutedUntil, p.bannedUntil);

    private static ModerationRequest Request(Person actor, Person target, string action, int minutes, string reason = "shouting") => new()
    {
        actorAccountId = actor.Id, targetAccountId = target.Id, action = action, minutes = minutes, reason = reason,
    };

    private static Task<ModerationResponse> ModerateAsync(TestApi api, TestServer server, ModerationRequest request) =>
        api.OkAsync<ModerationResponse>(HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.GameServerModeration, server.RunId), request, TestApi.ServiceToken);

    private static Task RefusedAsync(TestApi api, string run, object request, HttpStatusCode status, string code) =>
        api.RefusedAsync(status, code, HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.GameServerModeration, run), request, TestApi.ServiceToken);

    /// <summary>Accounts and the log as text: equal before and after means that nothing happened.</summary>
    private static Task<string> SnapshotAsync(TestApi api) => api.DbAsync(async db => string.Join('\n', await db.Database.SqlQuery<string>(
        $"SELECT t::text AS \"Value\" FROM accounts t UNION ALL SELECT t::text FROM moderation_log t ORDER BY 1").ToListAsync(Ct)));

    // ------------------------------------------------------------------ the role command

    [Fact]
    public async Task RoleCommand_GivesAndTakes_AndIsLogged()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var ann = await api.PersonAsync();

        Assert.Equal(0, (await RoleAsync(api, ann.Player.Name.ToUpperInvariant(), "admin")).Exit);
        Assert.Equal(0, (await RoleAsync(api, ann.Player.Name, "admin")).Exit); // already
        Assert.Equal(0, (await RoleAsync(api, ann.Player.Name, "player")).Exit);

        var log = await api.DbAsync(db => db.ModerationLog.AsNoTracking().OrderBy(l => l.Id).ToListAsync(Ct));
        Assert.Equal(["role_admin", "role_player"], log.Select(l => l.Action));
        Assert.All(log, l => Assert.Equal((null, Guid.Parse(ann.Id)), (l.ActorAccountId, l.TargetAccountId)));
    }

    [Fact]
    public async Task RoleCommand_UnknownAccountOrWrongWords_ChangesNothing()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var ann = await api.PersonAsync();
        var before = await SnapshotAsync(api);

        var (exit, said) = await RoleAsync(api, ann.Name, "admin"); // a character is not an account
        Assert.Equal(1, exit);
        Assert.Contains("no account", said, StringComparison.Ordinal);
        foreach (var args in new string[][] { [], [ann.Player.Name], [ann.Player.Name, "Admin"], [ann.Player.Name, "owner"], ["a b", "admin"], [ann.Player.Name, "admin", "x"] })
        {
            (exit, said) = await RoleAsync(api, args);
            Assert.Equal(2, exit);
            Assert.StartsWith("Use:", said, StringComparison.Ordinal);
        }

        Assert.Equal(before, await SnapshotAsync(api));
    }

    [Fact]
    public async Task RoleCommand_WithoutADatabase_SaysSo()
    {
        await using var api = new TestApi(ContentTestClient.NoDatabase);
        var (exit, said) = await RoleAsync(api, "somebody", "admin");
        Assert.Equal(1, exit);
        Assert.StartsWith("Nothing changed", said, StringComparison.Ordinal);
    }

    /// <summary>The role is in no token and in no answer to a player, and no field of any request changes it.</summary>
    [Fact]
    public async Task Role_CannotBeReachedByAPlayer()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (ann, bob) = (await api.PersonAsync(), await api.PersonAsync());
        foreach (var (route, body) in new[]
                 {
                     (ApiRoutes.Accounts, """{"name":"sneaky","password":"correct horse","role":"admin"}"""),
                     (ApiRoutes.Characters, """{"name":"sneaky","role":"admin","accountId":"x"}"""),
                     (ApiRoutes.SocialFriendRequest, $$"""{"characterName":"{{bob.Name}}","role":"admin","kind":"friend"}"""),
                 })
        {
            using var response = await api.SendAsync(HttpMethod.Post, route, body, ann.Player.Access);
            Assert.True(response.IsSuccessStatusCode, route);
        }

        Assert.Equal(0, await api.DbAsync(db => db.Accounts.CountAsync(a => a.Role != "player", Ct)));
        Assert.Empty((await api.SocialAsync(ann)).friends);

        await MakeAdminAsync(api, ann);
        foreach (var route in new[] { ApiRoutes.Social, ApiRoutes.Characters, ApiRoutes.Stash })
        {
            using var response = await api.SendAsync(HttpMethod.Get, route, null, ann.Player.Access);
            Assert.DoesNotContain("admin", await response.Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);
        }

        // An admin's own token is a player's token.
        foreach (var (method, route) in new[]
                 {
                     (HttpMethod.Get, PlayersOf(NewId())), (HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.GameServerModeration, NewId())),
                     (HttpMethod.Post, ApiRoutes.AdminContentWeapons),
                 })
        {
            using var response = await api.SendAsync(method, route, method == HttpMethod.Post ? "{}" : null, ann.Player.Access);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    // ------------------------------------------------------------------ standing

    [Fact]
    public async Task Standing_IsTheSameInTheJoinAnswerAndTheList()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var server = await api.StartServerAsync();
        var people = await api.PartyAsync(2);
        var alone = await api.PersonAsync();
        await MakeAdminAsync(api, people[0]);
        var party = (await api.SocialAsync(people[0])).party.id;
        var (muted, until) = (Guid.Parse(alone.Id), api.Clock.GetUtcNow().AddMinutes(10));
        await api.DbAsync(db => db.Accounts.Where(a => a.Id == muted).ExecuteUpdateAsync(set => set.SetProperty(a => a.MutedUntil, until), Ct));

        var told = new List<string>();
        foreach (var person in new[] { people[0], people[1], alone })
        {
            told.Add(Text((await server.JoinAsync(person.Player, person.Character)).standing));
            api.Clock.Advance(1);
        }

        Assert.Equal(
            [
                $"{people[0].Id}|{people[0].Character}|admin|{party}||", $"{people[1].Id}|{people[1].Character}|player|{party}||",
                $"{alone.Id}|{alone.Character}|player||2027-01-01T12:10:01.0000000Z|",
            ], told);
        Assert.Equal(told, (await PlayersAsync(api, server)).Select(Text));
    }

    /// <summary>A repeated request and somebody who comes back get what is true now, not what was true then.</summary>
    [Fact]
    public async Task Standing_RepeatedAndResumed_IsNew()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var server = await api.StartServerAsync();
        var ann = await api.PersonAsync();
        var (ticket, request) = (await api.TicketAsync(ann.Player, ann.Character), NewId());
        async Task<RedeemTicketResponse> RedeemAsync()
        {
            using var response = await server.RedeemAsync(ticket, request);
            return await response.ReadAsync<RedeemTicketResponse>(Ct);
        }

        Assert.Equal("player", (await RedeemAsync()).standing.role);
        await MakeAdminAsync(api, ann);
        Assert.Equal("admin", (await RedeemAsync()).standing.role);
        Assert.Equal("admin", Assert.Single(await PlayersAsync(api, server)).role);
        await RoleAsync(api, ann.Player.Name, "player");
        var back = await server.JoinAsync(ann.Player, ann.Character);
        Assert.Equal((true, "player"), (back.resumed, back.standing.role));
    }

    [Fact]
    public async Task Players_OnlyOfThisRun_AndOnlyWhoIsThere()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (one, two) = (await api.StartServerAsync("1"), await api.StartServerAsync("2"));
        var (ann, bob) = (await api.PersonAsync(), await api.PersonAsync());
        Assert.Empty(await PlayersAsync(api, one));
        await one.JoinAsync(ann.Player, ann.Character);
        await two.JoinAsync(bob.Player, bob.Character);
        Assert.Equal(ann.Id, Assert.Single(await PlayersAsync(api, one)).accountId);
        Assert.Equal(bob.Id, Assert.Single(await PlayersAsync(api, two)).accountId);
        await one.StoreAsync(Left(ann.Character));
        Assert.Empty(await PlayersAsync(api, one));

        await api.RefusedAsync(HttpStatusCode.NotFound, ApiErrorCodes.RunEnded, HttpMethod.Get, PlayersOf(NewId()), null, TestApi.ServiceToken);
        await api.StartServerAsync("1");
        await api.RefusedAsync(HttpStatusCode.Conflict, ApiErrorCodes.RunEnded, HttpMethod.Get, PlayersOf(one.RunId), null, TestApi.ServiceToken);
    }

    /// <summary>Asking for the players does not keep a server alive that can no longer save.</summary>
    [Fact]
    public async Task Players_IsNoSignOfLife()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        for (var i = 0; i < 3; i++)
        {
            api.Clock.Advance(41);
            Assert.Single(await PlayersAsync(api, server));
        }

        await api.RefusedAsync(HttpStatusCode.Conflict, ApiErrorCodes.ServerOffline, HttpMethod.Post,
            ApiRoutes.WithId(ApiRoutes.CharacterJoin, character), new JoinTicketRequest { serverId = "1" }, player.Access);
    }

    // ------------------------------------------------------------------ mute and ban

    private static async Task<(TestApi Api, TestServer Server, Person Admin, Person Target)> InTheWorldAsync(PostgresFixture postgres)
    {
        var api = await TestApi.CreateAsync(postgres);
        var server = await api.StartServerAsync();
        var (admin, target) = (await api.PersonAsync(), await api.PersonAsync());
        await MakeAdminAsync(api, admin);
        await server.JoinAsync(admin.Player, admin.Character);
        await server.JoinAsync(target.Player, target.Character);
        return (api, server, admin, target);
    }

    [Fact]
    public async Task Mute_LastsUntilItEndsOrIsTakenAway()
    {
        var (api, server, admin, target) = await InTheWorldAsync(postgres);
        await using var _ = api;

        var answer = await ModerateAsync(api, server, Request(admin, target, "mute", 10));
        Assert.Equal((target.Id, "2027-01-01T12:10:00.0000000Z", ""), (answer.targetAccountId, answer.mutedUntil, answer.bannedUntil));
        Assert.Equal(answer.mutedUntil, (await PlayersAsync(api, server)).Single(p => p.accountId == target.Id).mutedUntil);
        api.Clock.Advance(600);
        await server.StoreAsync();
        Assert.All(await PlayersAsync(api, server), p => Assert.Equal("", p.mutedUntil));

        await ModerateAsync(api, server, Request(admin, target, "mute", 10));
        Assert.Equal("", (await ModerateAsync(api, server, Request(admin, target, "mute", 0, ""))).mutedUntil);
        await api.SocialAsync(target); // muted is not banned

        var log = await api.DbAsync(db => db.ModerationLog.AsNoTracking().OrderBy(l => l.Id).Where(l => l.ActorAccountId != null).ToListAsync(Ct));
        Assert.Equal(["mute", "mute", "unmute"], log.Select(l => l.Action));
        Assert.Equal((Guid.Parse(admin.Id), Guid.Parse(target.Id), "shouting"), (log[0].ActorAccountId, log[0].TargetAccountId, log[0].Reason));
        Assert.Null(log[2].Until);
    }

    [Fact]
    public async Task Ban_WorksEverywhereAtOnce()
    {
        var (api, server, admin, target) = await InTheWorldAsync(postgres);
        await using var _ = api;
        var ticket = await api.TicketAsync(target.Player, target.Character);

        var answer = await ModerateAsync(api, server, Request(admin, target, "ban", 60, "aimbot, \"again\" åäö"));

        Assert.Equal(("", "2027-01-01T13:00:00.0000000Z"), (answer.mutedUntil, answer.bannedUntil));
        Assert.Equal(answer.bannedUntil, (await PlayersAsync(api, server)).Single(p => p.accountId == target.Id).bannedUntil); // until the server lets go
        await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.Banned, HttpMethod.Get, ApiRoutes.Characters, null, target.Player.Access);
        using (var response = await server.RedeemAsync(ticket))
        {
            Assert.Equal(ApiErrorCodes.Banned, (await response.ReadAsync<ApiErrorResponse>(Ct)).code);
        }

        await server.StoreAsync(Left(target.Character));
        Assert.Equal("", (await ModerateAsync(api, server, Request(admin, target, "ban", 0))).bannedUntil); // who has gone can be forgiven
        await server.JoinAsync(target.Player, target.Character);
    }

    /// <summary>The game server says who asks; the API checks whether that can be.</summary>
    [Fact]
    public async Task Moderation_ByAnybodyElse_IsRefused()
    {
        var (api, server, admin, target) = await InTheWorldAsync(postgres);
        await using var _ = api;
        var (elsewhere, offline, second) = (await api.PersonAsync(), await api.PersonAsync(), await api.PersonAsync());
        foreach (var person in new[] { elsewhere, offline, second })
        {
            await MakeAdminAsync(api, person);
        }

        await (await api.StartServerAsync("2")).JoinAsync(elsewhere.Player, elsewhere.Character);
        await server.JoinAsync(second.Player, second.Character);
        var before = await SnapshotAsync(api);

        foreach (var action in new[] { "mute", "ban" })
        {
            foreach (var minutes in new[] { 0, 10 })
            {
                foreach (var (actor, victim) in new[]
                         {
                             (target, offline), (target, target), // no admin
                             (offline, target), (elsewhere, target), // an admin, but not here
                             (admin, second), (admin, admin), // admins are out of reach
                         })
                {
                    await RefusedAsync(api, server.RunId, Request(actor, victim, action, minutes), HttpStatusCode.Forbidden, ApiErrorCodes.NotAllowed);
                }
            }
        }

        var nobody = new Person(new Player(NewId(), "", "", ""), "", "");
        await RefusedAsync(api, server.RunId, Request(nobody, target, "ban", 10), HttpStatusCode.Forbidden, ApiErrorCodes.NotAllowed);
        await RefusedAsync(api, server.RunId, Request(admin, nobody, "ban", 10), HttpStatusCode.NotFound, ApiErrorCodes.UnknownPlayer);
        await RefusedAsync(api, NewId(), Request(admin, target, "ban", 10), HttpStatusCode.NotFound, ApiErrorCodes.RunEnded);
        Assert.Equal(before, await SnapshotAsync(api));

        await server.StoreAsync(Left(admin.Character));
        await RefusedAsync(api, server.RunId, Request(admin, target, "ban", 10), HttpStatusCode.Forbidden, ApiErrorCodes.NotAllowed);
        await RoleAsync(api, second.Player.Name, "player");
        await RefusedAsync(api, server.RunId, Request(second, target, "ban", 10), HttpStatusCode.Forbidden, ApiErrorCodes.NotAllowed);
        await api.StartServerAsync("1");
        await RefusedAsync(api, server.RunId, Request(second, target, "ban", 10), HttpStatusCode.Conflict, ApiErrorCodes.RunEnded);
    }

    [Fact]
    public async Task Moderation_BadRequest_Is400()
    {
        var (api, server, admin, target) = await InTheWorldAsync(postgres);
        await using var _ = api;
        var before = await SnapshotAsync(api);
        var good = Request(admin, target, "mute", 1);
        foreach (var bad in new[]
                 {
                     Request(admin, target, "kick", 1), Request(admin, target, "", 1), Request(admin, target, "Mute", 1), Request(admin, target, "mute", -1),
                     Request(admin, target, "mute", int.MaxValue), Request(admin, target, "mute", 1, new string('x', 201)),
                     Request(admin, target, "mute", 1, "two\nlines"), Request(admin, target, "mute", 1, "zero\0"),
                     new ModerationRequest { targetAccountId = target.Id, action = "mute", minutes = 1 },
                     new ModerationRequest { actorAccountId = admin.Id, targetAccountId = "x", action = "mute", minutes = 1 },
                 })
        {
            await RefusedAsync(api, server.RunId, bad, HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest);
        }

        Assert.Equal(before, await SnapshotAsync(api));
        good.reason = null!;
        await ModerateAsync(api, server, good);
        await ModerateAsync(api, server, Request(admin, target, "ban", Moderation.ModerationService.MaxMinutes, new string('x', 200)));
    }
}
