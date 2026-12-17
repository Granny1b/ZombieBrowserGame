using System.Net;
using Game.Api.Social;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.Social;
using Microsoft.EntityFrameworkCore;
using static Game.Api.Tests.Persistence.Journal;

namespace Game.Api.Tests.Persistence;

/// <summary>Friends and blocks (ADR 019) against a real PostgreSQL.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class SocialTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SocialNameRequest Named(string name) => new() { characterName = name };

    private static SocialAccountRequest Answer(Person other, bool accept) => new() { accountId = other.Id, accept = accept };

    private static string[] Names(FriendDto[] people) => [.. people.Select(p => p.characterName)];

    [Fact]
    public async Task NewAccount_HasNobody_AndNoNulls()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var player = await api.RegisterAsync(); // not even a character
        using var response = await api.SendAsync(HttpMethod.Get, ApiRoutes.Social, null, player.Access);
        Assert.Equal(
            """
            {"friends":[],"requests":[],"sent":[],"blocked":[],"party":{"id":"","leaderAccountId":"","members":[],"startNo":0,"startServerId":"","called":false,"maxMembers":4},"invites":[],"pollSeconds":3}
            """, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Request_Accept_MakesFriendsOnBothSides()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (ann, bob) = (await api.PersonAsync("Ann"), await api.PersonAsync("Bob"));

        Assert.Equal(["Bob"], Names((await api.SocialAsync(ann, ApiRoutes.SocialFriendRequest, Named("bOB"))).sent));
        var asked = await api.SocialAsync(bob);
        Assert.Equal((ann.Id, "Ann"), (Assert.Single(asked.requests).accountId, asked.requests[0].characterName));
        Assert.Empty(asked.friends);

        var after = await api.SocialAsync(bob, ApiRoutes.SocialFriendAnswer, Answer(ann, true));
        Assert.Equal(["Ann"], Names(after.friends));
        Assert.Empty(after.requests);
        var other = await api.SocialAsync(ann);
        Assert.Equal(["Bob"], Names(other.friends));
        Assert.Empty(other.sent);

        // Again, because an answer got lost: nothing new.
        await api.SocialAsync(bob, ApiRoutes.SocialFriendAnswer, Answer(ann, true));
        await api.SocialAsync(ann, ApiRoutes.SocialFriendRequest, Named("Bob"));
        Assert.Equal(2, await api.DbAsync(db => db.AccountRelations.CountAsync(Ct)));
        await api.AssertSocialIsWholeAsync();
    }

    [Fact]
    public async Task Request_FromBothSides_IsAFriendship()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (ann, bob) = (await api.PersonAsync("Ann"), await api.PersonAsync("Bob"));
        await api.SocialAsync(ann, ApiRoutes.SocialFriendRequest, Named("Bob"));
        Assert.Equal(["Ann"], Names((await api.SocialAsync(bob, ApiRoutes.SocialFriendRequest, Named("Ann"))).friends));
        await api.AssertSocialIsWholeAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Request_RefusedOrTakenBack_IsGone(bool refused)
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (ann, bob) = (await api.PersonAsync("Ann"), await api.PersonAsync("Bob"));
        await api.SocialAsync(ann, ApiRoutes.SocialFriendRequest, Named("Bob"));
        for (var i = 0; i < 2; i++) // the second time nothing is left to do
        {
            await (refused
                ? api.SocialAsync(bob, ApiRoutes.SocialFriendAnswer, Answer(ann, false))
                : api.SocialAsync(ann, ApiRoutes.SocialFriendRemove, bob.Account));
        }

        await api.RefusedAsync(HttpStatusCode.NotFound, ApiErrorCodes.UnknownPlayer, bob, ApiRoutes.SocialFriendAnswer, Answer(ann, true));
        Assert.Equal(0, await api.DbAsync(db => db.AccountRelations.CountAsync(Ct)));
    }

    /// <summary>Nobody can accept their own request, or one that was made to somebody else.</summary>
    [Fact]
    public async Task Answer_ToWhatWasNotAsked_IsRefused()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (ann, bob, eve) = (await api.PersonAsync("Ann"), await api.PersonAsync("Bob"), await api.PersonAsync("Eve"));
        await api.SocialAsync(ann, ApiRoutes.SocialFriendRequest, Named("Bob"));
        await api.RefusedAsync(HttpStatusCode.NotFound, ApiErrorCodes.UnknownPlayer, ann, ApiRoutes.SocialFriendAnswer, Answer(bob, true));
        await api.RefusedAsync(HttpStatusCode.NotFound, ApiErrorCodes.UnknownPlayer, eve, ApiRoutes.SocialFriendAnswer, Answer(ann, true));
        Assert.Empty((await api.SocialAsync(ann)).friends);

        // A refusal of something else must not take the request away either.
        await api.SocialAsync(ann, ApiRoutes.SocialFriendAnswer, Answer(bob, false));
        Assert.Single((await api.SocialAsync(bob)).requests);
    }

    [Fact]
    public async Task Remove_EndsItForBoth()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var people = await api.FriendsAsync(3);
        await api.SocialAsync(people[0], ApiRoutes.PartyInvite, people[1].Account);

        Assert.Equal([people[2].Name], Names((await api.SocialAsync(people[0], ApiRoutes.SocialFriendRemove, people[1].Account)).friends));

        var other = await api.SocialAsync(people[1]);
        Assert.Empty(other.friends);
        Assert.Empty(other.invites); // no longer wanted
        await api.SocialAsync(people[0], ApiRoutes.SocialFriendRemove, people[1].Account); // again
        await api.AssertSocialIsWholeAsync();
    }

    [Fact]
    public async Task Block_EndsEverything_AndStopsBothDirections()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var people = await api.FriendsAsync(2);
        var (ann, bob) = (people[0], people[1]);
        await api.SocialAsync(ann, ApiRoutes.PartyInvite, bob.Account);

        Assert.Equal([ann.Name], Names((await api.SocialAsync(bob, ApiRoutes.SocialBlock, ann.Account)).blocked));
        await api.SocialAsync(bob, ApiRoutes.SocialBlock, ann.Account); // again

        // Ann sees nobody any more, and not that she is blocked until she tries something.
        var seen = await api.SocialAsync(ann);
        Assert.Equal((0, 0, 0, 0), (seen.friends.Length, seen.sent.Length, seen.blocked.Length, seen.requests.Length));
        Assert.Empty((await api.SocialAsync(bob)).invites);
        foreach (var (who, whom) in new[] { (ann, bob), (bob, ann) })
        {
            await api.RefusedAsync(HttpStatusCode.Conflict, ApiErrorCodes.Blocked, who, ApiRoutes.SocialFriendRequest, Named(whom.Name));
            await api.RefusedAsync(HttpStatusCode.Conflict, ApiErrorCodes.Blocked, who, ApiRoutes.PartyInvite, whom.Account);
        }

        // Each has a block of their own; taking one away leaves the other.
        await api.SocialAsync(ann, ApiRoutes.SocialBlock, bob.Account);
        await api.SocialAsync(ann, ApiRoutes.SocialUnblock, bob.Account);
        await api.SocialAsync(ann, ApiRoutes.SocialFriendRemove, bob.Account);
        await api.RefusedAsync(HttpStatusCode.Conflict, ApiErrorCodes.Blocked, ann, ApiRoutes.SocialFriendRequest, Named(bob.Name));
        Assert.Single((await api.SocialAsync(bob, ApiRoutes.SocialFriendRemove, ann.Account)).blocked); // "remove" is not "unblock"
        await api.SocialAsync(bob, ApiRoutes.SocialUnblock, ann.Account);
        await api.BefriendAsync(ann, bob);
        await api.AssertSocialIsWholeAsync();
    }

    [Fact]
    public async Task Block_OfARequest_TakesItAway()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (ann, bob) = (await api.PersonAsync("Ann"), await api.PersonAsync("Bob"));
        await api.SocialAsync(ann, ApiRoutes.SocialFriendRequest, Named("Bob"));
        Assert.Empty((await api.SocialAsync(bob, ApiRoutes.SocialBlock, ann.Account)).requests);
        await api.AssertSocialIsWholeAsync();
    }

    /// <summary>The account name is half of a login: it is in no answer, and nobody is found by it.</summary>
    [Fact]
    public async Task AccountNames_AreNeverShownOrFound()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var people = await api.PartyAsync(3);
        var me = people[0];
        var (asking, asked, blocked, inviting) = (await api.PersonAsync(), await api.PersonAsync(), await api.PersonAsync(), await api.PersonAsync());
        await api.SocialAsync(asking, ApiRoutes.SocialFriendRequest, Named(me.Name));
        await api.SocialAsync(me, ApiRoutes.SocialFriendRequest, Named(asked.Name));
        await api.SocialAsync(me, ApiRoutes.SocialBlock, blocked.Account);
        await api.BefriendAsync(me, inviting);
        await api.SocialAsync(inviting, ApiRoutes.PartyInvite, me.Account);
        Person[] all = [.. people, asking, asked, blocked, inviting];

        using (var response = await api.SendAsync(HttpMethod.Get, ApiRoutes.Social, null, me.Player.Access))
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.All(all, p => Assert.Contains(p.Name, text, StringComparison.Ordinal));
            Assert.DoesNotContain("login", text, StringComparison.OrdinalIgnoreCase);
        }

        foreach (var name in all.Select(p => p.Player.Name).Append("nobody_has_this").Append("x").Append(""))
        {
            await api.RefusedAsync(HttpStatusCode.NotFound, ApiErrorCodes.UnknownPlayer, me, ApiRoutes.SocialFriendRequest, Named(name));
        }
    }

    [Fact]
    public async Task Request_WithoutACharacter_IsRefused()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var ann = await api.PersonAsync();
        var nobody = new Person(await api.RegisterAsync(), "", "");
        await api.RefusedAsync(HttpStatusCode.NotFound, ApiErrorCodes.UnknownCharacter, nobody, ApiRoutes.SocialFriendRequest, Named(ann.Name));
    }

    [Fact]
    public async Task Oneself_AndAccountsThatDoNotExist_AreRefused()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var ann = await api.PersonAsync();
        await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.NotAllowed, ann, ApiRoutes.SocialFriendRequest, Named(ann.Name));
        string[] routes = [ApiRoutes.SocialFriendAnswer, ApiRoutes.SocialFriendRemove, ApiRoutes.SocialBlock, ApiRoutes.SocialUnblock, ApiRoutes.PartyInvite];
        foreach (var route in routes)
        {
            await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.NotAllowed, ann, route, ann.Account);
            await api.RefusedAsync(HttpStatusCode.NotFound, ApiErrorCodes.UnknownPlayer, ann, route, new SocialAccountRequest { accountId = NewId() });
            foreach (var id in new[] { null, "", "nonsense" })
            {
                await api.RefusedAsync(HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest, ann, route, new SocialAccountRequest { accountId = id! });
            }

            await api.RefusedAsync(HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest, ann, route, "{\"accountId\":7}");
        }

        Assert.Equal(0, await api.DbAsync(async db => await db.AccountRelations.CountAsync(Ct) + await db.Parties.CountAsync(Ct)));
    }

    [Fact]
    public async Task Online_IsTheLast30Seconds_OrInTheWorld()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var server = await api.StartServerAsync();
        var people = await api.FriendsAsync(2);
        var (ann, bob) = (people[0], people[1]);

        async Task SeenAsync(bool online, bool inWorld)
        {
            var friend = Assert.Single((await api.SocialAsync(ann)).friends);
            Assert.Equal((online, inWorld), (friend.online, friend.inWorld));
        }

        await api.SocialAsync(bob);
        api.Clock.Advance(30);
        await SeenAsync(true, false);
        api.Clock.Advance(1);
        await SeenAsync(false, false);

        // In the world without a request of his own: the game is what keeps him there.
        Assert.Equal(3, (await api.SocialAsync(bob)).pollSeconds);
        await server.JoinAsync(bob.Player, bob.Character);
        Assert.Equal(5, (await api.SocialAsync(bob)).pollSeconds);
        api.Clock.Advance(120);
        await SeenAsync(true, true);
        api.Clock.Advance(1);
        await SeenAsync(false, false); // the server counts as lost, before anybody ended its run
        await server.StoreAsync();
        await SeenAsync(true, true);
        await server.StoreAsync(Left(bob.Character));
        await SeenAsync(false, false);
    }

    /// <summary>Somebody who only asked, was asked or is blocked is no friend: their comings and goings are not told.</summary>
    [Fact]
    public async Task Online_IsNotToldToOthers()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var server = await api.StartServerAsync();
        var (ann, bob, eve) = (await api.PersonAsync(), await api.PersonAsync(), await api.PersonAsync());
        foreach (var other in new[] { bob, eve })
        {
            await server.JoinAsync(other.Player, other.Character);
        }

        await api.SocialAsync(ann, ApiRoutes.SocialFriendRequest, Named(bob.Name));
        await api.SocialAsync(eve, ApiRoutes.SocialFriendRequest, Named(ann.Name));
        var seen = await api.SocialAsync(ann);
        Assert.Equal((1, 1), (seen.sent.Length, seen.requests.Length));
        var blocked = (await api.SocialAsync(ann, ApiRoutes.SocialBlock, eve.Account)).blocked;
        Assert.Single(blocked);
        Assert.All([.. seen.sent, .. seen.requests, .. blocked], f => Assert.Equal((false, false), (f.online, f.inWorld)));
    }

    /// <summary>A friend goes by the character they play, and by the selected one otherwise; a stranger only by the latter.</summary>
    [Fact]
    public async Task Name_IsTheCharacterThatPlays()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var server = await api.StartServerAsync();
        var (ann, bob, eve) = (await api.PersonAsync(), await api.PersonAsync("First"), await api.PersonAsync());
        await api.BefriendAsync(ann, bob);
        await api.CreateCharacterAsync(bob.Player, "Second");
        Assert.Equal(["Second"], Names((await api.SocialAsync(ann)).friends));
        await server.JoinAsync(bob.Player, bob.Character);
        Assert.Equal(["First"], Names((await api.SocialAsync(ann)).friends));
        Assert.Equal(["Second"], Names((await api.SocialAsync(eve, ApiRoutes.SocialFriendRequest, Named("first"))).sent));
    }

    [Fact]
    public async Task Limits_OnRequestsAndFriends()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (ann, bob) = (await api.PersonAsync(), await api.PersonAsync());
        await FillAsync(api, ann, "requested", FriendService.MaxSent);
        await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.NotAllowed, ann, ApiRoutes.SocialFriendRequest, Named(bob.Name));

        await api.SocialAsync(bob, ApiRoutes.SocialFriendRequest, Named(ann.Name));
        await FillAsync(api, ann, "friend", FriendService.MaxFriends);
        await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.NotAllowed, ann, ApiRoutes.SocialFriendAnswer, Answer(bob, true));
        Assert.Single((await api.SocialAsync(ann)).requests); // and can still be accepted when there is room
        await api.DbAsync(db => db.Database.ExecuteSqlAsync(
            $"DELETE FROM accounts WHERE name_key = 'friend1'", Ct));
        Assert.Equal(FriendService.MaxFriends, (await api.SocialAsync(ann, ApiRoutes.SocialFriendAnswer, Answer(bob, true))).friends.Length);
    }

    private static Task<int> FillAsync(TestApi api, Person person, string kind, int count) => api.DbAsync(db => db.Database.ExecuteSqlAsync(
        $"""
         WITH extra AS (INSERT INTO accounts (id, name, name_key, password_hash, created_at)
             SELECT gen_random_uuid(), {kind} || n, {kind} || n, 'x', now() FROM generate_series(1, {count}) n RETURNING id)
         INSERT INTO account_relations SELECT {Guid.Parse(person.Id)}, id, {kind}, now() FROM extra
         """, Ct));

    [Fact]
    public async Task Requests_TooFast_Are429()
    {
        await using var api = await TestApi.CreateAsync(postgres, new() { ["RateLimits:FriendRequestPerMinute"] = "2" });
        var ann = await api.PersonAsync();
        await api.RefusedAsync(HttpStatusCode.NotFound, ApiErrorCodes.UnknownPlayer, ann, ApiRoutes.SocialFriendRequest, Named("nobody"));
        await api.RefusedAsync(HttpStatusCode.NotFound, ApiErrorCodes.UnknownPlayer, ann, ApiRoutes.SocialFriendRequest, Named("nobody"));
        await api.RefusedAsync(HttpStatusCode.TooManyRequests, ApiErrorCodes.TooManyRequests, ann, ApiRoutes.SocialFriendRequest, Named("nobody"));
        await api.SocialAsync(ann); // only this route
    }

    /// <summary>A banned account is out of everything at once, also with a token from before, and trying does not make it online.</summary>
    [Fact]
    public async Task Banned_CannotUseIt_AndIsNotOnline()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var people = await api.FriendsAsync(2);
        api.Clock.Advance(40);
        var (id, until) = (Guid.Parse(people[1].Id), api.Clock.GetUtcNow().AddHours(1));
        await api.DbAsync(db => db.Accounts.Where(a => a.Id == id).ExecuteUpdateAsync(set => set.SetProperty(a => a.BannedUntil, until), Ct));
        await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.Banned, HttpMethod.Get, ApiRoutes.Social, null, people[1].Player.Access);
        Assert.False(Assert.Single((await api.SocialAsync(people[0])).friends).online);
    }

    [Fact]
    public void Presence_ForgetsWhoIsGone()
    {
        var clock = new TestClock();
        var presence = new Auth.Presence(clock);
        for (var i = 0; i < 100; i++)
        {
            presence.Seen(Guid.NewGuid());
        }

        Assert.Equal(100, presence.Count);
        clock.Advance(61);
        presence.Seen(Guid.NewGuid());
        Assert.Equal(1, presence.Count);
    }
}
