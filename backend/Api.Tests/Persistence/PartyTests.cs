using System.Net;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.Social;
using Microsoft.EntityFrameworkCore;

namespace Game.Api.Tests.Persistence;

/// <summary>Parties and the common start (ADR 019) against a real PostgreSQL.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class PartyTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PartyAnswerRequest Yes(string party) => new() { partyId = party, accept = true };

    private static PartyAnswerRequest No(string party) => new() { partyId = party, accept = false };

    private static PartyReadyRequest Ready(bool ready = true) => new() { ready = ready };

    private static PartyStartRequest To(string server) => new() { serverId = server };

    private static string[] Members(SocialResponse answer) => [.. answer.party.members.Select(m => m.characterName)];

    [Fact]
    public async Task Invite_Accept_BothSeeTheSameParty()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var people = await api.FriendsAsync(2);
        var (ann, bob) = (people[0], people[1]);

        var made = (await api.SocialAsync(ann, ApiRoutes.PartyInvite, bob.Account)).party;
        Assert.Equal((ann.Id, 0, "", 4), (made.leaderAccountId, made.startNo, made.startServerId, made.maxMembers));
        Assert.Equal(ann.Name, Assert.Single(made.members).characterName);

        var invited = await api.SocialAsync(bob);
        Assert.Equal("", invited.party.id);
        var invite = Assert.Single(invited.invites);
        Assert.Equal((made.id, ann.Name, "2027-01-01T12:05:00.0000000Z"), (invite.partyId, invite.fromName, invite.expiresAt));

        api.Clock.Advance(1);
        var joined = await api.SocialAsync(bob, ApiRoutes.PartyAnswer, Yes(made.id));
        Assert.Empty(joined.invites);
        Assert.Equal(made.id, joined.party.id);
        Assert.Equal([ann.Name, bob.Name], Members(joined));
        Assert.All(joined.party.members, m => Assert.Equal((true, false, false), (m.online, m.inWorld, m.ready)));
        Assert.Equal([ann.Name, bob.Name], Members(await api.SocialAsync(ann)));
        await api.SocialAsync(bob, ApiRoutes.PartyAnswer, Yes(made.id)); // the answer got lost
        await api.SocialAsync(ann, ApiRoutes.PartyInvite, bob.Account); // already here
        Assert.Equal(0, await api.DbAsync(db => db.PartyInvites.CountAsync(Ct)));
        await api.AssertSocialIsWholeAsync();
    }

    [Fact]
    public async Task Invite_OnlyByTheLeader_AndOnlyFriends()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var people = await api.PartyAsync(2);
        var stranger = await api.PersonAsync();
        await api.BefriendAsync(people[1], stranger);
        await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.NotLeader, people[1], ApiRoutes.PartyInvite, stranger.Account);
        await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.NotAllowed, people[0], ApiRoutes.PartyInvite, stranger.Account);

        // Having asked is not enough to send invitations.
        await api.SocialAsync(people[0], ApiRoutes.SocialFriendRequest, new SocialNameRequest { characterName = stranger.Name });
        await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.NotAllowed, people[0], ApiRoutes.PartyInvite, stranger.Account);
        Assert.Empty((await api.SocialAsync(stranger)).invites);
    }

    [Fact]
    public async Task Invite_RefusedExpiredTakenBackOrSomebodyElses_DoesNotWork()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var people = await api.FriendsAsync(3);
        var (ann, bob, eve) = (people[0], people[1], people[2]);
        Task NoWayInAsync(Person who, string party) =>
            api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.NotAllowed, who, ApiRoutes.PartyAnswer, Yes(party));

        var party = (await api.SocialAsync(ann, ApiRoutes.PartyInvite, bob.Account)).party.id;
        await NoWayInAsync(eve, party);
        await api.SocialAsync(eve, ApiRoutes.PartyAnswer, No(party)); // takes away nobody's invitation but their own
        Assert.Single((await api.SocialAsync(bob)).invites);
        Assert.Empty((await api.SocialAsync(bob, ApiRoutes.PartyAnswer, No(party))).invites);
        await NoWayInAsync(bob, party);

        await api.SocialAsync(ann, ApiRoutes.PartyInvite, bob.Account);
        api.Clock.Advance(299);
        Assert.Single((await api.SocialAsync(bob)).invites);
        api.Clock.Advance(1);
        Assert.Empty((await api.SocialAsync(bob)).invites);
        await NoWayInAsync(bob, party);

        await api.SocialAsync(ann, ApiRoutes.PartyInvite, bob.Account); // a new one in place of the expired one
        Assert.Single((await api.SocialAsync(bob)).invites);
        await api.SocialAsync(ann, ApiRoutes.PartyKick, bob.Account);
        await NoWayInAsync(bob, party);

        await api.SocialAsync(ann, ApiRoutes.PartyInvite, bob.Account);
        await api.SocialAsync(ann, ApiRoutes.PartyLeave); // and the party with it
        Assert.Empty((await api.SocialAsync(bob)).invites);
        await NoWayInAsync(bob, party);
        await NoWayInAsync(bob, Journal.NewId());
        await api.RefusedAsync(HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest, bob, ApiRoutes.PartyAnswer, Yes("nonsense"));
        Assert.Equal(0, await api.DbAsync(async db => await db.Parties.CountAsync(Ct) + await db.PartyInvites.CountAsync(Ct)));
    }

    [Fact]
    public async Task Party_HoldsFour()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var people = await api.PartyAsync(3);
        var (dan, eve) = (await api.PersonAsync(), await api.PersonAsync());
        await api.BefriendAsync(people[0], dan);
        await api.BefriendAsync(people[0], eve);
        var party = (await api.SocialAsync(people[0], ApiRoutes.PartyInvite, dan.Account)).party.id;
        await api.SocialAsync(people[0], ApiRoutes.PartyInvite, eve.Account);

        await api.SocialAsync(dan, ApiRoutes.PartyAnswer, Yes(party));
        await api.RefusedAsync(HttpStatusCode.Conflict, ApiErrorCodes.PartyFull, eve, ApiRoutes.PartyAnswer, Yes(party));
        await api.RefusedAsync(HttpStatusCode.Conflict, ApiErrorCodes.PartyFull, people[0], ApiRoutes.PartyInvite, eve.Account);

        // The invitation is still good when there is room again.
        await api.SocialAsync(dan, ApiRoutes.PartyLeave);
        Assert.Equal(4, (await api.SocialAsync(eve, ApiRoutes.PartyAnswer, Yes(party))).party.members.Length);
        await api.AssertSocialIsWholeAsync();
    }

    [Fact]
    public async Task Leader_Leaves_TheLongestMemberTakesOver_TheLastOneEndsIt()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var people = await api.PartyAsync(3);
        Assert.Equal("", (await api.SocialAsync(people[0], ApiRoutes.PartyLeave)).party.id);
        await api.SocialAsync(people[0], ApiRoutes.PartyLeave); // again

        var left = await api.SocialAsync(people[2]);
        Assert.Equal(people[1].Id, left.party.leaderAccountId);
        Assert.Equal([people[1].Name, people[2].Name], Members(left));
        await api.SocialAsync(people[2], ApiRoutes.PartyLeave);
        Assert.Equal(people[1].Id, (await api.SocialAsync(people[1])).party.leaderAccountId);
        await api.SocialAsync(people[1], ApiRoutes.PartyLeave);
        Assert.Equal(0, await api.DbAsync(db => db.Parties.CountAsync(Ct)));
    }

    [Fact]
    public async Task Leader_KicksAndHandsOver_OthersCannot()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var people = await api.PartyAsync(3);
        var (ann, bob, eve) = (people[0], people[1], people[2]);
        var stranger = await api.PersonAsync();
        foreach (var who in new[] { bob, stranger })
        {
            await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.NotLeader, who, ApiRoutes.PartyKick, ann.Account);
            await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.NotLeader, who, ApiRoutes.PartyLeader, who.Account);
            await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.NotLeader, who, ApiRoutes.PartyStart, To("1"));
        }

        await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.NotAllowed, ann, ApiRoutes.PartyKick, ann.Account);
        await api.RefusedAsync(HttpStatusCode.NotFound, ApiErrorCodes.UnknownPlayer, ann, ApiRoutes.PartyLeader, stranger.Account);

        Assert.Equal(bob.Id, (await api.SocialAsync(ann, ApiRoutes.PartyLeader, bob.Account)).party.leaderAccountId);
        await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.NotLeader, ann, ApiRoutes.PartyKick, eve.Account);
        Assert.Equal([bob.Name, eve.Name], Members(await api.SocialAsync(bob, ApiRoutes.PartyKick, ann.Account)));
        Assert.Equal("", (await api.SocialAsync(ann)).party.id);
        await api.AssertSocialIsWholeAsync();
    }

    /// <summary>Two friends who invite each other each have a party of their own: saying yes moves over.</summary>
    [Fact]
    public async Task Accept_FromAnotherParty_LeavesThatOne()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var people = await api.PartyAsync(3);
        var (ann, bob) = (people[0], people[1]);
        var outside = await api.PersonAsync();
        await api.BefriendAsync(ann, outside);
        var own = (await api.SocialAsync(ann)).party.id;
        var other = (await api.SocialAsync(outside, ApiRoutes.PartyInvite, ann.Account)).party.id;
        await api.SocialAsync(ann, ApiRoutes.PartyInvite, outside.Account);

        Assert.Equal(other, (await api.SocialAsync(ann, ApiRoutes.PartyAnswer, Yes(other))).party.id);

        var left = (await api.SocialAsync(bob)).party;
        Assert.Equal((own, bob.Id, 2), (left.id, left.leaderAccountId, left.members.Length));
        Assert.Empty((await api.SocialAsync(outside)).invites); // Ann's went with her
        await api.AssertSocialIsWholeAsync();
    }

    private static async Task<IEnumerable<bool>> CalledAsync(TestApi api, params Person[] people)
    {
        var called = new List<bool>();
        foreach (var person in people)
        {
            called.Add((await api.SocialAsync(person)).party.called);
        }

        return called;
    }

    [Fact]
    public async Task Start_WhenEverybodyIsReady_CallsThemOnce()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var people = await api.PartyAsync(2);
        var (ann, bob) = (people[0], people[1]);
        Task RefusedAsync(string code) => api.RefusedAsync(HttpStatusCode.Conflict, code, ann, ApiRoutes.PartyStart, To("1"));

        await RefusedAsync(ApiErrorCodes.NotReady);
        Assert.Equal([false, true], (await api.SocialAsync(bob, ApiRoutes.PartyReady, Ready())).party.members.Select(m => m.ready));
        await RefusedAsync(ApiErrorCodes.ServerOffline); // the leader need not be ready: pressing start says it

        await api.StartServerAsync("1");
        await api.SocialAsync(bob, ApiRoutes.PartyReady, Ready(false));
        await RefusedAsync(ApiErrorCodes.NotReady);
        Assert.Equal([false, false], await CalledAsync(api, ann, bob));
        await api.SocialAsync(bob, ApiRoutes.PartyReady, Ready());

        var started = (await api.SocialAsync(ann, ApiRoutes.PartyStart, To("1"))).party;
        Assert.Equal((1, "1", true), (started.startNo, started.startServerId, started.called));
        Assert.All(started.members, m => Assert.False(m.ready));
        Assert.Equal([true, true], await CalledAsync(api, ann, bob));
        Assert.Equal(1, (await api.SocialAsync(bob)).party.startNo);
        await RefusedAsync(ApiErrorCodes.NotReady); // pressed twice
        Assert.Equal([true, true], await CalledAsync(api, ann, bob));
        await api.RefusedAsync(HttpStatusCode.BadRequest, ApiErrorCodes.InvalidRequest, ann, ApiRoutes.PartyStart, To("../1"));

        api.Clock.Advance(29.9);
        Assert.Equal([true, true], await CalledAsync(api, ann, bob));
        api.Clock.Advance(0.1);
        Assert.Equal([false, false], await CalledAsync(api, ann, bob));
    }

    /// <summary>A closed laptop, or a friend who plays already, holds nobody up. Neither is called.</summary>
    [Fact]
    public async Task Start_DoesNotWaitForWhoIsGoneOrPlays()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var server = await api.StartServerAsync("1");
        var people = await api.PartyAsync(4);
        var (ann, bob, gone, plays) = (people[0], people[1], people[2], people[3]);
        await api.SocialAsync(gone, ApiRoutes.PartyReady, Ready());
        await server.JoinAsync(plays.Player, plays.Character);
        api.Clock.Advance(31);
        Assert.Equal([false, false, false, false], (await api.SocialAsync(bob)).party.members.Select(m => m.ready));
        await api.RefusedAsync(HttpStatusCode.Conflict, ApiErrorCodes.NotReady, ann, ApiRoutes.PartyStart, To("1")); // Bob is there
        await api.SocialAsync(bob, ApiRoutes.PartyReady, Ready());
        Assert.True((await api.SocialAsync(ann, ApiRoutes.PartyStart, To("1"))).party.called);
        Assert.Equal([true, true, false, false], await CalledAsync(api, ann, bob, gone, plays));
        await server.StoreAsync(Journal.Left(plays.Character));
        Assert.Equal([false], await CalledAsync(api, plays)); // also not when back in the menu
    }

    [Fact]
    public async Task Start_AloneOrFromTheWorld_Works()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var server = await api.StartServerAsync("1");
        var people = await api.PartyAsync(2);
        var (ann, bob) = (people[0], people[1]);
        api.Clock.Advance(31);
        Assert.Equal((1, true), await StartAsync()); // Bob has gone to bed
        await server.JoinAsync(ann.Player, ann.Character);
        await api.SocialAsync(bob, ApiRoutes.PartyReady, Ready());
        Assert.Equal((2, false), await StartAsync()); // Ann plays and calls Bob
        Assert.Equal([false, true], await CalledAsync(api, ann, bob));

        async Task<(int, bool)> StartAsync()
        {
            var party = (await api.SocialAsync(ann, ApiRoutes.PartyStart, To("1"))).party;
            return (party.startNo, party.called);
        }
    }

    /// <summary>A call ends with whatever the player says or does next, and does not come back.</summary>
    [Theory]
    [InlineData("ready")]
    [InlineData("not ready")]
    [InlineData("joins")]
    [InlineData("leaves and comes back")]
    [InlineData("is put out and comes back")]
    public async Task Call_EndsWhenThePlayer(string does)
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var server = await api.StartServerAsync("1");
        var people = await api.PartyAsync(3);
        var (ann, bob) = (people[0], people[1]);
        await api.SocialAsync(bob, ApiRoutes.PartyReady, Ready());
        await api.SocialAsync(people[2], ApiRoutes.PartyReady, Ready());
        var party = (await api.SocialAsync(ann, ApiRoutes.PartyStart, To("1"))).party.id;
        Assert.Equal([true, true, true], await CalledAsync(api, people));

        switch (does)
        {
            case "ready" or "not ready":
                Assert.False((await api.SocialAsync(bob, ApiRoutes.PartyReady, Ready(does == "ready"))).party.called);
                break;
            case "joins":
                await server.JoinAsync(bob.Player, bob.Character);
                Assert.Equal([false], await CalledAsync(api, bob));
                await server.StoreAsync(Journal.Left(bob.Character));
                break;
            default:
                await (does.StartsWith("leaves", StringComparison.Ordinal)
                    ? api.SocialAsync(bob, ApiRoutes.PartyLeave) : api.SocialAsync(ann, ApiRoutes.PartyKick, bob.Account));
                Assert.Equal([false], await CalledAsync(api, bob));
                await api.SocialAsync(ann, ApiRoutes.PartyInvite, bob.Account);
                await api.SocialAsync(bob, ApiRoutes.PartyAnswer, Yes(party));
                break;
        }

        Assert.Equal([true, false, true], await CalledAsync(api, people));
    }

    [Fact]
    public void Calls_ForgetWhatIsOver()
    {
        var clock = new TestClock();
        var calls = new Parties.PartyCalls(clock);
        var (party, one, two) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        calls.Start(party, 1, [one]);
        Assert.True(calls.IsCalled(one, party, 1));
        Assert.False(calls.IsCalled(one, party, 0)); // not stored yet, or never
        Assert.False(calls.IsCalled(one, party, 2)); // started again without this one
        Assert.False(calls.IsCalled(one, Guid.NewGuid(), 1));
        clock.Advance(30);
        calls.Start(party, 2, [two]);
        Assert.Equal(1, calls.Count);
    }

    /// <summary>A common friend cannot bring together who has blocked whom.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Join_WhereSomebodyIsBlocked_IsRefused(bool isOwnBlock)
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var people = await api.FriendsAsync(3);
        var (mid, inside, outside) = (people[0], people[1], people[2]);
        await (isOwnBlock ? api.SocialAsync(outside, ApiRoutes.SocialBlock, inside.Account) : api.SocialAsync(inside, ApiRoutes.SocialBlock, outside.Account));
        var party = (await api.SocialAsync(mid, ApiRoutes.PartyInvite, inside.Account)).party.id;
        await api.SocialAsync(inside, ApiRoutes.PartyAnswer, Yes(party));
        await api.SocialAsync(mid, ApiRoutes.PartyInvite, outside.Account);
        await api.RefusedAsync(HttpStatusCode.Conflict, ApiErrorCodes.Blocked, outside, ApiRoutes.PartyAnswer, Yes(party));
        Assert.Equal(2, (await api.SocialAsync(mid)).party.members.Length);
        await api.SocialAsync(outside, ApiRoutes.PartyAnswer, No(party));
    }

    [Fact]
    public async Task Start_OnALostServer_IsRefused()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        await api.StartServerAsync("1");
        var people = await api.PartyAsync(2);
        api.Clock.Advance(121);
        foreach (var person in people)
        {
            await api.SocialAsync(person, ApiRoutes.PartyReady, Ready());
        }

        await api.RefusedAsync(HttpStatusCode.Conflict, ApiErrorCodes.ServerOffline, people[0], ApiRoutes.PartyStart, To("1"));
    }

    [Fact]
    public async Task Ready_WithoutAParty_IsRefused()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var ann = await api.PersonAsync();
        await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.NotAllowed, ann, ApiRoutes.PartyReady, Ready());
        await api.SocialAsync(ann, ApiRoutes.PartyReady, Ready(false));
        await api.SocialAsync(ann, ApiRoutes.PartyLeave);
        await api.RefusedAsync(HttpStatusCode.Forbidden, ApiErrorCodes.NotLeader, ann, ApiRoutes.PartyStart, To("1"));
    }

    /// <summary>A party outlives the end of a friendship and a block: whoever minds can leave.</summary>
    [Fact]
    public async Task Party_StaysWhenAFriendshipEnds()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var people = await api.PartyAsync(2);
        Assert.Equal(2, (await api.SocialAsync(people[0], ApiRoutes.SocialBlock, people[1].Account)).party.members.Length);
        await api.AssertSocialIsWholeAsync();
    }
}
