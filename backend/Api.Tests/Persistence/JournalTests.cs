using System.Net;
using System.Text.Json.Nodes;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Game.Contracts.Items;
using Microsoft.EntityFrameworkCore;
using static Game.Api.Tests.Persistence.Journal;

namespace Game.Api.Tests.Persistence;

/// <summary>
/// Batches against a real PostgreSQL: order, repeats, refusals (ADR 010 P6, P7). The rules for a single entry are in
/// <see cref="JournalReplayTests"/>.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class JournalTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Batch_IsStored_AndReadsBackTheSame()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        var (gun, ammo, vest, stashed, half) = (NewId(), NewId(), NewId(), NewId(), NewId());

        await server.StoreAsync(
            Item(gun, Rifle, ItemReasons.StarterKit, None, Worn(character, 0)),
            Item(ammo, Ammo, ItemReasons.StarterKit, None, Pack(character, 3, 60)),
            Found(vest, Vest, character, 0, 1, 80));
        await server.StoreAsync(
            Item(gun, Rifle, ItemReasons.Loaded, Worn(character, 0), Worn(character, 0, 0, Ammo, 30)),
            Item(ammo, Ammo, ItemReasons.Loaded, Pack(character, 3, 60), Pack(character, 3, 30)),
            Item(gun, Rifle, ItemReasons.Fired, Worn(character, 0, 0, Ammo, 30), Worn(character, 0, 0, Ammo, 25)),
            Item(vest, Vest, ItemReasons.Move, Pack(character, 0, 1, 80), Worn(character, 4, 80)),
            Found(stashed, "med.bandage", character, 0, 5),
            Item(stashed, "med.bandage", ItemReasons.Move, Pack(character, 0, 5), InStash(player.AccountId, 7, 5)),
            Item(ammo, Ammo, ItemReasons.Drop, Pack(character, 3, 30), Pack(character, 3, 20)),
            Item(half, Ammo, ItemReasons.Drop, None, Ground(10)),
            State(character, 5), Left(character));

        var back = await server.JoinAsync(player, character);

        Assert.Equal(
            [(gun, "equipment", 0, 1, 0, Ammo, 25), (vest, "equipment", 4, 1, 80, "", 0), (ammo, "backpack", 3, 20, 0, "", 0)],
            back.items.Select(i => (i.itemId, i.container, i.slot, i.quantity, i.durability, i.loadedAmmoId, i.loadedRounds)));
        Assert.Equal((stashed, 7, 5, ""), (back.stash.Single().itemId, back.stash[0].slot, back.stash[0].quantity, back.stash[0].container));
        Assert.False(back.kitDue);
        await api.AssertAuditTellsAllAsync();
        Assert.Equal(4, await api.DbAsync(db => db.ItemInstances.CountAsync(i => i.WorldRunId == null, Ct)));
        Assert.Equal(1, await api.DbAsync(db => db.ItemInstances.CountAsync(i => i.WorldRunId != null, Ct)));
    }

    /// <summary>
    /// Every answer, stored, repeated, a sign of life or refused, lists what this API takes beyond the first reasons (ADR 021
    /// T6): a game server learns at its next batch that its API was rolled back.
    /// </summary>
    [Fact]
    public async Task EveryAnswer_ListsTheReasonsThisApiTakes()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, _, character) = await api.PlayingAsync();
        JournalEntryDto[] first = [Found(NewId(), Ammo, character, 0, 30)];

        var answers = new[]
        {
            await server.SendAsync(1, first), await server.SendAsync(1, first), await server.SendAsync(2),
            await server.SendAsync(5, first),
        };

        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Conflict], answers.Select(a => a.Status));
        Assert.All(answers, a => Assert.Contains(ItemReasons.Trade, a.Answer.reasons));
    }

    /// <summary>V1 in small: every batch again, after the next one, and out of order.</summary>
    [Fact]
    public async Task Batch_RepeatedOrOutOfOrder_ChangesNothing()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, _, character) = await api.PlayingAsync();
        var (one, two) = (NewId(), NewId());
        JournalEntryDto[] first = [Found(one, Ammo, character, 0, 30), Item(one, Ammo, ItemReasons.Drop, Pack(character, 0, 30), Ground(30))];
        JournalEntryDto[] second = [Item(one, Ammo, ItemReasons.Pickup, Ground(30), Pack(character, 1, 30)), Found(two, Ammo, character, 0, 5)];

        var early = await server.SendAsync(3, second);
        Assert.Equal((HttpStatusCode.Conflict, ApiErrorCodes.JournalOrder, 0L), (early.Status, early.Answer.code, early.Answer.lastSeq));
        await server.StoreAsync(first);
        await server.StoreAsync(second);
        var stored = await api.SnapshotAsync();

        Assert.Equal((HttpStatusCode.OK, 4L), await Outcome(server.SendAsync(1, first)));
        Assert.Equal((HttpStatusCode.OK, 4L), await Outcome(server.SendAsync(3, second)));
        Assert.Equal((HttpStatusCode.OK, 4L), await Outcome(server.SendAsync(2, first[1])));
        Assert.Equal((HttpStatusCode.OK, 4L), await Outcome(server.SendAsync(5))); // only a sign of life
        Assert.Equal((HttpStatusCode.Conflict, 4L), await Outcome(server.SendAsync(4, second))); // half old, half new
        Assert.Equal((HttpStatusCode.Conflict, 4L), await Outcome(server.SendAsync(6, State(character)))); // one is missing
        Assert.Equal((HttpStatusCode.Conflict, 4L), await Outcome(server.SendAsync(0, first)));
        Assert.Equal((HttpStatusCode.Conflict, 4L), await Outcome(server.SendAsync(-1, first)));
        Assert.Equal((HttpStatusCode.Conflict, 4L), await Outcome(server.SendAsync(long.MaxValue, first)));
        Assert.Equal((HttpStatusCode.Conflict, 4L), await Outcome(server.SendAsync(long.MinValue, first)));
        Assert.Equal(stored, await api.SnapshotAsync());

        static async Task<(HttpStatusCode, long)> Outcome(Task<(HttpStatusCode Status, JournalResponse Answer)> call)
        {
            var (status, answer) = await call;
            Assert.Equal(status == HttpStatusCode.OK ? "" : ApiErrorCodes.JournalOrder, answer.code);
            return (status, answer.lastSeq);
        }
    }

    /// <summary>Right up to the last entry, and still nothing of it stays. The refusal is kept once, the next good batch works.</summary>
    [Fact]
    public async Task RefusedBatch_LeavesNothingBehind_ButARecord()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, _, character) = await api.PlayingAsync();
        var good = Found(NewId(), Ammo, character, 0, 30);
        JournalEntryDto[] bad = [good, State(character), Item(NewId(), Ammo, ItemReasons.Pickup, None, Pack(character, 1, 30))];

        Assert.Contains("units from nowhere", await server.RefusedAsync(bad), StringComparison.Ordinal);
        await server.RefusedAsync(bad);

        var refusal = Assert.Single(await api.DbAsync(db => db.JournalRefusals.AsNoTracking().ToListAsync(Ct)));
        Assert.Equal((1L, Guid.Parse(server.RunId)), (refusal.FirstSeq, refusal.RunId));
        Assert.Equal(3, JsonNode.Parse(refusal.Payload)!["entries"]!.AsArray().Count);
        await server.StoreAsync(good);
    }

    [Fact]
    public async Task Batch_AgainstWhatIsStored_IsChecked()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        var outsider = await api.RegisterAsync();
        var stranger = await api.CreateCharacterAsync(outsider);
        var (mine, theirs) = (NewId(), NewId());
        await server.StoreAsync(Found(mine, Ammo, character, 0, 30));
        await server.JoinAsync(outsider, stranger);
        await server.StoreAsync(Found(theirs, Ammo, stranger, 0, 30),
            Item(theirs, Ammo, ItemReasons.Move, Pack(stranger, 0, 30), InStash(outsider.AccountId, 0, 30)), Left(stranger));

        // Somebody who is not here, and their stash.
        await server.RefusedAsync(Item(theirs, Ammo, ItemReasons.Move, InStash(outsider.AccountId, 0, 30), Pack(character, 5, 30)));
        await server.RefusedAsync(Item(theirs, Ammo, ItemReasons.Drop, InStash(outsider.AccountId, 0, 30), Ground(30)));
        await server.RefusedAsync(Item(mine, Ammo, ItemReasons.Move, Pack(character, 0, 30), InStash(outsider.AccountId, 1, 30)));
        await server.RefusedAsync(State(stranger));

        // A slot in which something lies that the batch does not mention.
        Assert.Contains("shares its slot", await server.RefusedAsync(Found(NewId(), Ammo, character, 0, 5)), StringComparison.Ordinal);

        // An id that had its life.
        await server.StoreAsync(Item(mine, Ammo, ItemReasons.Used, Pack(character, 0, 30), None));
        Assert.Contains("no longer exists", await server.RefusedAsync(Found(mine, Ammo, character, 0, 30)), StringComparison.Ordinal);
        Assert.Empty(await api.ItemsAsync(player, character));
        await api.AssertAuditTellsAllAsync();
    }

    [Fact]
    public async Task Death_LeavesEverythingInTheWorld_AndABareCharacter()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        var (ammo, kit) = (NewId(), NewId());
        await server.StoreAsync(Item(kit, "weapon.axe", ItemReasons.StarterKit, None, Worn(character, 3)), Found(ammo, Ammo, character, 0, 30), State(character));
        await server.RefusedAsync(Died(character));
        await server.StoreAsync(Item(kit, "weapon.axe", ItemReasons.Death, Worn(character, 3), Ground()),
            Item(ammo, Ammo, ItemReasons.Death, Pack(character, 0, 30), Ground(30)), Died(character), Left(character));

        Assert.Equal(1, (await api.CharactersAsync(player)).characters.Single().deaths);
        var back = await server.JoinAsync(player, character);
        Assert.Equal((false, true, 0), (back.hasState, back.kitDue, back.items.Length));
        await server.StoreAsync(Item(NewId(), "weapon.axe", ItemReasons.StarterKit, None, Worn(character, 3)),
            Item(ammo, Ammo, ItemReasons.Pickup, Ground(30), Pack(character, 0, 30))); // loots its own body
        await server.RefusedAsync(Item(NewId(), "weapon.axe", ItemReasons.StarterKit, None, Pack(character, 1)));
        await api.AssertAuditTellsAllAsync();
    }

    [Fact]
    public async Task Body_UnknownFieldTooManyEntriesOrUnknownRun_IsRefused()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, _, character) = await api.PlayingAsync();
        var route = ApiRoutes.WithId(ApiRoutes.GameServerJournal, server.RunId);
        foreach (var body in new[] { "{", "{\"firstSeq\":1,\"entries\":[{\"kind\":\"left\",\"why\":\"bored\"}]}", "{\"firstSeq\":1,\"entries\":[],\"x\":1}" })
        {
            using var response = await api.SendAsync(HttpMethod.Post, route, body, TestApi.ServiceToken);
            Assert.Equal((HttpStatusCode.BadRequest, ApiErrorCodes.JournalInvalid), (response.StatusCode, (await response.ReadAsync<JournalResponse>(Ct)).code));
        }

        var many = Enumerable.Range(0, GameServerRules.MaxJournalEntries + 1).Select(i => State(character, i)).ToArray();
        Assert.Equal(HttpStatusCode.BadRequest, (await server.SendAsync(1, many)).Status);
        await server.StoreAsync(many[1..]);

        foreach (var run in new[] { NewId(), "nonsense" })
        {
            using var response = await api.SendAsync(HttpMethod.Post, ApiRoutes.WithId(ApiRoutes.GameServerJournal, run),
                new JournalRequest { firstSeq = 1, entries = [] }, TestApi.ServiceToken);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    /// <summary>The largest batch there can be, and how long it takes: a server waits for this at every join.</summary>
    [Fact]
    public async Task LargestBatch_Works()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        var entries = new List<JournalEntryDto>();
        for (var slot = 0; slot < GameServerRules.MaxJournalEntries / 2; slot++)
        {
            var id = NewId();
            entries.Add(Found(id, Ammo, character, 0, 30));
            entries.Add(Item(id, Ammo, ItemReasons.Move, Pack(character, 0, 30), InStash(player.AccountId, slot, 30)));
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        await server.StoreAsync([.. entries]);
        TestContext.Current.TestOutputHelper?.WriteLine($"{entries.Count} entries: {watch.ElapsedMilliseconds} ms");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"{watch.Elapsed}");

        // And one that changes everything that is stored by now.
        var slots = entries.Count / 2;
        watch.Restart();
        await server.StoreAsync([.. entries.Where((_, i) => i % 2 == 1).Select((e, i) => Item(
            e.item.itemId, Ammo, ItemReasons.Move, InStash(player.AccountId, i, 30), InStash(player.AccountId, slots - 1 - i, 30)))]);
        TestContext.Current.TestOutputHelper?.WriteLine($"{slots} stored items moved: {watch.ElapsedMilliseconds} ms");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"{watch.Elapsed}");
        await api.AssertAuditTellsAllAsync();
    }
}
