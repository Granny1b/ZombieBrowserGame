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

    internal static Task<(int Exit, string Said)> RoleAsync(TestApi api, params string[] args) => CommandAsync(api, ["role", .. args]);

    private static async Task<(int Exit, string Said)> CommandAsync(TestApi api, params string[] args)
    {
        await using var said = new StringWriter();
        Assert.True(AccountCommands.IsCommand(args));
        return (await AccountCommands.RunAsync(api.Factory.Services, args, said), said.ToString());
    }

    internal static async Task MakeAdminAsync(TestApi api, Person person) =>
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
        foreach (var args in new string[][] { [], [ann.Player.Name], [ann.Player.Name, "Admin"], [ann.Player.Name, "owner"], [ann.Player.Name, "admin", "x"] })
        {
            (exit, said) = await RoleAsync(api, args);
            Assert.Equal(2, exit);
            Assert.StartsWith("Use:", said, StringComparison.Ordinal);
        }

        Assert.Equal(before, await SnapshotAsync(api));
    }

    /// <summary>
    /// Anybody can register an account that is called like the owner's character, and wait for the owner to type that name.
    /// </summary>
    [Fact]
    public async Task Commands_NameOfTwoPeople_AreRefused()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var owner = await api.PersonAsync("BossMan");
        var thief = await api.RegisterAsync("bossman");
        var before = await SnapshotAsync(api);
        foreach (var args in new string[][] { ["role", "BossMan", "admin"], ["ban", "BossMan", "10", "x"], ["unban", "BossMan"] })
        {
            var (exit, said) = await CommandAsync(api, args);
            Assert.Equal(1, exit);
            Assert.Contains("another account", said, StringComparison.Ordinal);
        }

        Assert.Equal(1, (await CommandAsync(api, "role", "character:BossMan", "admin")).Exit); // a role wants the login name
        Assert.Equal(before, await SnapshotAsync(api));

        Assert.Equal(0, (await CommandAsync(api, "ban", "account:BossMan", "10", "x")).Exit);
        Assert.Equal(0, (await CommandAsync(api, "role", owner.Player.Name, "admin")).Exit);
        Assert.Equal((true, "player"), await StandingOfAsync(api, thief.AccountId));
        Assert.Equal((false, "admin"), await StandingOfAsync(api, owner.Id));
    }

    private static Task<(bool IsBanned, string Role)> StandingOfAsync(TestApi api, string id) => api.DbAsync(async db =>
    {
        var account = await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == Guid.Parse(id), Ct);
        return (account.BannedUntil > api.Clock.GetUtcNow(), account.Role);
    });

    /// <summary>For who is not in the game: nobody there can pick them from a list.</summary>
    [Fact]
    public async Task BanCommand_AndUnban_WorkByEitherName_AndAreLogged()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var bob = await api.PersonAsync();

        var (exit, said) = await CommandAsync(api, "ban", bob.Name.ToLowerInvariant(), "60", "aimbot,", "--twice=yes");
        Assert.Equal(0, exit);
        Assert.Contains($"(characters: {bob.Name}) is now: player, banned until 2027-01-01 13:00 UTC", said, StringComparison.Ordinal);
        await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.Banned, HttpMethod.Get, ApiRoutes.Characters, null, bob.Player.Access);
        (exit, said) = await CommandAsync(api, "unban", bob.Player.Name);
        Assert.Equal(0, exit);
        Assert.Contains("not banned", said, StringComparison.Ordinal);
        Assert.Equal(0, (await CommandAsync(api, "unban", bob.Player.Name)).Exit); // nothing to take away: nothing to write down
        await api.SocialAsync(bob);

        var log = await api.DbAsync(db => db.ModerationLog.AsNoTracking().OrderBy(l => l.Id).ToListAsync(Ct));
        Assert.Equal(["ban", "unban"], log.Select(l => l.Action));
        Assert.Equal("aimbot, --twice=yes", log[0].Reason);
        Assert.All(log, l => Assert.Equal((null, Guid.Parse(bob.Id)), (l.ActorAccountId, l.TargetAccountId)));
    }

    /// <summary>For who is not in the game, or not since the game server started: the panel cannot reach them (ADR 017).</summary>
    [Fact]
    public async Task MuteCommand_AndUnmute_WorkByEitherName_AndAreLogged()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var bob = await api.PersonAsync();
        Task<DateTimeOffset?> MutedUntilAsync() => api.DbAsync(db => db.Accounts.AsNoTracking().Where(a => a.Id == Guid.Parse(bob.Id))
            .Select(a => a.MutedUntil).SingleAsync(Ct));

        var (exit, said) = await CommandAsync(api, "mute", bob.Name, "90", "shouting");
        Assert.Equal(0, exit);
        Assert.Contains("is now: player, not banned, muted until 2027-01-01 13:30 UTC", said, StringComparison.Ordinal);
        Assert.Equal(api.Clock.GetUtcNow().AddMinutes(90), await MutedUntilAsync());
        Assert.False((await StandingOfAsync(api, bob.Id)).IsBanned, "a mute is no ban");
        (exit, said) = await CommandAsync(api, "unmute", bob.Player.Name);
        Assert.Equal(0, exit);
        Assert.Contains("not banned, not muted", said, StringComparison.Ordinal);
        Assert.Null(await MutedUntilAsync());
        Assert.Equal(0, (await CommandAsync(api, "unmute", bob.Name)).Exit); // nothing to take away: nothing to write down

        var log = await api.DbAsync(db => db.ModerationLog.AsNoTracking().OrderBy(l => l.Id).ToListAsync(Ct));
        Assert.Equal(["mute", "unmute"], log.Select(l => l.Action));
        Assert.Equal(("shouting", "unmute command"), (log[0].Reason, log[1].Reason));
        Assert.All(log, l => Assert.Equal((null, Guid.Parse(bob.Id)), (l.ActorAccountId, l.TargetAccountId)));
    }

    [Fact]
    public async Task MuteCommand_UnknownNameWrongWordsOrAnAdmin_ChangesNothing_AndSaysWhy()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (ann, bob) = (await api.PersonAsync(), await api.PersonAsync());
        await MakeAdminAsync(api, ann);
        var before = await SnapshotAsync(api);
        foreach (var args in new string[][]
                 {
                     ["mute"], ["mute", bob.Name], ["mute", bob.Name, "10"], ["mute", bob.Name, "0", "x"], ["mute", bob.Name, "5256001", "x"],
                     ["mute", bob.Name, "1", "two\nlines"], ["unmute"], ["unmute", bob.Name, "now"],
                 })
        {
            Assert.Equal(2, (await CommandAsync(api, args)).Exit);
        }

        var (exit, said) = await CommandAsync(api, "mute", "nobody", "10", "x");
        Assert.Equal(1, exit);
        Assert.Contains("There is no account 'nobody', and no character.", said, StringComparison.Ordinal);
        Assert.Equal(1, (await CommandAsync(api, "unmute", "nobody")).Exit);
        (exit, said) = await CommandAsync(api, "mute", ann.Name, "10", "x");
        Assert.Equal(1, exit);
        Assert.Contains("is an admin", said, StringComparison.Ordinal);
        Assert.Equal(before, await SnapshotAsync(api));
    }

    [Fact]
    public async Task BanCommand_WrongWordsOrAnAdmin_ChangesNothing()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (ann, bob) = (await api.PersonAsync(), await api.PersonAsync());
        await MakeAdminAsync(api, ann);
        var before = await SnapshotAsync(api);
        foreach (var args in new string[][]
                 {
                     ["ban"], ["ban", bob.Name], ["ban", bob.Name, "10"], ["ban", bob.Name, "10", " "], ["ban", bob.Name, "0", "x"], ["ban", bob.Name, "-1", "x"],
                     ["ban", bob.Name, "5256001", "x"], ["ban", bob.Name, "99999999999", "x"], ["ban", bob.Name, "x", "x"], ["ban", bob.Name, "1", new string('x', 201)],
                     ["ban", bob.Name, "1", "two\nlines"], ["unban"], ["unban", bob.Name, "now"],
                 })
        {
            Assert.Equal(2, (await CommandAsync(api, args)).Exit);
        }

        Assert.Equal(1, (await CommandAsync(api, "ban", "nobody", "10", "x")).Exit);
        Assert.Equal(1, (await CommandAsync(api, "ban", ann.Name, "10", "x")).Exit);
        Assert.Equal(before, await SnapshotAsync(api));
        Assert.Equal(0, (await CommandAsync(api, "ban", bob.Name, "5256000", "x")).Exit);
        Assert.False(AccountCommands.IsCommand(["--urls=http://localhost"]));
        Assert.False(AccountCommands.IsCommand([]));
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

    private static async Task<string[]> ApartAsync(TestApi api, TestServer server, Person person) =>
        (await PlayersAsync(api, server)).Single(p => p.accountId == person.Id).apartFrom;

    /// <summary>ADR 042: a block reaches both of them, whoever set it, and only for characters that are here.</summary>
    [Fact]
    public async Task Blocks_AreToldToBoth_OnlyInTheSameRun_AndOnlyWhileTheyLast()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, elsewhere) = (await api.StartServerAsync("1"), await api.StartServerAsync("2"));
        var (ann, bob) = (await api.PersonAsync(), await api.PersonAsync());
        var (cia, dan) = (await api.PersonAsync(), await api.PersonAsync());
        await api.SocialAsync(ann, ApiRoutes.SocialBlock, bob.Account);
        await api.SocialAsync(cia, ApiRoutes.SocialBlock, ann.Account);
        await api.SocialAsync(ann, ApiRoutes.SocialBlock, dan.Account);
        await elsewhere.JoinAsync(dan.Player, dan.Character);

        Assert.Empty((await server.JoinAsync(ann.Player, ann.Character)).standing.apartFrom); // the others are not here
        Assert.Equal([ann.Character], (await server.JoinAsync(bob.Player, bob.Character)).standing.apartFrom); // who was blocked
        Assert.Equal([ann.Character], (await server.JoinAsync(cia.Player, cia.Character)).standing.apartFrom); // who did it
        Assert.Equal(new[] { bob.Character, cia.Character }.Order(), (await ApartAsync(api, server, ann)).Order());
        Assert.Equal([ann.Character], await ApartAsync(api, server, bob));
        Assert.Empty(await ApartAsync(api, elsewhere, dan));

        // Back again: told anew. Both have blocked each other: still once.
        await api.SocialAsync(bob, ApiRoutes.SocialBlock, ann.Account);
        Assert.Equal([ann.Character], (await server.JoinAsync(bob.Player, bob.Character)).standing.apartFrom);
        await api.SocialAsync(ann, ApiRoutes.SocialUnblock, bob.Account);
        Assert.Equal([ann.Character], await ApartAsync(api, server, bob)); // bob's own block is left
        await api.SocialAsync(bob, ApiRoutes.SocialUnblock, ann.Account);
        Assert.Empty(await ApartAsync(api, server, bob));
        Assert.Equal([cia.Character], await ApartAsync(api, server, ann));

        await server.StoreAsync(Left(cia.Character));
        Assert.Empty(await ApartAsync(api, server, ann));
    }

    /// <summary>A friend and an open request are no block.</summary>
    [Fact]
    public async Task Blocks_AreNotTheOtherRelations()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var server = await api.StartServerAsync();
        var people = await api.PartyAsync(2);
        var asked = await api.PersonAsync();
        await api.SocialAsync(people[0], ApiRoutes.SocialFriendRequest, new SocialNameRequest { characterName = asked.Name });
        foreach (var person in people.Append(asked))
        {
            Assert.Empty((await server.JoinAsync(person.Player, person.Character)).standing.apartFrom);
        }

        Assert.All(await PlayersAsync(api, server), p => Assert.Empty(p.apartFrom));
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

    internal static async Task<(TestApi Api, TestServer Server, Person Admin, Person Target)> InTheWorldAsync(PostgresFixture postgres)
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
        await ModerateAsync(api, server, Request(admin, target, "mute", 5)); // who has gone is still within reach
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

        var two = await api.StartServerAsync("2");
        await two.JoinAsync(elsewhere.Player, elsewhere.Character);
        var stranger = await api.PersonAsync();
        await two.JoinAsync(stranger.Player, stranger.Character);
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
                             (elsewhere, stranger), // of the other server
                         })
                {
                    await RefusedAsync(api, server.RunId, Request(actor, victim, action, minutes), HttpStatusCode.Forbidden, ApiErrorCodes.NotAllowed);
                }
            }

            // Never was on this server: only an end is possible (ADR 045), and here there is nothing to end.
            await RefusedAsync(api, server.RunId, Request(admin, stranger, action, 10), HttpStatusCode.Forbidden, ApiErrorCodes.NotAllowed);
            await ModerateAsync(api, server, Request(admin, stranger, action, 0));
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

    /// <summary>ADR 045: who was banned elsewhere, or before the server started again, can be forgiven from the game.</summary>
    [Theory]
    [InlineData("ban")]
    [InlineData("mute")]
    public async Task Ending_WorksForWhoWasNeverHere_AndOnlyOnce(string action)
    {
        var (api, server, admin, _) = await InTheWorldAsync(postgres);
        await using var _ = api;
        var stranger = await api.PersonAsync();
        Assert.Equal(0, (await CommandAsync(api, action, stranger.Name, "60", "spam")).Exit);

        var answer = await ModerateAsync(api, server, Request(admin, stranger, action, 0, "sorry"));
        Assert.Equal((stranger.Id, "", ""), (answer.targetAccountId, answer.mutedUntil, answer.bannedUntil));
        await api.SocialAsync(stranger);
        var last = await api.DbAsync(db => db.ModerationLog.AsNoTracking().OrderBy(l => l.Id).LastAsync(Ct));
        Assert.Equal(("un" + action, Guid.Parse(admin.Id), Guid.Parse(stranger.Id), "sorry"),
            (last.Action, last.ActorAccountId!.Value, last.TargetAccountId, last.Reason));

        // A second click, and one that has ended by itself: nothing to end, nothing to write.
        var before = await SnapshotAsync(api);
        await ModerateAsync(api, server, Request(admin, stranger, action, 0));
        Assert.Equal(before, await SnapshotAsync(api));
        Assert.Equal(0, (await CommandAsync(api, action, stranger.Name, "1", "spam")).Exit);
        api.Clock.Advance(60);
        before = await SnapshotAsync(api);
        await ModerateAsync(api, server, Request(admin, stranger, action, 0));
        Assert.Equal(before, await SnapshotAsync(api));
    }

    // ------------------------------------------------------------------ the list of bans (ADR 045)

    private static string BansOf(string run) => ApiRoutes.WithId(ApiRoutes.GameServerBans, run);

    private static Task<BanListResponse> BansAsync(TestApi api, TestServer server, Person actor) =>
        api.OkAsync<BanListResponse>(HttpMethod.Post, BansOf(server.RunId), new BanListRequest { actorAccountId = actor.Id }, TestApi.ServiceToken);

    [Fact]
    public async Task Bans_AreThoseThatLast_OfEverybody_LastGivenFirst()
    {
        var (api, server, admin, target) = await InTheWorldAsync(postgres);
        await using var _ = api;
        var none = await BansAsync(api, server, admin);
        Assert.Equal((0, false), (none.bans.Length, none.more));

        var (stranger, over) = (await api.PersonAsync(), await api.PersonAsync());
        await CommandAsync(api, "ban", over.Name, "1", "short");
        await CommandAsync(api, "ban", stranger.Name, "60", "first reason");
        api.Clock.Advance(60);
        await ModerateAsync(api, server, Request(admin, target, "mute", 10));
        api.Clock.Advance(1);
        await CommandAsync(api, "ban", stranger.Name, "120", "second reason");
        await ModerateAsync(api, server, Request(admin, target, "ban", 5, ""));

        var list = await BansAsync(api, server, admin);

        Assert.False(list.more);
        Assert.Equal(
            [
                $"{target.Id}|{target.Name}|ban|2027-01-01T12:06:01.0000000Z|2027-01-01T12:01:01.0000000Z|",
                $"{stranger.Id}|{stranger.Name}|ban|2027-01-01T14:01:01.0000000Z|2027-01-01T12:01:01.0000000Z|second reason",
                $"{target.Id}|{target.Name}|mute|2027-01-01T12:11:00.0000000Z|2027-01-01T12:01:00.0000000Z|shouting",
            ], list.bans.Select(b => string.Join('|', b.accountId, string.Join(',', b.characterNames), b.action, b.until, b.givenAt, b.reason)));

        await ModerateAsync(api, server, Request(admin, stranger, "ban", 0));
        Assert.Equal([target.Id, target.Id], (await BansAsync(api, server, admin)).bans.Select(b => b.accountId));
    }

    /// <summary>An account name is half of a login: not even an admin gets it, also not in place of a character that is missing.</summary>
    [Fact]
    public async Task Bans_NeverHoldAnAccountName()
    {
        var (api, server, admin, _) = await InTheWorldAsync(postgres);
        await using var _ = api;
        var stranger = await api.PersonAsync();
        api.Clock.Advance(1);
        await api.CreateCharacterAsync(stranger.Player, "hero_second");
        var empty = await api.RegisterAsync("login_" + TestApi.NewName());
        await CommandAsync(api, "ban", stranger.Name, "60", "spam");
        await CommandAsync(api, "ban", empty.Name, "60", "spam");

        using var response = await api.SendAsync(
            HttpMethod.Post, BansOf(server.RunId), new BanListRequest { actorAccountId = admin.Id }, TestApi.ServiceToken);
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains($"[\"{stranger.Name}\",\"hero_second\"]", text, StringComparison.Ordinal);
        Assert.Contains($"\"accountId\":\"{empty.AccountId}\",\"characterNames\":[]", text, StringComparison.Ordinal);
        Assert.DoesNotContain("login_", text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Also one that nobody wrote down: a change by hand in the database.</summary>
    [Fact]
    public async Task Bans_AreAtMost100_AndSayThatThereAreMore()
    {
        var (api, server, admin, target) = await InTheWorldAsync(postgres);
        await using var _ = api;
        var until = api.Clock.GetUtcNow().AddMinutes(10);
        async Task FillAsync(int count) => await api.DbAsync(async db =>
        {
            for (var i = 0; i < count; i++)
            {
                var name = "login_" + TestApi.NewName();
                db.Accounts.Add(new Data.Account
                {
                    Id = Guid.NewGuid(), Name = name, NameKey = name.ToLowerInvariant(), PasswordHash = "x", CreatedAt = until, BannedUntil = until,
                });
            }

            return await db.SaveChangesAsync(Ct);
        });

        await FillAsync(99);
        await ModerateAsync(api, server, Request(admin, target, "mute", 10));
        var full = await BansAsync(api, server, admin);
        Assert.Equal((100, false), (full.bans.Length, full.more));
        Assert.Equal((target.Id, "mute"), (full.bans[0].accountId, full.bans[0].action)); // the only one with a time
        Assert.All(full.bans[1..], b => Assert.Equal(("ban", "", ""), (b.action, b.givenAt, b.reason)));

        await FillAsync(1);
        var more = await BansAsync(api, server, admin);
        Assert.Equal((100, true), (more.bans.Length, more.more));
    }

    [Fact]
    public async Task Bans_ForAnybodyElse_AreRefused()
    {
        var (api, server, admin, target) = await InTheWorldAsync(postgres);
        await using var _ = api;
        var (elsewhere, offline) = (await api.PersonAsync(), await api.PersonAsync());
        await MakeAdminAsync(api, elsewhere);
        await MakeAdminAsync(api, offline);
        await (await api.StartServerAsync("2")).JoinAsync(elsewhere.Player, elsewhere.Character);
        Task NoAsync(string run, string? actor, HttpStatusCode status, string code) => api.RefusedAsync(
            status, code, HttpMethod.Post, BansOf(run), new BanListRequest { actorAccountId = actor! }, TestApi.ServiceToken);

        foreach (var actor in new[] { target.Id, elsewhere.Id, offline.Id, NewId() })
        {
            await NoAsync(server.RunId, actor, HttpStatusCode.Forbidden, ApiErrorCodes.NotAllowed);
        }

        foreach (var actor in new[] { null, "", admin.Name })
        {
            await NoAsync(server.RunId, actor, HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest);
        }

        await NoAsync(NewId(), admin.Id, HttpStatusCode.NotFound, ApiErrorCodes.RunEnded);
        await server.StoreAsync(Left(admin.Character));
        await NoAsync(server.RunId, admin.Id, HttpStatusCode.Forbidden, ApiErrorCodes.NotAllowed);
        await api.StartServerAsync("1");
        await NoAsync(server.RunId, admin.Id, HttpStatusCode.Conflict, ApiErrorCodes.RunEnded);
    }

    /// <summary>The database keeps less of a second than the program does.</summary>
    [Fact]
    public async Task Moderation_GivesTheTimeThatTheListGives()
    {
        var (api, server, admin, target) = await InTheWorldAsync(postgres);
        await using var _ = api;
        api.Clock.Advance(0.1234567);
        var answer = await ModerateAsync(api, server, Request(admin, target, "mute", 5));
        Assert.Equal(answer.mutedUntil, (await PlayersAsync(api, server)).Single(p => p.accountId == target.Id).mutedUntil);
    }

    /// <summary>The run ends while the list is being made: that is not "everybody has left".</summary>
    [Fact]
    public async Task Players_WhileTheRunEnds_IsNoEmptyList()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, _, _) = await api.PlayingAsync();
        await using var connection = new Npgsql.NpgsqlConnection(await api.DbAsync(db => Task.FromResult(db.Database.GetConnectionString())));
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var hold = new Npgsql.NpgsqlCommand("LOCK TABLE party_members IN ACCESS EXCLUSIVE MODE", connection, transaction))
        {
            await hold.ExecuteNonQueryAsync(Ct);
        }

        var asking = api.SendAsync(HttpMethod.Get, PlayersOf(server.RunId), null, TestApi.ServiceToken);
        await Task.Delay(300, Ct);
        await api.StartServerAsync();
        await transaction.CommitAsync(Ct);
        using var answer = await asking;
        Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode);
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
