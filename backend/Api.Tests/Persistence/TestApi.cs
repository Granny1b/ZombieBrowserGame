using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Game.Api.Auth;
using Game.Api.Data;
using Game.Contracts.Accounts;
using Game.Contracts.Api;
using Game.Contracts.Characters;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Game.Contracts.Items;
using Game.Contracts.Social;
using Game.Contracts.Stash;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Game.Api.Tests.Persistence;

/// <summary>A logged-in player.</summary>
internal sealed record Player(string AccountId, string Name, string Access, string Refresh);

/// <summary>A logged-in player with a character.</summary>
internal sealed record Person(Player Player, string Character, string Name)
{
    public string Id => Player.AccountId;

    /// <summary>The body of the routes about one other account.</summary>
    public SocialAccountRequest Account => new() { accountId = Id };
}

/// <summary>The API with usable secrets and a clock the test moves, and short ways to call it.</summary>
internal sealed class TestApi : IAsyncDisposable
{
    // Made up, used only by these in-memory hosts.
    public const string JwtSecret = "unit-test-jwt-secret-0123456789abcdef";
    public const string ServiceToken = "unit-test-service-token-0123456789abcdef";

    private static int _names;
    private readonly string _connectionString;

    public TestApi(string connectionString, TestClock? clock = null, Dictionary<string, string?>? settings = null)
    {
        _connectionString = connectionString;
        Clock = clock ?? new TestClock();
        var all = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = connectionString,
            ["Database:MigrateOnStartup"] = connectionString == ContentTestClient.NoDatabase ? "false" : "true",
            ["Auth:ContentAdminToken"] = ContentTestClient.AdminToken,
            ["Auth:JwtSecret"] = JwtSecret,
            ["Auth:GameServerServiceToken"] = ServiceToken,
            ["Auth:OpsToken"] = Ops.OpsAccessTests.OpsKey,
            ["RateLimits:RegisterPerHour"] = "100000",
            ["RateLimits:InvitePerHour"] = "100000",
            ["RateLimits:LoginPerMinute"] = "100000",
            ["RateLimits:LoginPerNameAndAddressPerQuarter"] = "100000",
            ["RateLimits:LoginPerNamePerQuarter"] = "100000",
            ["RateLimits:RefreshPerMinute"] = "100000",
            ["RateLimits:PlayerPerMinute"] = "100000",
            ["RateLimits:FriendRequestPerMinute"] = "100000",
        };
        foreach (var (key, value) in settings ?? [])
        {
            all[key] = value;
        }

        Factory = new ApiFactory(all, Clock);
        Http = Factory.CreateClient();
    }

    public ApiFactory Factory { get; }

    public HttpClient Http { get; }

    public TestClock Clock { get; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<TestApi> CreateAsync(PostgresFixture postgres, Dictionary<string, string?>? settings = null) =>
        new(await postgres.CreateDatabaseAsync(Ct), settings: settings);

    /// <summary>Another API process on the same database and clock.</summary>
    public TestApi Another(Dictionary<string, string?>? settings = null) => new(_connectionString, Clock, settings);

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        await Factory.DisposeAsync();
    }

    // ------------------------------------------------------------------ plain calls

    public async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string route, object? body = null, string? token = null, (string Name, string Value)? header = null)
    {
        using var message = new HttpRequestMessage(method, route);
        if (body is not null)
        {
            message.Content = new StringContent(
                body as string ?? JsonSerializer.Serialize(body, body.GetType(), HealthJson.ContractJson), Encoding.UTF8, "application/json");
        }

        if (token is not null)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (header is { } extra)
        {
            message.Headers.TryAddWithoutValidation(extra.Name, extra.Value);
        }

        return await Http.SendAsync(message, Ct);
    }

    /// <summary>A call that must work.</summary>
    public async Task<T> OkAsync<T>(HttpMethod method, string route, object? body, string? token)
    {
        using var response = await SendAsync(method, route, body, token);
        Assert.True(response.IsSuccessStatusCode, $"{method} {route}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        return await response.ReadAsync<T>(Ct);
    }

    /// <summary>A call that must be refused with this code.</summary>
    public async Task RefusedAsync(HttpStatusCode status, string code, HttpMethod method, string route, object? body, string? token)
    {
        using var response = await SendAsync(method, route, body, token);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(status == response.StatusCode, $"{method} {route}: {(int)response.StatusCode} {text}");
        Assert.Equal(code, (await response.ReadAsync<ApiErrorResponse>(Ct)).code);
    }

    // ------------------------------------------------------------------ players

    public static string NewName() => "P" + Interlocked.Increment(ref _names).ToString(CultureInfo.InvariantCulture).PadLeft(5, '0');

    public async Task<Player> RegisterAsync(string? name = null, string password = "correct horse")
    {
        var answer = await OkAsync<AuthResponse>(
            HttpMethod.Post, ApiRoutes.Accounts, new CredentialsRequest { name = name ?? NewName(), password = password }, null);
        return new Player(answer.accountId, answer.name, answer.accessToken, answer.refreshToken);
    }

    public async Task<string> CreateCharacterAsync(Player player, string? name = null) =>
        (await OkAsync<CharacterListResponse>(
            HttpMethod.Post, ApiRoutes.Characters, new CreateCharacterRequest { name = name ?? NewName() }, player.Access)).selectedCharacterId;

    public Task<CharacterListResponse> CharactersAsync(Player player) =>
        OkAsync<CharacterListResponse>(HttpMethod.Get, ApiRoutes.Characters, null, player.Access);

    public async Task<ItemDto[]> ItemsAsync(Player player, string character) =>
        (await OkAsync<CharacterDetailsResponse>(
            HttpMethod.Get, ApiRoutes.WithId(ApiRoutes.Character, character), null, player.Access)).items;

    public async Task<ItemDto[]> StashAsync(Player player) =>
        (await OkAsync<StashResponse>(HttpMethod.Get, ApiRoutes.Stash, null, player.Access)).items;

    public async Task<string> TicketAsync(Player player, string character, string server = "1") =>
        (await OkAsync<JoinTicketResponse>(HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.CharacterJoin, character),
            new JoinTicketRequest { serverId = server }, player.Access)).ticket;

    // ------------------------------------------------------------------ friends and party

    /// <summary>Somebody with a character, under a name that shares nothing with the account's.</summary>
    public async Task<Person> PersonAsync(string? characterName = null)
    {
        var player = await RegisterAsync("login_" + NewName());
        var name = characterName ?? "hero_" + NewName();
        return new Person(player, await CreateCharacterAsync(player, name), name);
    }

    /// <summary>So many people, all friends of the first.</summary>
    public async Task<Person[]> FriendsAsync(int count)
    {
        var people = new Person[count];
        for (var i = 0; i < count; i++)
        {
            people[i] = await PersonAsync();
            if (i > 0)
            {
                await BefriendAsync(people[0], people[i]);
            }
        }

        return people;
    }

    public async Task BefriendAsync(Person one, Person two)
    {
        await SocialAsync(one, ApiRoutes.SocialFriendRequest, new SocialNameRequest { characterName = two.Name });
        await SocialAsync(two, ApiRoutes.SocialFriendRequest, new SocialNameRequest { characterName = one.Name });
    }

    /// <summary>So many people in one party, in the order in which they joined; the first leads.</summary>
    public async Task<Person[]> PartyAsync(int count)
    {
        var people = await FriendsAsync(count);
        foreach (var other in people.Skip(1))
        {
            var party = (await SocialAsync(people[0], ApiRoutes.PartyInvite, other.Account)).party;
            Clock.Advance(1);
            await SocialAsync(other, ApiRoutes.PartyAnswer, new PartyAnswerRequest { partyId = party.id, accept = true });
        }

        return people;
    }

    public Task<SocialResponse> SocialAsync(Person person) =>
        OkAsync<SocialResponse>(HttpMethod.Get, ApiRoutes.Social, null, person.Player.Access);

    public Task<SocialResponse> SocialAsync(Person person, string route, object? body = null) =>
        OkAsync<SocialResponse>(HttpMethod.Post, route, body, person.Player.Access);

    public Task RefusedAsync(HttpStatusCode status, string code, Person person, string route, object? body = null) =>
        RefusedAsync(status, code, HttpMethod.Post, route, body, person.Player.Access);

    /// <summary>
    /// What must hold whenever nothing is going on (ADR 019): every party has members, a leader among them, and not too many;
    /// only members have invited; a friendship is there from both sides and nothing else is between friends.
    /// </summary>
    public async Task AssertSocialIsWholeAsync()
    {
        var (parties, members, invites, relations) = await DbAsync(async db => (
            await db.Parties.AsNoTracking().ToListAsync(Ct), await db.PartyMembers.AsNoTracking().ToListAsync(Ct),
            await db.PartyInvites.AsNoTracking().ToListAsync(Ct), await db.AccountRelations.AsNoTracking().ToListAsync(Ct)));
        Assert.All(parties, p =>
        {
            var own = members.Where(m => m.PartyId == p.Id).Select(m => m.AccountId).ToList();
            Assert.InRange(own.Count, 1, 4);
            Assert.Contains(p.LeaderAccountId, own);
        });
        Assert.All(invites, i => Assert.Contains(members, m => m.AccountId == i.InvitedBy && m.PartyId == i.PartyId));
        var kinds = relations.ToDictionary(r => (r.AccountId, r.OtherAccountId), r => r.Kind);
        Assert.All(kinds, r =>
        {
            var back = kinds.GetValueOrDefault((r.Key.OtherAccountId, r.Key.AccountId));
            Assert.True(r.Value switch { "friend" => back == "friend", "requested" => back is null, _ => back is null or "blocked" },
                $"{r.Value} one way, {back ?? "nothing"} the other");
        });
    }

    // ------------------------------------------------------------------ game servers

    public async Task<TestServer> StartServerAsync(string server = "1", string map = "alder_vale") =>
        new(this, server, (await OkAsync<StartRunResponse>(HttpMethod.Post, ApiRoutes.GameServerRuns,
            new StartRunRequest { serverId = server, mapId = map, build = "test" }, ServiceToken)).runId);

    /// <summary>A player with a character that stands in the world of a new server.</summary>
    public async Task<(TestServer Server, Player Player, string Character)> PlayingAsync(string server = "1")
    {
        var running = await StartServerAsync(server);
        var player = await RegisterAsync();
        var character = await CreateCharacterAsync(player);
        await running.JoinAsync(player, character);
        return (running, player, character);
    }

    /// <summary>A good ticket without asking: an account normally has one at a time, and none while it is in the world.</summary>
    public async Task<string> PlantTicketAsync(Player player, string character, string server)
    {
        var ticket = PlayerTokens.NewSecret(Guid.NewGuid());
        await DbAsync(async db =>
        {
            db.JoinTickets.Add(new JoinTicket
            {
                Hash = PlayerTokens.HashOf(ticket), AccountId = Guid.Parse(player.AccountId), CharacterId = Guid.Parse(character),
                ServerId = server, ExpiresAt = Clock.GetUtcNow().AddMinutes(1),
            });
            return await db.SaveChangesAsync(Ct);
        });
        return ticket;
    }

    // ------------------------------------------------------------------ database

    public async Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    /// <summary>Everything that counts, as text: equal before and after means that nothing happened.</summary>
    public Task<string> SnapshotAsync() => DbAsync(async db => string.Join('\n', await db.Database.SqlQuery<string>(
        $"""
         SELECT 'item ' || t::text AS "Value" FROM item_instances t
         UNION ALL SELECT 'audit ' || t::text FROM item_audit t
         UNION ALL SELECT 'character ' || t::text FROM characters t
         UNION ALL SELECT 'session ' || t::text FROM world_sessions t
         UNION ALL SELECT 'run ' || id || ' ' || last_journal_seq || ' ' || coalesce(end_reason, '') FROM game_server_runs
         ORDER BY 1
         """).ToListAsync(Ct)));

    /// <summary>
    /// The audit tells the whole story (ADR 010 V2): for each item the rows follow on one another without a gap, and the last
    /// one says exactly what is stored.
    /// </summary>
    public async Task AssertAuditTellsAllAsync()
    {
        var (items, audit) = await DbAsync(async db =>
            (await db.ItemInstances.AsNoTracking().ToListAsync(Ct), await db.ItemAudit.AsNoTracking().OrderBy(a => a.Id).ToListAsync(Ct)));
        var stories = audit.GroupBy(a => a.ItemId).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var (id, rows) in stories)
        {
            Assert.True(rows[0].First, $"{id}: the first row is not marked");
            Assert.True(rows[0].FromOwner is ItemOwners.None or ItemOwners.World, $"{id} comes from {rows[0].FromOwner}");
            Assert.All(rows.Skip(1), r => Assert.False(r.First));
            foreach (var (one, next) in rows.Zip(rows.Skip(1)))
            {
                Assert.Equal(
                    (one.DefinitionId, one.ToOwner, one.ToId, one.QuantityAfter, one.DurabilityAfter, one.LoadedAmmoAfter, one.LoadedRoundsAfter, one.AttachmentsAfter),
                    (next.DefinitionId, next.FromOwner, next.FromId, next.QuantityBefore, next.DurabilityBefore, next.LoadedAmmoBefore, next.LoadedRoundsBefore, next.AttachmentsBefore));
            }
        }

        foreach (var item in items)
        {
            var last = stories[item.Id][^1];
            Assert.Equal(
                (item.DefinitionId, item.CharacterId is not null ? ItemOwners.Character : item.StashAccountId is not null ? ItemOwners.Stash : ItemOwners.World,
                    item.CharacterId ?? item.StashAccountId ?? item.WorldRunId, item.Quantity, item.Durability, item.LoadedAmmoId, item.LoadedRounds, item.Attachments),
                (last.DefinitionId, last.ToOwner, last.ToId, last.QuantityAfter, last.DurabilityAfter, last.LoadedAmmoAfter, last.LoadedRoundsAfter, last.AttachmentsAfter));
        }

        var living = items.Select(i => i.Id).ToHashSet();
        Assert.Equal(living, stories.Where(s => s.Value[^1].ToOwner != ItemOwners.None).Select(s => s.Key).ToHashSet());
    }
}

/// <summary>One run of a game server, as far as the API can tell.</summary>
internal sealed class TestServer(TestApi api, string serverId, string runId)
{
    public string ServerId { get; } = serverId;

    public string RunId { get; } = runId;

    /// <summary>The last entry that was stored.</summary>
    public long Seq { get; private set; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async Task<RedeemTicketResponse> JoinAsync(Player player, string character)
    {
        var ticket = await api.TicketAsync(player, character, ServerId);
        using var response = await RedeemAsync(ticket);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return await response.ReadAsync<RedeemTicketResponse>(Ct);
    }

    public Task<HttpResponseMessage> RedeemAsync(string ticket, string? requestId = null, long? journalSeq = null) =>
        api.SendAsync(HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.GameServerJoins, RunId),
            new RedeemTicketRequest { ticket = ticket, requestId = requestId ?? Journal.NewId(), journalSeq = journalSeq ?? Seq },
            TestApi.ServiceToken);

    /// <summary>The next entries; they must be accepted.</summary>
    public async Task<JournalResponse> StoreAsync(params JournalEntryDto[] entries)
    {
        var (status, answer) = await SendAsync(Seq + 1, entries);
        Assert.True(status == HttpStatusCode.OK, $"{status} {answer.code}: {answer.error}");
        Assert.Equal(Seq + entries.Length, answer.lastSeq);
        Seq = answer.lastSeq;
        return answer;
    }

    /// <summary>The next entries; they must be refused as wrong, and nothing may have changed.</summary>
    public async Task<string> RefusedAsync(params JournalEntryDto[] entries)
    {
        var before = await api.SnapshotAsync();
        var (status, answer) = await SendAsync(Seq + 1, entries);
        Assert.Equal((HttpStatusCode.Conflict, ApiErrorCodes.JournalInvalid, Seq), (status, answer.code, answer.lastSeq));
        Assert.Equal(before, await api.SnapshotAsync());
        return answer.error;
    }

    public async Task<(HttpStatusCode Status, JournalResponse Answer)> SendAsync(long firstSeq, params JournalEntryDto[] entries)
    {
        using var response = await api.SendAsync(HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.GameServerJournal, RunId),
            new JournalRequest { firstSeq = firstSeq, entries = entries }, TestApi.ServiceToken);
        return (response.StatusCode, await response.ReadAsync<JournalResponse>(Ct));
    }
}
