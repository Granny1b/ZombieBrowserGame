#if GAME_RULES
using System.Net;
using Game.Api.GameServers;
using Game.Contracts.Api;
using Game.Contracts.Characters;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Game.Contracts.Items;
using Game.Inventory;
using Game.Inventory.Server;
using Game.Persistence;
using Microsoft.EntityFrameworkCore;
using GameItem = Game.Inventory.ItemInstance;

namespace Game.Api.Tests.Persistence;

/// <summary>
/// The game server's own saving code (<see cref="SaveLink"/>, <see cref="SaveSessions"/>, compiled from client/) against the real
/// API: players join, drop out, come back, take their character over from another window, die and loot, while requests and
/// answers get lost and the server crashes (ADR 011 V1, V2). No batch may be refused, and the API must hold what the game holds.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class SaveLinkTests(PostgresFixture postgres)
{
    [Fact]
    public async Task RandomJoinsAndPlay_AreStoredExactly()
    {
        var done = new Dictionary<string, int>();
        for (var seed = 1; seed <= 10; seed++)
        {
            await using var api = await TestApi.CreateAsync(postgres);
            await SavingGame.PlayAsync(new RealSaves(api), seed, done);
            await api.AssertAuditTellsAllAsync();
            Assert.Equal(0, await api.DbAsync(db => db.JournalRefusals.CountAsync(TestContext.Current.CancellationToken)));
        }

        SavingGame.AssertEverythingHappened(done);
    }
}

/// <summary>The same on the journal rules alone, and the timing rules, without API and database.</summary>
public sealed partial class SaveLinkWithoutDatabaseTests
{
    [Fact]
    public async Task RandomJoinsAndPlay_AreAcceptedByTheJournalRules()
    {
        var done = new Dictionary<string, int>();
        for (var seed = 1; seed <= 25; seed++)
        {
            await SavingGame.PlayAsync(new MemorySaves(), seed, done);
        }

        SavingGame.AssertEverythingHappened(done);
    }

    [Fact]
    public void AnOperationIsNeverSplit_AndABatchIsNotTooLong()
    {
        var api = new HandApi();
        var link = api.Started();
        SpawnThrees(link, 700);
        link.Hurry(); // the server stops: as much as the API takes
        link.Tick(10);
        var first = Assert.Single(api.Batches);
        Assert.Equal((1L, 1998), (first.Request.firstSeq, first.Request.entries.Length));
        link.Tick(11);
        Assert.Single(api.Batches); // one at a time
        HandApi.Store(first);
        link.Tick(13);
        Assert.Equal((1999L, 102), (api.Batches[1].Request.firstSeq, api.Batches[1].Request.entries.Length));
    }

    [Fact]
    public void WhilePeoplePlay_WhatWaited_GoesInSmallBatches_OneRightAfterTheOther()
    {
        var api = new HandApi();
        var link = api.Started();
        SpawnThrees(link, 1);
        link.Tick(2);
        api.Batches[0].Answer(new ApiAnswer<JournalResponse>(503, null!)); // the API goes away
        SpawnThrees(link, 199);

        link.Tick(4);
        Assert.Equal(3, api.Batches[1].Request.entries.Length); // the same again, although much more waits
        HandApi.Store(api.Batches[1]);
        foreach (var (firstSeq, length) in new[] { (4L, 249), (253L, 249), (502L, 99) })
        {
            link.Tick(4); // no time passes: nothing waits for its second
            Assert.Equal((firstSeq, length), (api.Batches[^1].Request.firstSeq, api.Batches[^1].Request.entries.Length));
            HandApi.Store(api.Batches[^1]);
        }

        Assert.True(link.IsStored);
        SpawnThrees(link, 1);
        link.Tick(4.5);
        Assert.Equal(5, api.Batches.Count); // caught up: a second of play in one batch again
        link.Tick(5.6);
        Assert.Equal(6, api.Batches.Count);
    }

    [Fact]
    public void AnOperationLongerThanASmallBatch_GoesAlone_AndWhole()
    {
        var api = new HandApi();
        var link = api.Started();
        SpawnThrees(link, 1);
        link.World.Spawn(link.World.Ground.Id, [.. Enumerable.Repeat(new ItemSpec(0, 1), SaveLink.BatchEntries + 50)]);
        SpawnThrees(link, 1);
        foreach (var length in new[] { 3, SaveLink.BatchEntries + 50, 3 })
        {
            link.Tick(10);
            Assert.Equal(length, api.Batches[^1].Request.entries.Length);
            HandApi.Store(api.Batches[^1]);
        }

        Assert.True(link.IsStored);
    }

    private static void SpawnThrees(SaveLink link, int times)
    {
        for (var i = 0; i < times; i++)
        {
            link.World.Spawn(link.World.Ground.Id, [new ItemSpec(0, 1), new ItemSpec(0, 1), new ItemSpec(0, 1)]);
        }
    }

    [Fact]
    public void ALostAnswer_SendsTheSameBatchAgain_AndGoesOnAfterIt()
    {
        var api = new HandApi();
        var link = api.Started();
        link.World.Spawn(link.World.Ground.Id, [new ItemSpec(0, 1)]);
        link.Tick(2);
        api.Batches[0].Answer(new ApiAnswer<JournalResponse>(0, null!));
        link.World.Spawn(link.World.Ground.Id, [new ItemSpec(0, 1)]);
        link.Tick(2.5);
        Assert.Single(api.Batches); // pause
        link.Tick(3.1);
        Assert.Single(api.Batches[1].Request.entries);
        Assert.Equal(1, api.Batches[1].Request.firstSeq);

        // The first one had arrived after all.
        api.Batches[1].Answer(new ApiAnswer<JournalResponse>(
            409, new JournalResponse { lastSeq = 1, code = ApiErrorCodes.JournalOrder }, ApiErrorCodes.JournalOrder));
        link.Tick(5);
        Assert.Equal(2, api.Batches[2].Request.firstSeq);
        Assert.Equal(SaveState.Ready, link.State);
    }

    [Fact]
    public void Silence_IsBroken_AndNoAnswer_StopsJoining()
    {
        var api = new HandApi();
        var link = api.Started();
        link.Tick(9);
        Assert.Empty(api.Batches);
        link.Tick(11);
        Assert.Empty(Assert.Single(api.Batches).Request.entries);
        Assert.Equal(1, api.Batches[0].Request.firstSeq);
        api.Batches[0].Answer(new ApiAnswer<JournalResponse>(503, null!));
        link.Tick(32);
        Assert.Equal(SaveState.Stalled, link.State);
        HandApi.Store(api.Batches[^1]);
        Assert.Equal(SaveState.Ready, link.State);
    }

    /// <summary>ADR 045 D6: a server that ends on purpose waits for this. "Ready" says it half a minute too late.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhenTheApiGoesAway_ItIsKnownWithinSeconds(bool answers)
    {
        var api = new HandApi();
        var link = api.Started();
        Assert.True(link.IsStoring);
        link.World.Spawn(link.World.Ground.Id, [new ItemSpec(0, 1)]);
        link.Tick(1.5);
        Assert.True(link.IsStoring);
        if (answers)
        {
            api.Batches[0].Answer(new ApiAnswer<JournalResponse>(503, null!));
            Assert.False(link.IsStoring);
        }

        link.Tick(4.5);
        Assert.False(link.IsStoring);
        Assert.Equal(SaveState.Ready, link.State);
        HandApi.Store(api.Batches[^1]);
        Assert.True(link.IsStoring);

        link.Tick(18); // nothing happened, and the sign of life got no answer
        Assert.False(link.IsStoring);
    }

    [Theory]
    [InlineData(409, ApiErrorCodes.JournalInvalid)]
    [InlineData(400, ApiErrorCodes.JournalInvalid)]
    [InlineData(409, ApiErrorCodes.RunEnded)]
    [InlineData(404, ApiErrorCodes.RunEnded)]
    public void ARefusedBatch_EndsTheRun_AndTellsWhoeverWaits(int status, string code)
    {
        var api = new HandApi();
        var link = api.Started();
        link.World.Spawn(link.World.Ground.Id, [new ItemSpec(0, 1)]);
        var told = "";
        link.Redeem("t", Guid.NewGuid(), a => told = a.Code);
        link.Tick(1);
        Assert.Empty(api.Redeems); // the journal first
        api.Batches[0].Answer(new ApiAnswer<JournalResponse>(status, new JournalResponse { code = code }, code));
        Assert.Equal((SaveState.Failed, ApiErrorCodes.RunEnded), (link.State, told));
        link.Tick(60);
        Assert.Single(api.Batches);
    }

    [Fact]
    public void AWaitingTicket_IsAskedAgainWithTheSameId_AndNobodyLeavesMeanwhile()
    {
        var api = new HandApi();
        var link = api.Started();
        var answers = 0;
        var id = Guid.NewGuid();
        link.Redeem("t", id, _ => answers++);
        link.Tick(1);
        api.Redeems[0].Answer(new ApiAnswer<RedeemTicketResponse>(0, null!));
        Assert.Throws<InvalidOperationException>(() => link.Left(Guid.NewGuid()));
        link.Tick(3);
        Assert.Equal([id.ToString(), id.ToString()], api.Redeems.Select(r => r.Request.requestId));
        Assert.Equal(0, answers);
        api.Redeems[1].Answer(new ApiAnswer<RedeemTicketResponse>(409, null!, ApiErrorCodes.TicketRefused));
        Assert.Equal(1, answers);
        Assert.False(link.IsRedeeming);
    }

    [Fact]
    public void BetweenTwoTickets_OthersMayLeave_AndWhoGaveUpIsNotAskedFor()
    {
        var api = new HandApi();
        var link = api.Started();
        link.Redeem("a", Guid.NewGuid(), _ => { });
        link.Redeem("gone", Guid.NewGuid(), _ => Assert.Fail("nobody asked"), () => false);
        link.Redeem("b", Guid.NewGuid(), _ => { });
        link.Tick(1);
        api.Redeems[0].Answer(new ApiAnswer<RedeemTicketResponse>(409, null!, ApiErrorCodes.TicketRefused));
        link.Left(Guid.NewGuid());
        link.Tick(2);
        Assert.Single(api.Redeems); // what just left has to be stored first
        Assert.Throws<InvalidOperationException>(() => link.Left(Guid.NewGuid()));
        HandApi.Store(Assert.Single(api.Batches));
        link.Tick(3);
        Assert.Equal(("b", 1L), (api.Redeems[1].Request.ticket, api.Redeems[1].Request.journalSeq));
    }

    [Fact]
    public void ACharacterSavedUnderOtherLimits_IsPutRight_InTheJournal()
    {
        var journal = new List<ItemChange>();
        var catalog = new ItemCatalog(
        [
            new ItemSettings { Id = "ammo.a", Category = ItemCategory.Ammo, MaxStack = 10 },
            new ItemSettings { Id = "ammo.b", Category = ItemCategory.Ammo, MaxStack = 10 },
            new ItemSettings { Id = "weapon.gun", Category = ItemCategory.Weapon, EquipSlots = EquipSlotFlags.Sidearm, MagazineSize = 5, AmmoIds = ["ammo.a"], MaxDurability = 50 },
            new ItemSettings { Id = "food.can", Category = ItemCategory.Food },
        ]);
        var world = new InventoryWorld(catalog, new CarrySettings(4, 0), new ListJournal(journal));
        var id = Guid.NewGuid();
        GameItem Item(int item, int quantity = 1, int durability = 0, int ammo = -1, int rounds = 0) =>
            new(Guid.NewGuid(), item, quantity, durability, ammo, rounds);
        var gun = Item(2, 1, 80, 0, 9);
        var wrongAmmo = Item(2, 1, 60, 1, 3);
        world.LoadCharacter(id,
        [
            new StoredItem(true, 0, gun), // no longer a long gun, too many rounds, better than new
            new StoredItem(false, 1, wrongAmmo),
            new StoredItem(false, 30, Item(0, 34)), // above the slots, and more than three stacks
            new StoredItem(true, 5, Item(3)),
        ]);
        Assert.Empty(journal);
        Assert.Equal(0, world.Sequence);

        var steps = world.Repair(id);
        Assert.Equal(steps.Sum(s => s.Changes.Count), journal.Count);
        Assert.Empty(world.FindProblems());
        Assert.True(world.TryFind(gun.Id, out _, out var now));
        Assert.Equal((5, 50), (now.LoadedRounds, now.Durability));
        Assert.True(world.TryFind(wrongAmmo.Id, out _, out now));
        Assert.Equal((0, 50), (now.LoadedRounds, now.Durability));
        int Units(int item) => world.Containers.Sum(c => Enumerable.Range(0, c.SlotCount).Where(s => !c[s].IsEmpty && c[s].Item == item).Sum(s => c[s].Quantity));
        Assert.Equal((34 + 4, 3), (Units(0), Units(1))); // and five in the gun: no round is gone
        Assert.Empty(world.Repair(id));

        Assert.True(world.UnloadCharacter(id));
        Assert.Empty(world.FindProblems());
        Assert.Null(world.FindCharacter(id));
    }

    /// <summary>ADR 023 S8: the needs go into a checkpoint only when they are known; numbers that are none still keep it out.</summary>
    [Fact]
    public void ACheckpoint_HasTheNeeds_OnlyWhenTheyAreKnown()
    {
        var api = new HandApi();
        var link = api.Started();
        var id = Guid.NewGuid();
        link.Checkpoint(id, 1, 2, 3, 4, 5000, new CharacterNeeds(400, 999, true));
        link.Checkpoint(id, 1, 2, 3, 4, 5000);
        link.Checkpoint(id, float.NaN, 2, 3, 4, 5000, CharacterNeeds.NewLife);
        link.Tick(2);

        var states = Assert.Single(api.Batches).Request.entries.Select(e => e.state).ToList();
        Assert.Equal(2, states.Count);
        Assert.Equal((true, 400, 999, true), (states[0].hasNeeds, states[0].food, states[0].water, states[0].bleeding));
        Assert.Equal((false, 0, 0, false), (states[1].hasNeeds, states[1].food, states[1].water, states[1].bleeding));
        Assert.Equal(1, link.SkippedStates);
    }

    [Fact]
    public void Needs_StayInTheirRange_AndANewLifeIsFull()
    {
        var wrong = new CharacterNeeds(-5, 1200, false);
        Assert.Equal((0, CharacterNeeds.Full), (wrong.Food, wrong.Water));
        Assert.Equal((1000, 1000, false), (CharacterNeeds.NewLife.Food, CharacterNeeds.NewLife.Water, CharacterNeeds.NewLife.Bleeding));
        Assert.Equal(GameServerRules.FullNeeds, CharacterNeeds.Full);
        Assert.False(new CharacterPlace(1, 2, 3, 4, 5000).HasNeeds);
        Assert.Null(new CharacterPlace(1, 2, 3, 4, 5000, null).NeedsOrNull);
        Assert.Equal(7, new CharacterPlace(1, 2, 3, 4, 5000, new CharacterNeeds(7, 8, true)).NeedsOrNull?.Food);
    }

    /// <summary>
    /// A character comes with the needs of its last checkpoint, and its session ends with those of its last body (ADR 023 S8).
    /// From an API that is older than the needs it has none, so the game gives it a new life's.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASession_TakesItsNeedsFromTheAnswer_AndSavesThoseOfItsLastBody(bool apiKnowsNeeds)
    {
        var api = new HandApi();
        var link = api.Started();
        var sessions = new SaveSessions(link, link.World);
        var character = Guid.NewGuid();
        var client = new JoinAttempt(1);
        CharacterSession? session = null;
        sessions.Join(client, "t", (s, _) => session = s);
        sessions.Tick(1);
        link.Tick(1);
        var state = new CharacterStateDto { x = 1, y = 2, z = 3, yaw = 4, healthCentiHp = 6000 };
        if (apiKnowsNeeds)
        {
            (state.hasNeeds, state.food, state.water, state.bleeding) = (true, 200, 300, true);
        }

        api.Redeems[0].Answer(new ApiAnswer<RedeemTicketResponse>(200, new RedeemTicketResponse
        {
            accountId = Guid.NewGuid().ToString(), characterId = character.ToString(), characterName = "x", hasState = true, state = state,
            items = [], stash = [], stashSlots = 10,
        }));

        Assert.NotNull(session);
        Assert.NotNull(session.Place);
        var place = session.Place.Value;
        Assert.Equal((6000, apiKnowsNeeds), (place.HealthCentiHp, place.HasNeeds));
        if (apiKnowsNeeds)
        {
            Assert.Equal((200, 300, true), (place.Needs.Food, place.Needs.Water, place.Needs.Bleeding));
        }

        sessions.Enter(session, new object());
        sessions.BodyGone(session, new CharacterPlace(5, 6, 7, 8, 4000, new CharacterNeeds(10, 20, false)));
        sessions.ClientGone(client);
        sessions.Tick(2);
        link.Tick(3);
        var entries = Assert.Single(api.Batches).Request.entries;
        Assert.Equal([JournalKinds.State, JournalKinds.Left], entries.Select(e => e.kind));
        Assert.Equal((5f, true, 10, 20, false), (entries[0].state.x, entries[0].state.hasNeeds, entries[0].state.food, entries[0].state.water, entries[0].state.bleeding));
    }

    private sealed class ListJournal(List<ItemChange> into) : IItemJournal
    {
        public void Append(IReadOnlyList<ItemChange> changes) => into.AddRange(changes);
    }

    [Fact]
    public void AKindOfEntry_IsKnownOnlyWhileTheLastAnswerListsIt()
    {
        var api = new HandApi { Kinds = ["mission"], ContentVersionSeen = -1 };
        var link = api.Started();
        Assert.True(link.KnowsKind("mission"));
        Assert.False(link.KnowsKind("weather"));
        Assert.Equal(7, api.ContentVersionSeen);

        link.Died(Guid.NewGuid(), itemsFell: false);
        link.Tick(SaveLink.BatchSeconds);
        HandApi.Store(Assert.Single(api.Batches)); // an older API: it lists no kinds
        Assert.False(link.KnowsKind("mission"));
    }

    /// <summary>An API whose answers the test gives by hand.</summary>
    private sealed class HandApi : ISaveApi
    {
        public List<(JournalRequest Request, Action<ApiAnswer<JournalResponse>> Answer)> Batches { get; } = [];

        public List<(RedeemTicketRequest Request, Action<ApiAnswer<RedeemTicketResponse>> Answer)> Redeems { get; } = [];

        public string[]? Kinds { get; init; }

        public long ContentVersionSeen { get; set; }

        public SaveLink Started()
        {
            var link = new SaveLink(this);
            link.World = new InventoryWorld(
                new ItemCatalog([new ItemSettings { Id = "ammo.a", Category = ItemCategory.Ammo }]), new CarrySettings(4, 1000), link);
            link.Begin("1", "map", "", 0, contentVersion: 7);
            link.Tick(0);
            return link;
        }

        public static void Store((JournalRequest Request, Action<ApiAnswer<JournalResponse>> Answer) batch) => batch.Answer(
            new ApiAnswer<JournalResponse>(200, new JournalResponse { lastSeq = batch.Request.firstSeq + batch.Request.entries.Length - 1, code = "" }));

        public void StartRun(StartRunRequest request, Action<ApiAnswer<StartRunResponse>> answer)
        {
            ContentVersionSeen = request.contentVersion;
            answer(new ApiAnswer<StartRunResponse>(
                201, new StartRunResponse { runId = Guid.NewGuid().ToString(), reasons = RunService.ExtraReasons, kinds = Kinds }));
        }

        public void SendJournal(string runId, JournalRequest request, Action<ApiAnswer<JournalResponse>> answer) => Batches.Add((request, answer));

        public void Redeem(string runId, RedeemTicketRequest request, Action<ApiAnswer<RedeemTicketResponse>> answer) => Redeems.Add((request, answer));
    }
}

/// <summary>What the game servers and the players of <see cref="SavingGame"/> ask for.</summary>
internal interface ISaves
{
    Task<string> NewCharacterAsync();

    /// <summary>Null: refused (the API does not give one while the character is in another run's hands).</summary>
    Task<string?> TicketAsync(string character);

    Task<ApiAnswer<StartRunResponse>> StartRunAsync();

    Task<ApiAnswer<JournalResponse>> SendAsync(string runId, JournalRequest request);

    Task<ApiAnswer<RedeemTicketResponse>> RedeemAsync(string runId, RedeemTicketRequest request);

    /// <summary>What the API says this character carries and its account has in the stash.</summary>
    Task<List<Seen>> CarriedAsync(string character);

    /// <summary>The characters that are in a run's world.</summary>
    Task<HashSet<string>> InWorldAsync();
}

internal sealed class RealSaves(TestApi api) : ISaves
{
    private readonly Dictionary<string, Player> _players = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async Task<string> NewCharacterAsync()
    {
        var player = await api.RegisterAsync();
        var character = await api.CreateCharacterAsync(player);
        _players.Add(character, player);
        return character;
    }

    public async Task<string?> TicketAsync(string character)
    {
        using var response = await api.SendAsync(HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.CharacterJoin, character),
            new Contracts.Characters.JoinTicketRequest { serverId = "1" }, _players[character].Access);
        return response.IsSuccessStatusCode ? (await response.ReadAsync<Contracts.Characters.JoinTicketResponse>(Ct)).ticket : null;
    }

    public Task<ApiAnswer<StartRunResponse>> StartRunAsync() =>
        PostAsync<StartRunResponse>(ApiRoutes.GameServerRuns, new StartRunRequest { serverId = "1", mapId = "map", build = "" });

    public Task<ApiAnswer<JournalResponse>> SendAsync(string runId, JournalRequest request) =>
        PostAsync<JournalResponse>(ApiRoutes.WithId(ApiRoutes.GameServerJournal, runId), request, valueWhenRefused: true);

    public Task<ApiAnswer<RedeemTicketResponse>> RedeemAsync(string runId, RedeemTicketRequest request) =>
        PostAsync<RedeemTicketResponse>(ApiRoutes.WithId(ApiRoutes.GameServerJoins, runId), request);

    private async Task<ApiAnswer<T>> PostAsync<T>(string route, object body, bool valueWhenRefused = false)
        where T : class
    {
        using var response = await api.SendAsync(HttpMethod.Post, route, body, TestApi.ServiceToken);
        var status = (int)response.StatusCode;
        if (response.IsSuccessStatusCode)
        {
            return new ApiAnswer<T>(status, await response.ReadAsync<T>(Ct));
        }

        return valueWhenRefused
            ? new ApiAnswer<T>(status, await response.ReadAsync<T>(Ct))
            : new ApiAnswer<T>(status, null!, (await response.ReadAsync<ApiErrorResponse>(Ct)).code);
    }

    public async Task<List<Seen>> CarriedAsync(string character) =>
        [.. (await api.ItemsAsync(_players[character], character)).Select(i => Seen.Of(i, ItemOwners.Character, character)),
         .. (await api.StashAsync(_players[character])).Select(i => Seen.Of(i, ItemOwners.Stash, _players[character].AccountId))];

    public Task<HashSet<string>> InWorldAsync() => api.DbAsync(async db =>
        (await db.WorldSessions.Where(s => s.EndedAt == null).Select(s => s.CharacterId).ToListAsync(Ct)).Select(id => id.ToString()).ToHashSet());
}

/// <summary>Lists around the real journal rules, with the API's rules for joining.</summary>
internal sealed class MemorySaves : ISaves
{
    private readonly MemoryStore _store = new();
    private readonly Dictionary<string, (string Character, string? Request, Guid Run)> _tickets = [];
    private Guid _run;

    private readonly Dictionary<string, string> _accounts = [];

    public async Task<string> NewCharacterAsync()
    {
        var (player, character) = await _store.NewPlayerAsync();
        _accounts.Add(character, player.AccountId);
        return character;
    }

    public Task<string?> TicketAsync(string character)
    {
        // As in the API: a new ticket replaces one that was not used.
        foreach (var unused in _tickets.Where(t => t.Value.Character == character && t.Value.Request is null).Select(t => t.Key).ToList())
        {
            _tickets.Remove(unused);
        }

        var ticket = Guid.NewGuid().ToString();
        _tickets.Add(ticket, (character, null, Guid.Empty));
        return Task.FromResult<string?>(ticket);
    }

    public async Task<ApiAnswer<StartRunResponse>> StartRunAsync()
    {
        await _store.StartServerAsync();
        _run = Guid.NewGuid();
        return new ApiAnswer<StartRunResponse>(201, new StartRunResponse { runId = _run.ToString(), reasons = RunService.ExtraReasons });
    }

    public async Task<ApiAnswer<JournalResponse>> SendAsync(string runId, JournalRequest request)
    {
        if (runId != _run.ToString())
        {
            return new ApiAnswer<JournalResponse>(409, new JournalResponse { code = ApiErrorCodes.RunEnded });
        }

        var (status, answer) = await _store.SendAsync(request.firstSeq, request.entries);
        return new ApiAnswer<JournalResponse>((int)status, answer);
    }

    public Task<ApiAnswer<RedeemTicketResponse>> RedeemAsync(string runId, RedeemTicketRequest request)
    {
        static Task<ApiAnswer<RedeemTicketResponse>> No(string code) =>
            Task.FromResult(new ApiAnswer<RedeemTicketResponse>(409, null!, code));
        if (runId != _run.ToString())
        {
            return No(ApiErrorCodes.RunEnded);
        }

        if (_store.LastSeq < request.journalSeq)
        {
            return No(ApiErrorCodes.JournalBehind);
        }

        if (!_tickets.TryGetValue(request.ticket, out var ticket))
        {
            return No(ApiErrorCodes.TicketRefused);
        }

        if (ticket.Request is not null && (ticket.Request != request.requestId || ticket.Run != _run || !_store.IsPresent(ticket.Character)))
        {
            return No(ApiErrorCodes.TicketRefused);
        }

        _tickets[request.ticket] = (ticket.Character, request.requestId, _run);
        return Task.FromResult(new ApiAnswer<RedeemTicketResponse>(200, _store.Redeem(ticket.Character)));
    }

    public async Task<List<Seen>> CarriedAsync(string character) =>
        [.. (await _store.ItemsAsync()).Where(i => i.CharacterId == Guid.Parse(character) || i.StashAccountId == Guid.Parse(_accounts[character])).Select(i => new Seen(
            i.DefinitionId, i.CharacterId is null ? ItemOwners.Stash : ItemOwners.Character, i.CharacterId is null ? _accounts[character] : character, i.Container ?? "", i.Slot ?? 0, i.Quantity, i.Durability, i.LoadedAmmoId ?? "", i.LoadedRounds, i.Attachments ?? ""))];

    public Task<HashSet<string>> InWorldAsync() => Task.FromResult(_store.Present());
}

/// <summary>A game server with a few players and a bad connection to the API, as <c>InventoryServer</c> uses the saving code.</summary>
internal sealed class SavingGame(ISaves saves, Random random) : ISaveApi
{
    private const int Steps = 1500;

    private static readonly string[] Operations =
    [
        "connect", "connect", "connect", "connect", "drop out", "drop out", "take over", "stayed out", "spawn", "spawn", "spawn", "body goes", "body goes",
        "death", "respawn", "pickup", "pickup", "pickup", "drop", "move", "move", "stash in", "stash in", "stash out", "load", "fire", "loot", "loot", "checkpoint", "trade", "trade",
        "fit", "fit", "fit", "unfit",
        "deliver", "deliver", "deliver", "deliver", "deliver", "deliver", "request lost", "answer lost", "answer lost", "crash",
    ];

    private static readonly ItemCatalog Catalog = new(
    [
        new ItemSettings { Id = Journal.Ammo, Category = ItemCategory.Ammo, MaxStack = 60 },
        new ItemSettings { Id = Journal.Rifle, Category = ItemCategory.Weapon, EquipSlots = EquipSlotFlags.LongGun, MagazineSize = 30, AmmoIds = [Journal.Ammo] },
        new ItemSettings { Id = Journal.Vest, Category = ItemCategory.Armor, EquipSlots = EquipSlotFlags.Armor, MaxDurability = 100, ArmorPermille = 250 },
        new ItemSettings { Id = "backpack.small", Category = ItemCategory.Backpack, EquipSlots = EquipSlotFlags.Backpack, ExtraSlots = 4 },
        new ItemSettings { Id = Journal.Silencer, Category = ItemCategory.Attachment, PartNumber = 1, PartPlace = 1, PartWeaponIds = [Journal.Rifle] },
        new ItemSettings { Id = Journal.LongMagazine, Category = ItemCategory.Attachment, PartNumber = 2, PartPlace = 3, PartRounds = 10, PartWeaponIds = [Journal.Rifle] },
    ]);

    private sealed class Body
    {
        public required CharacterSession Session { get; init; }

        public bool Dead { get; set; }
    }

    private readonly List<string> _characters = [];
    private readonly Dictionary<string, int> _done = [];

    /// <summary>What each character carried when it last left, or could have had stored at the latest crash.</summary>
    private readonly Dictionary<string, List<Seen>> _left = [];

    private readonly List<JoinAttempt> _clients = [];

    /// <summary>Who has no answer yet, and the character they want.</summary>
    private readonly Dictionary<JoinAttempt, string> _waiting = [];

    private readonly List<Func<Task<Action>>> _calls = [];
    private SaveLink _link = null!;
    private SaveSessions _sessions = null!;
    private InventoryWorld _world = null!;
    private double _now;
    private int _life;

    public static async Task PlayAsync(ISaves saves, int seed, Dictionary<string, int> done)
    {
        var game = new SavingGame(saves, new Random(seed));
        for (var i = 0; i < 3; i++)
        {
            game._characters.Add(await saves.NewCharacterAsync());
        }

        game.StartServer();
        for (var step = 0; step < Steps; step++)
        {
            try
            {
                await game.StepAsync();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Assert.Fail($"seed {seed}, step {step}: {ex}");
            }
        }

        await game.SettleAsync();
        await game.EmptyAsync();
        foreach (var (operation, times) in game._done)
        {
            done[operation] = done.GetValueOrDefault(operation) + times;
        }
    }

    public static void AssertEverythingHappened(Dictionary<string, int> done)
    {
        TestContext.Current.TestOutputHelper?.WriteLine(string.Join(", ", done.OrderBy(d => d.Key).Select(d => $"{d.Key} {d.Value}")));
        Assert.DoesNotContain(Operations, o => done.GetValueOrDefault(o) < 10);
    }

    private void StartServer()
    {
        _life++;
        _calls.Clear();
        _clients.Clear();
        _waiting.Clear();
        _link = new SaveLink(this);
        _world = new InventoryWorld(Catalog, new CarrySettings(6, ItemCatalog.MaxWeightGrams), _link);
        _link.World = _world;
        _sessions = new SaveSessions(_link, _world);
        _sessions.Problem += problem => Assert.Fail(problem);
        _sessions.TakenOver += old =>
        {
            Done("take over");
            _sessions.ClientGone(old);
            _clients.Remove(old);
        };
        _link.Begin("1", "map", "", _now);
        for (var i = 0; i < 5; i++)
        {
            _world.Spawn(_world.Ground.Id, [Loot()]);
        }
    }

    private async Task StepAsync()
    {
        _now += random.NextDouble();
        var operation = Any(Operations);
        var body = Bodies().OrderBy(_ => random.Next()).FirstOrDefault(b => !b.Dead);
        var happened = operation switch
        {
            "connect" => await ConnectAsync(),
            "drop out" => DropOut(),
            "take over" or "stayed out" => false, // counted where it happens
            "spawn" => Spawn(),
            "respawn" => Respawn(),
            "body goes" => BodyGoes(),
            "deliver" => await DeliverAsync(false, false),
            "request lost" => await DeliverAsync(true, false),
            "answer lost" => await DeliverAsync(false, true),
            "crash" => random.Next(8) == 0 && await CrashAsync(),
            "loot" => _world.Spawn(_world.Ground.Id, [Loot()]).Ok,
            _ => body != null && Play(operation, body),
        };
        if (happened)
        {
            Done(operation);
        }

        Tick();
        Assert.Equal(0, _world.InternalErrors);
        Assert.Empty(_world.FindProblems());
    }

    private void Tick()
    {
        // What they carry when they leave is what the API must give back.
        var before = _sessions.All.Where(s => s.IsLoaded).ToDictionary(s => s.Character.ToString(), s => Carried(s.Character));
        _sessions.Tick(_now);
        var here = _sessions.All.Select(s => s.Character.ToString()).ToHashSet();
        foreach (var (character, items) in before)
        {
            if (!here.Contains(character))
            {
                _left[character] = items;
            }
        }

        _link.Tick(_now);
        Assert.True(_link.State != SaveState.Failed, _link.Failure);
    }

    private void Done(string operation) => _done[operation] = _done.GetValueOrDefault(operation) + 1;

    private T Any<T>(IReadOnlyList<T> list) => list[random.Next(list.Count)];

    private List<Body> Bodies() => [.. _sessions.All.Select(s => s.Body).OfType<Body>()];

    private ItemSpec Loot() => random.Next(6) switch
    {
        4 => new ItemSpec(4),
        5 => new ItemSpec(5),
        0 => new ItemSpec(1, 1, random.Next(31)),
        1 => new ItemSpec(2, 1, 0, random.Next(1, 101)),
        2 => new ItemSpec(3),
        _ => new ItemSpec(0, random.Next(1, 61)),
    };

    // ------------------------------------------------------------------ players

    private async Task<bool> ConnectAsync()
    {
        var character = Any(_characters);

        // A new ticket replaces the unused one, so whoever always asks again never gets in. That happens, but not every time.
        if (_waiting.ContainsValue(character) && random.Next(4) > 0)
        {
            return false;
        }

        if (_link.State != SaveState.Ready || await saves.TicketAsync(character) is not { } ticket)
        {
            return false;
        }

        var client = new JoinAttempt(random.Next(4), (ulong)random.Next(4), random.Next(2) == 0); // ids are used again
        _clients.Add(client);
        _waiting.Add(client, character);
        var isNew = !_sessions.All.Any(s => s.Character.ToString() == character);
        _sessions.Join(client, ticket, (session, code) =>
        {
            _waiting.Remove(client);
            Assert.True(session is null ? code is ApiErrorCodes.TicketRefused or SaveSessions.PlayedElsewhere
                : session.Character.ToString() == character, code);
            if (code == SaveSessions.PlayedElsewhere)
            {
                Done("stayed out");
                Assert.True(client.IsAutomatic);
            }

            if (session is null)
            {
                _clients.Remove(client);
            }
            else if (isNew && session.Body is null && _left.TryGetValue(character, out var left) && !_changedSince.Contains(character))
            {
                Assert.Equal(left.Order(SeenOrder.Instance), Carried(session.Character).Order(SeenOrder.Instance));
            }

            if (session is not null && isNew && session.Body is null && !_changedSince.Contains(character) && session.Place is { } place)
            {
                Assert.True(place.HasNeeds, "an API that knows the needs sends them with every place (ADR 023 S8)");
            }

            _changedSince.Add(character);
        });
        return true;
    }

    /// <summary>In the world since it last left, so <see cref="_left"/> is out of date.</summary>
    private readonly HashSet<string> _changedSince = [];

    private bool DropOut()
    {
        if (_clients.Count == 0)
        {
            return false;
        }

        var client = Any(_clients);
        _clients.Remove(client);
        _waiting.Remove(client);
        _sessions.ClientGone(client);
        return true;
    }

    /// <summary>The scene is loaded: it gets its body, or the one that stands there already.</summary>
    private bool Spawn()
    {
        var session = _sessions.All.FirstOrDefault(s => s.Client != null && (s.Body is null || random.Next(6) == 0));
        if (session is null)
        {
            return false;
        }

        if (session.Body is Body old)
        {
            Gone(old);
        }

        var body = new Body { Session = session };
        foreach (var step in _sessions.Enter(session, body))
        {
            Assert.True(step.Ok);
        }

        if (session.KitDue && _world.GiveKit(session.Character, [new ItemSpec(1, 1, 10), new ItemSpec(0, 20)]).Ok)
        {
            _sessions.KitGiven(session);
        }

        return true;
    }

    private void Gone(Body body) => _sessions.BodyGone(body.Session, body.Dead ? null : new CharacterPlace(1, 2, 3, 4, 5000, Needs()));

    /// <summary>What the survival feature says (ADR 023 S8): mostly known, sometimes not.</summary>
    private CharacterNeeds? Needs() =>
        random.Next(4) == 0 ? null : new CharacterNeeds(random.Next(1001), random.Next(1001), random.Next(2) == 0);

    private bool Respawn()
    {
        if (Bodies().FirstOrDefault(b => b.Dead) is not { } dead)
        {
            return false;
        }

        Gone(dead);
        return true;
    }

    private bool BodyGoes()
    {
        if (Bodies().FirstOrDefault(b => b.Session.Client is null) is not { } body)
        {
            return false;
        }

        Gone(body);
        return true;
    }

    private bool Play(string operation, Body body)
    {
        var actor = body.Session.Character;
        switch (operation)
        {
            case "death":
                if (random.Next(3) > 0)
                {
                    return false;
                }

                var fell = _world.MoveToBody(actor, out var remains);
                _sessions.Died(body.Session, fell.Changes.Count > 0);
                body.Dead = true;
                if (random.Next(2) == 0)
                {
                    _world.RemoveContainer(remains.Id);
                }

                return true;
            case "trade": // ADR 021 V4: one operation of two characters, stored all or nothing even when the server crashes
                var partner = Bodies().Where(b => !b.Dead && b != body).OrderBy(_ => random.Next()).FirstOrDefault();
                if (partner is null)
                {
                    return false;
                }

                var traded = _world.Trade(actor, Offer(actor), partner.Session.Character, Offer(partner.Session.Character));
                return traded.Ok && traded.Changes.Count > 0;
            case "fit": // ADR 034: one part becomes a byte of the weapon, and the other way round, whatever crashes between
            case "unfit":
                var own = _world.FindCharacter(actor);
                var carried = new[] { own.Equipment, own.Backpack }.SelectMany(c => Enumerable.Range(0, c.SlotCount).Select(s => c[s]))
                    .Where(i => !i.IsEmpty).OrderBy(_ => random.Next()).ToList();
                var part = carried.FirstOrDefault(i => Catalog[i.Item].PartNumber > 0);
                var gun = carried.FirstOrDefault(i => i.Item == 1 && (operation == "fit" || !i.Parts.IsEmpty));
                var changed = operation == "fit" ? _world.Fit(actor, part.Id, gun.Id) : _world.Unfit(actor, gun.Id, gun.Parts[1] != 0 ? 1 : 3);
                return changed.Ok && changed.Changes.Count > 0;
            case "checkpoint":
                _sessions.Checkpoint(body.Session, new CharacterPlace(random.Next(10) == 0 ? float.NaN : 1, 2, 3, 4, 5000, Needs()));
                return true;
            default:
                var character = _world.FindCharacter(actor);
                var mine = operation == "stash out" ? ContainerKind.Stash : random.Next(2) == 0 ? ContainerKind.Equipment : ContainerKind.Backpack;
                var from = operation == "pickup" ? _world.Containers.Where(c => c.Owner.Kind == OwnerKind.World)
                    : new[] { character.Equipment, character.Backpack, character.Stash.Items }.Where(c => c.Kind == mine);
                var items = from.SelectMany(c => Enumerable.Range(0, c.SlotCount).Select(s => c[s])).Where(i => !i.IsEmpty).ToList();
                if (items.Count == 0)
                {
                    return false;
                }

                var item = Any(items);
                var result = operation switch
                {
                    "pickup" => _world.Pickup(actor, item.Id, random.Next(1, 80)),
                    "drop" => _world.Drop(actor, item.Id, random.Next(1, 80)),
                    "load" => _world.Load(actor, item.Id, 0, random.Next(1, 31)),
                    "stash in" => _world.Put(actor, item.Id, character.Stash.Items.Id, random.Next(1, 80)),
                    "stash out" => _world.Take(actor, item.Id, random.Next(1, 80)),
                    "fire" => _world.SetLoadedRounds(item.Id, item.LoadedRounds / 2),
                    _ => _world.Move(actor, item.Id, new SlotAddress(character.Backpack.Id, random.Next(6)), random.Next(1, 80)),
                };
                return result.Ok && result.Changes.Count > 0;
        }
    }

    private List<GameItem> Offer(Guid character)
    {
        var backpack = _world.FindCharacter(character)?.Backpack;
        var items = backpack is null ? [] : Enumerable.Range(0, backpack.SlotCount).Select(s => backpack[s]).Where(i => !i.IsEmpty).ToList();
        return [.. items.Where(_ => random.Next(2) == 0)];
    }

    // ------------------------------------------------------------------ comparing

    private sealed class SeenOrder : IComparer<Seen>
    {
        public static readonly SeenOrder Instance = new();

        public int Compare(Seen? a, Seen? b) => string.CompareOrdinal(a?.ToString(), b?.ToString());
    }

    private List<Seen> Carried(Guid character)
    {
        var items = new List<Seen>();
        var c = _world.FindCharacter(character);
        foreach (var (container, name) in new[] { (c.Equipment, ItemContainers.Equipment), (c.Backpack, ItemContainers.Backpack), (c.Stash.Items, "") })
        {
            for (var slot = 0; slot < container.SlotCount; slot++)
            {
                var item = container[slot];
                if (!item.IsEmpty)
                {
                    items.Add(new Seen(Catalog[item.Item].Id, name.Length > 0 ? ItemOwners.Character : ItemOwners.Stash, container.Owner.Id.ToString(), name, slot, item.Quantity,
                        item.Durability, item.LoadedRounds > 0 ? Catalog[item.LoadedAmmo].Id : "", item.LoadedRounds,
                        string.Join(',', Enumerable.Range(0, WeaponParts.Places).Where(p => item.Parts[p] != 0).Select(p => Catalog[Catalog.PartItem(item.Parts[p])].Id))));
                }
            }
        }

        return items;
    }

    /// <summary>Everything is delivered; then both sides must agree about everybody.</summary>
    private async Task SettleAsync()
    {
        Tick();
        for (var i = 0; i < 200 && (!_link.IsStored || _link.IsRedeeming || _calls.Count > 0); i++)
        {
            _now += 1;
            Tick();
            await DeliverAsync(false, false);
        }

        Assert.True(_link.IsStored && !_link.IsRedeeming, "it never settled");
        Assert.Equal(_link.LastSeq, _link.StoredSeq);
        var here = _sessions.All.Select(s => s.Character.ToString()).ToHashSet();
        Assert.Equal(here.Order(), (await saves.InWorldAsync()).Order());
        foreach (var character in _characters)
        {
            var session = _sessions.All.FirstOrDefault(s => s.Character.ToString() == character);
            var expected = session is { IsLoaded: true } ? Carried(session.Character) : _left.GetValueOrDefault(character);
            if (expected is not null)
            {
                Assert.Equal(expected.Order(SeenOrder.Instance), (await saves.CarriedAsync(character)).Order(SeenOrder.Instance));
            }
        }
    }

    /// <summary>Everybody goes: no character may stay behind in the API.</summary>
    private async Task EmptyAsync()
    {
        while (DropOut())
        {
        }

        foreach (var body in Bodies())
        {
            Gone(body);
        }

        await SettleAsync();
        Assert.Empty(_sessions.All);
    }

    /// <summary>What was not sent yet is lost; what the API has is what the next server gets.</summary>
    private async Task<bool> CrashAsync()
    {
        _left.Clear();
        StartServer();
        Tick();
        await DeliverAsync(false, false);
        Assert.Equal(SaveState.Ready, _link.State);
        Assert.True(_link.Knows(ItemReasons.Trade), "the API says it takes trades (ADR 021 T6)");
        Assert.True(_link.Knows(ItemReasons.Fit) && _link.Knows(ItemReasons.Unfit), "and parts (ADR 034)");
        Assert.False(_link.Knows("barter"));
        foreach (var character in _characters)
        {
            _left[character] = await saves.CarriedAsync(character);
        }

        _changedSince.Clear();
        return true;
    }

    // ------------------------------------------------------------------ the bad connection

    private async Task<bool> DeliverAsync(bool requestLost, bool answerLost)
    {
        if (_calls.Count == 0)
        {
            return false;
        }

        var call = Any(_calls);
        _calls.Remove(call);
        _lose = requestLost;
        var answer = await call();
        _lose = false;
        _loseAnswer = answerLost;
        answer();
        _loseAnswer = false;
        return true;
    }

    private bool _lose;
    private bool _loseAnswer;

    private void Call<T>(Func<Task<ApiAnswer<T>>> ask, Action<ApiAnswer<T>> answer)
        where T : class
    {
        var life = _life;
        _calls.Add(async () =>
        {
            var result = _lose ? new ApiAnswer<T>(503, null!) : await ask();
            return () =>
            {
                if (life == _life)
                {
                    answer(_loseAnswer ? new ApiAnswer<T>(0, null!) : result);
                }
            };
        });
    }

    public void StartRun(StartRunRequest request, Action<ApiAnswer<StartRunResponse>> answer) => Call(saves.StartRunAsync, answer);

    public void SendJournal(string runId, JournalRequest request, Action<ApiAnswer<JournalResponse>> answer) =>
        Call(() => saves.SendAsync(runId, request), answer);

    public void Redeem(string runId, RedeemTicketRequest request, Action<ApiAnswer<RedeemTicketResponse>> answer) =>
        Call(() => saves.RedeemAsync(runId, request), answer);
}
#endif
