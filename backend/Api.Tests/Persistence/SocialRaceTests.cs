using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Game.Contracts.Social;
using Microsoft.EntityFrameworkCore;

namespace Game.Api.Tests.Persistence;

/// <summary>
/// Friends and parties when several players do something at the same moment (ADR 019). As in <see cref="ConcurrencyTests"/>:
/// each race is tried many times, and an unexpected error (a 500) fails the test by itself.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class SocialRaceTests(PostgresFixture postgres)
{
    private const int Tries = 15;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> CallAsync(TestApi api, Person person, string route, object? body = null)
    {
        using var response = await api.SendAsync(HttpMethod.Post, route, body, person.Player.Access);
        return response.IsSuccessStatusCode ? "ok" : (await response.ReadAsync<ApiErrorResponse>(Ct)).code;
    }

    private static SocialNameRequest Named(Person person) => new() { characterName = person.Name };

    private static PartyAnswerRequest Yes(string party) => new() { partyId = party, accept = true };

    private static PartyReadyRequest Ready(bool ready = true) => new() { ready = ready };

    private static PartyStartRequest To(string server) => new() { serverId = server };

    [Fact]
    public async Task Requests_ThatCross_MakeAFriendship()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        for (var i = 0; i < Tries; i++)
        {
            var (ann, bob) = (await api.PersonAsync(), await api.PersonAsync());
            var codes = await Task.WhenAll(
                CallAsync(api, ann, ApiRoutes.SocialFriendRequest, Named(bob)), CallAsync(api, bob, ApiRoutes.SocialFriendRequest, Named(ann)),
                CallAsync(api, ann, ApiRoutes.SocialFriendRequest, Named(bob)), CallAsync(api, bob, ApiRoutes.SocialFriendRequest, Named(ann)));
            Assert.All(codes, c => Assert.Equal("ok", c));
            Assert.Single((await api.SocialAsync(ann)).friends);
            Assert.Single((await api.SocialAsync(bob)).friends);
        }

        await api.AssertSocialIsWholeAsync();
    }

    /// <summary>Whichever comes first, the block stays and nothing is left beside it.</summary>
    [Fact]
    public async Task Block_AgainstARequestAnInviteAndAnAnswer_Wins()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        for (var i = 0; i < Tries; i++)
        {
            var (ann, bob) = (await api.PersonAsync(), await api.PersonAsync());
            await api.SocialAsync(bob, ApiRoutes.SocialFriendRequest, Named(ann));
            if (i % 2 == 0)
            {
                await api.SocialAsync(ann, ApiRoutes.SocialFriendRequest, Named(bob));
            }

            var codes = await Task.WhenAll(
                CallAsync(api, bob, ApiRoutes.SocialBlock, ann.Account), CallAsync(api, ann, ApiRoutes.SocialFriendRequest, Named(bob)),
                CallAsync(api, ann, ApiRoutes.PartyInvite, bob.Account),
                CallAsync(api, ann, ApiRoutes.SocialFriendAnswer, new SocialAccountRequest { accountId = bob.Id, accept = true }));
            Assert.Equal("ok", codes[0]);
            var bobs = await api.SocialAsync(bob);
            Assert.Equal((1, 0, 0, 0), (bobs.blocked.Length, bobs.friends.Length, bobs.requests.Length, bobs.invites.Length));
        }

        await api.AssertSocialIsWholeAsync();
    }

    /// <summary>Two tabs of one player who has no party yet.</summary>
    [Fact]
    public async Task FirstInvites_AtOnce_MakeOneParty()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        for (var i = 0; i < Tries; i++)
        {
            var people = await api.FriendsAsync(4);
            var codes = await Task.WhenAll(people.Skip(1).Concat(people.Skip(1)).Select(p => CallAsync(api, people[0], ApiRoutes.PartyInvite, p.Account)));
            Assert.All(codes, c => Assert.Equal("ok", c));
            Assert.Equal(i + 1, await api.DbAsync(db => db.Parties.CountAsync(Ct)));
            Assert.Single((await api.SocialAsync(people[3])).invites);
        }

        await api.AssertSocialIsWholeAsync();
    }

    /// <summary>Both invite each other, and both say yes: they change places or meet, but nobody is lost or in two parties.</summary>
    [Fact]
    public async Task Invites_ThatCross_AndBothAccepted()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        for (var i = 0; i < Tries; i++)
        {
            var people = await api.FriendsAsync(2);
            var (ann, bob) = (people[0], people[1]);
            Assert.All(await Task.WhenAll(CallAsync(api, ann, ApiRoutes.PartyInvite, bob.Account), CallAsync(api, bob, ApiRoutes.PartyInvite, ann.Account)),
                c => Assert.Equal("ok", c));
            var (toAnn, toBob) = ((await api.SocialAsync(ann)).invites.Single().partyId, (await api.SocialAsync(bob)).invites.Single().partyId);

            var codes = await Task.WhenAll(CallAsync(api, ann, ApiRoutes.PartyAnswer, Yes(toAnn)), CallAsync(api, bob, ApiRoutes.PartyAnswer, Yes(toBob)));

            // The first one moves over, its own party ends, and the second one's invitation with it.
            Assert.Equal([ApiErrorCodes.NotAllowed, "ok"], codes.Order(StringComparer.Ordinal));
            Assert.Equal(2, (await api.SocialAsync(ann)).party.members.Length);
        }

        await api.AssertSocialIsWholeAsync();
    }

    [Fact]
    public async Task LastPlace_TakenByManyAtOnce_GoesToOne()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        for (var i = 0; i < Tries; i++)
        {
            var people = await api.FriendsAsync(7);
            var party = "";
            foreach (var other in people.Skip(1))
            {
                party = (await api.SocialAsync(people[0], ApiRoutes.PartyInvite, other.Account)).party.id;
            }

            var codes = await Task.WhenAll(people.Skip(1).Select(p => CallAsync(api, p, ApiRoutes.PartyAnswer, Yes(party))));

            Assert.Equal((3, 3), (codes.Count(c => c == "ok"), codes.Count(c => c == ApiErrorCodes.PartyFull)));
        }

        await api.AssertSocialIsWholeAsync();
    }

    /// <summary>One invitation each from two parties, both accepted at once from two tabs: the player is in one of them.</summary>
    [Fact]
    public async Task TwoParties_AcceptedAtOnce_OneKeepsThePlayer()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        for (var i = 0; i < Tries; i++)
        {
            var people = await api.FriendsAsync(3);
            var parties = new List<string>();
            foreach (var leader in people.Skip(1))
            {
                parties.Add((await api.SocialAsync(leader, ApiRoutes.PartyInvite, people[0].Account)).party.id);
            }

            Assert.All(await Task.WhenAll(parties.Select(p => CallAsync(api, people[0], ApiRoutes.PartyAnswer, Yes(p)))), c => Assert.Equal("ok", c));
            Assert.Contains((await api.SocialAsync(people[0])).party.id, parties);
        }

        await api.AssertSocialIsWholeAsync();
    }

    /// <summary>One player says yes to many at the same moment: each answer is an answer, and the last one counts.</summary>
    [Fact]
    public async Task ManyParties_AcceptedAtOnce_NoneFails()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var people = await api.FriendsAsync(11);
        var parties = new List<string>();
        foreach (var leader in people.Skip(1))
        {
            parties.Add((await api.SocialAsync(leader, ApiRoutes.PartyInvite, people[0].Account)).party.id);
        }

        var codes = await Task.WhenAll(parties.Select(p => CallAsync(api, people[0], ApiRoutes.PartyAnswer, Yes(p))));
        Assert.All(codes, c => Assert.Equal("ok", c));
        Assert.Contains((await api.SocialAsync(people[0])).party.id, parties);
        await api.AssertSocialIsWholeAsync();
    }

    [Fact]
    public async Task Start_PressedManyTimesAtOnce_IsOneStart()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        await api.StartServerAsync("1");
        var people = await api.PartyAsync(3);
        for (var i = 0; i < Tries; i++)
        {
            await Task.WhenAll(people.Select(p => api.SocialAsync(p, ApiRoutes.PartyReady, Ready())));
            var codes = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => CallAsync(api, people[0], ApiRoutes.PartyStart, To("1"))));
            Assert.Equal((1, 3), (codes.Count(c => c == "ok"), codes.Count(c => c == ApiErrorCodes.NotReady)));
            Assert.Equal(i + 1, (await api.SocialAsync(people[2])).party.startNo);
            Assert.True((await api.SocialAsync(people[2])).party.called);
        }
    }

    /// <summary>Somebody goes in alone while the leader starts: no call is left over that pulls them back in afterwards.</summary>
    [Fact]
    public async Task Start_AgainstAJoin_LeavesNoCall()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var server = await api.StartServerAsync("1");
        var people = await api.PartyAsync(2);
        var bob = people[1];
        await api.SocialAsync(bob, ApiRoutes.PartyReady, Ready());
        await api.DbAsync(db => db.Database.ExecuteSqlRawAsync(
            """
            CREATE FUNCTION slow() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN PERFORM pg_sleep(1.5); RETURN NEW; END $$;
            CREATE TRIGGER slow BEFORE UPDATE ON parties FOR EACH ROW EXECUTE FUNCTION slow();
            """, Ct));
        var start = api.SocialAsync(people[0], ApiRoutes.PartyStart, To("1"));
        await Task.Delay(500, Ct);
        await server.JoinAsync(bob.Player, bob.Character);
        Assert.True((await start).party.called);
        await server.StoreAsync(Journal.Left(bob.Character));
        Assert.False((await api.SocialAsync(bob)).party.called);
    }

    /// <summary>The order of the locks rules a deadlock out. Should one happen all the same, the player does not notice.</summary>
    [Fact]
    public async Task Deadlock_IsTriedAgain()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var people = await api.FriendsAsync(2);
        await api.DbAsync(db => db.Database.ExecuteSqlRawAsync(
            """
            CREATE SEQUENCE once;
            CREATE FUNCTION pretend() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN
              IF nextval('once') = 1 THEN RAISE EXCEPTION 'pretend' USING ERRCODE = '40P01'; END IF; RETURN NEW; END $$;
            CREATE TRIGGER pretend BEFORE INSERT ON party_invites FOR EACH ROW EXECUTE FUNCTION pretend();
            """, Ct));
        Assert.Single((await api.SocialAsync(people[0], ApiRoutes.PartyInvite, people[1].Account)).party.members);
        Assert.Single((await api.SocialAsync(people[1])).invites);
    }

    /// <summary>Somebody leaves or is no longer ready while the leader starts: the party starts without them, or not at all.</summary>
    [Fact]
    public async Task Start_AgainstLeavingAndUnready_IsOneOrTheOther()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        await api.StartServerAsync("1");
        for (var i = 0; i < Tries; i++)
        {
            var people = await api.PartyAsync(3);
            await Task.WhenAll(people.Select(p => api.SocialAsync(p, ApiRoutes.PartyReady, Ready())));
            var codes = await Task.WhenAll(
                CallAsync(api, people[0], ApiRoutes.PartyStart, To("1")), CallAsync(api, people[1], ApiRoutes.PartyLeave),
                CallAsync(api, people[2], ApiRoutes.PartyReady, Ready(false)));
            Assert.True(codes[0] is "ok" or ApiErrorCodes.NotReady, codes[0]);
            var party = (await api.SocialAsync(people[0])).party;
            Assert.Equal((codes[0] == "ok" ? 1 : 0, 2), (party.startNo, party.members.Length));
            Assert.False(party.members[1].ready);
            Assert.Equal(codes[0] == "ok", party.called);
            Assert.False((await api.SocialAsync(people[1])).party.called); // has left
            Assert.False((await api.SocialAsync(people[2])).party.called); // has said no, before or after the start
        }

        await api.AssertSocialIsWholeAsync();
    }

    [Fact]
    public async Task Everybody_LeavesAtOnce_NothingIsLeft()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        for (var i = 0; i < Tries; i++)
        {
            var people = await api.PartyAsync(4);
            var codes = await Task.WhenAll(people.Select(p => CallAsync(api, p, ApiRoutes.PartyLeave))
                .Append(CallAsync(api, people[0], ApiRoutes.PartyKick, people[2].Account))
                .Append(CallAsync(api, people[0], ApiRoutes.PartyLeader, people[3].Account)));
            Assert.All(codes[..4], c => Assert.Equal("ok", c));
            Assert.Equal(0, await api.DbAsync(db => db.Parties.CountAsync(Ct)));
        }
    }

    /// <summary>A role that is given while a ban is on its way: an admin is never banned afterwards.</summary>
    [Fact]
    public async Task Ban_AgainstTheRoleCommand_OneWaitsForTheOther()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var server = await api.StartServerAsync();
        var admin = await api.PersonAsync();
        await Auth.AccountCommands.RunAsync(api.Factory.Services, ["role", admin.Player.Name, "admin"], TextWriter.Null);
        await server.JoinAsync(admin.Player, admin.Character);
        for (var i = 0; i < Tries; i++)
        {
            var target = await api.PersonAsync();
            var id = Guid.Parse(target.Id);
            var banning = api.SendAsync(HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.GameServerModeration, server.RunId),
                new ModerationRequest { actorAccountId = admin.Id, targetAccountId = target.Id, action = "ban", minutes = 5, reason = "" }, TestApi.ServiceToken);
            var promoting = Auth.AccountCommands.RunAsync(api.Factory.Services, ["role", target.Player.Name, "admin"], TextWriter.Null);
            using var answer = await banning;
            Assert.Equal(0, await promoting);

            // Both are in the log in the order in which they happened; a ban after the promotion would be wrong.
            var log = await api.DbAsync(db => db.ModerationLog.Where(l => l.TargetAccountId == id).OrderBy(l => l.Id).Select(l => l.Action).ToListAsync(Ct));
            Assert.Equal(answer.IsSuccessStatusCode ? ["ban", "role_admin"] : ["role_admin"], log);
            Assert.Equal(answer.IsSuccessStatusCode, await api.DbAsync(db => db.Accounts.AnyAsync(a => a.Id == id && a.BannedUntil != null, Ct)));
        }
    }

    /// <summary>Everything at once for a while, with players joining a server in between: no error, and everything fits afterwards.</summary>
    [Fact]
    public async Task Everything_AtRandom_StaysWhole()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var server = await api.StartServerAsync("1");
        var people = new List<Person>();
        for (var i = 0; i < 8; i++)
        {
            people.Add(await api.PersonAsync());
        }

        for (var round = 0; round < 4; round++)
        {
            await Task.WhenAll(people.SelectMany((p, n) => new[] { PlayAsync(p, n + (round * 100)), PlayAsync(p, n + (round * 100) + 50) }));
            await api.AssertSocialIsWholeAsync();
        }

        async Task PlayAsync(Person me, int seed)
        {
            var random = new Random(seed);
            for (var i = 0; i < 40; i++)
            {
                var other = people[random.Next(people.Count)];
                switch (random.Next(13))
                {
                    case 0 or 1 or 2:
                        await CallAsync(api, me, ApiRoutes.SocialFriendRequest, Named(other));
                        break;
                    case 3:
                        await CallAsync(api, me, random.Next(3) == 0 ? ApiRoutes.SocialBlock : ApiRoutes.SocialUnblock, other.Account);
                        break;
                    case 4:
                        await CallAsync(api, me, ApiRoutes.SocialFriendRemove, other.Account);
                        break;
                    case 5 or 6:
                        await CallAsync(api, me, ApiRoutes.PartyInvite, other.Account);
                        break;
                    case 7 or 8:
                        foreach (var invite in (await api.SocialAsync(me)).invites)
                        {
                            await CallAsync(api, me, ApiRoutes.PartyAnswer, Yes(invite.partyId));
                        }

                        break;
                    case 9:
                        await CallAsync(api, me, random.Next(2) == 0 ? ApiRoutes.PartyKick : ApiRoutes.PartyLeader, other.Account);
                        break;
                    case 10:
                        await CallAsync(api, me, ApiRoutes.PartyLeave);
                        break;
                    case 11:
                        await CallAsync(api, me, ApiRoutes.PartyReady, Ready());
                        await CallAsync(api, me, ApiRoutes.PartyStart, To("1"));
                        break;
                    default:
                        // What locks the account the strong way.
                        using (await server.RedeemAsync(await api.PlantTicketAsync(me.Player, me.Character, "1")))
                        {
                        }

                        break;
                }
            }
        }
    }
}
