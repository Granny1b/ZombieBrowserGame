using System.Globalization;
using System.Text.Json;
using Game.Api.GameServers;
using Game.Api.Http;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Game.Contracts.Items;
using Microsoft.EntityFrameworkCore;
using static Game.Api.Tests.Persistence.Journal;

namespace Game.Api.Tests.Persistence;

/// <summary>How far a character is with its missions (ADR 039): stored with the journal, given back with the ticket.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class MissionProgressTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Text(DateTimeOffset at) => at.UtcDateTime.ToString(ContractFormats.DateTimeUtc, CultureInfo.InvariantCulture);

    private static List<string> Read(RedeemTicketResponse answer) =>
        answer.missions.Select(m => $"{m.missionId} {(m.started ? m.step : "-")} {m.openAgainAt}".TrimEnd()).ToList();

    private static Task<int> RowsAsync(TestApi api) => api.DbAsync(db => db.CharacterMissions.CountAsync(Ct));

    [Fact]
    public async Task Steps_AndWaitingTimes_ComeBackWithTheTicket()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        var open = Text(api.Clock.GetUtcNow().AddMinutes(60));
        await server.StoreAsync(Mission(character, "mission.t03", 1), Mission(character, "mission.t03", 2));
        await server.StoreAsync(Mission(character, "mission.t04", 3), Mission(character, "mission.t04", null, open), Left(character));

        Assert.Equal(["mission.t03 2", $"mission.t04 - {open}"], Read(await server.JoinAsync(player, character)));
        await server.StoreAsync(Mission(character, "mission.t03", 3), Left(character));
        Assert.Equal(["mission.t03 3", $"mission.t04 - {open}"], Read(await server.JoinAsync(player, character)));

        // Given up, or done with no waiting time: as if it had never begun.
        await server.StoreAsync(Mission(character, "mission.t03", null), Left(character));
        Assert.Equal(1, await RowsAsync(api));

        // A waiting time that is over is none.
        api.Clock.Advance(61 * 60);
        server = await api.StartServerAsync();
        Assert.Empty(Read(await server.JoinAsync((await AgainAsync(api, player)), character)));
    }

    private static async Task<Player> AgainAsync(TestApi api, Player player)
    {
        var answer = await api.OkAsync<Contracts.Accounts.AuthResponse>(HttpMethod.Post, Contracts.Api.ApiRoutes.AuthRefresh,
            new Contracts.Accounts.RefreshRequest { refreshToken = player.Refresh }, null);
        return player with { Access = answer.accessToken, Refresh = answer.refreshToken };
    }

    /// <summary>The server is killed after a batch: whatever it had not sent is gone, the rest is there for the next one.</summary>
    [Fact]
    public async Task AServerThatDied_LeavesTheStepsItSent_ToTheNextOne()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        await server.StoreAsync(Mission(character, "mission.t03", 1));

        var next = await api.StartServerAsync(); // ends the run before
        var answer = await next.JoinAsync(player, character);
        Assert.False(answer.resumed);
        Assert.Equal(["mission.t03 1"], Read(answer));
    }

    /// <summary>The end of a mission and its crate are one operation. The same batch again pays nobody twice.</summary>
    [Fact]
    public async Task TheEnd_AndTheCrate_AreStoredTogether_AndOnlyOnce()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        var (crate, open) = (NewId(), Text(api.Clock.GetUtcNow().AddMinutes(30)));
        JournalEntryDto[] batch =
        [
            Item(crate, Ammo, ItemReasons.LootSpawn, None, Ground(60)), Mission(character, "mission.t03", null, open),
            Item(crate, Ammo, ItemReasons.Pickup, Ground(60), Pack(character, 0, 60)),
        ];
        var (_, first) = await server.SendAsync(1, batch);
        var (_, again) = await server.SendAsync(1, batch);
        Assert.Equal(("", 3L, "", 3L), (first.code, first.lastSeq, again.code, again.lastSeq));

        await server.SendAsync(4, Left(character));
        var answer = await server.JoinAsync(player, character);
        Assert.Equal([$"mission.t03 - {open}"], Read(answer));
        Assert.Equal(60, Assert.Single(answer.items).quantity);

        // A batch with something wrong in it stores neither.
        var (_, refused) = await server.SendAsync(5, Mission(character, "mission.t04", 1), Item(crate, Ammo, ItemReasons.Fired, Ground(60), Ground(60)));
        Assert.Equal(ApiErrorCodes.JournalInvalid, refused.code);
        Assert.Equal(1, await RowsAsync(api));
    }

    [Fact]
    public async Task ADeath_KeepsTheSteps_AndNobodyElseHasThem()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        await server.StoreAsync(Mission(character, "mission.t03", 2), Died(character), Left(character));
        Assert.Equal(["mission.t03 2"], Read(await server.JoinAsync(player, character)));

        var other = await api.RegisterAsync();
        Assert.Empty((await server.JoinAsync(other, await api.CreateCharacterAsync(other))).missions);
    }

    /// <summary>A mistake here must not stop saving for everybody: it is left out, and the rest of the batch is stored.</summary>
    [Fact]
    public async Task WhatMakesNoSense_IsLeftOut_AndNeverRefusesTheBatch()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        JournalEntryDto[] wrong =
        [
            Mission(character, null!, 1), Mission(character, "", 1), Mission(character, "Mission One", 1),
            Mission(character, "mission." + new string('x', 60), 1), Mission(character, "mission.t03", -1),
            Mission(character, "mission.t03", int.MaxValue), Mission(character, "mission.t03", null, "tomorrow"),
            Mission(character, "mission.t03", null, "2026-12-23T10:00:00.0000000+02:00"),
            Mission(NewId(), "mission.t03", 1), Mission("nobody", "mission.t03", 1), Mission(null!, "mission.t03", 1),
            new() { kind = JournalKinds.Mission, characterId = character },
        ];
        var (_, answer) = await server.SendAsync(1, [.. wrong, Mission(character, "mission.t04", 1), State(character, 9), Left(character)]);
        Assert.Equal(("", wrong.Length), (answer.code, answer.skippedStates));
        var back = await server.JoinAsync(player, character);
        Assert.Equal(["mission.t04 1"], Read(back));
        Assert.Equal(9f, back.state.x);
        Assert.Equal(0, await api.DbAsync(db => db.JournalRefusals.CountAsync(Ct)));
    }

    /// <summary>The API lists the kind it stores, in every answer.</summary>
    [Fact]
    public async Task TheKind_IsListed()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, _, character) = await api.PlayingAsync();
        var (_, answer) = await server.SendAsync(1, State(character));
        Assert.Equal([JournalKinds.Mission], answer.kinds);
        Assert.Equal([JournalKinds.Mission], JournalService.ExtraKinds);
    }

    /// <summary>
    /// The API was rolled back and came again: the version before knows nothing of the table and leaves it alone, so the steps
    /// from before are still there. What was done meanwhile is not.
    /// </summary>
    [Fact]
    public async Task AnApiFromBefore_LeavesTheTableAlone_AndCharactersCanStillGo()
    {
        await using var api = await TestApi.CreateAsync(postgres);
        var (server, player, character) = await api.PlayingAsync();
        await server.StoreAsync(Mission(character, "mission.t03", 1), Left(character));

        // What the version before writes: a visit with a checkpoint, and nothing about missions.
        await server.JoinAsync(player, character);
        await server.StoreAsync(State(character, 3), Left(character));
        Assert.Equal(["mission.t03 1"], Read(await server.JoinAsync(player, character)));
        await server.StoreAsync(Left(character));

        var id = Guid.Parse(character);
        await api.DbAsync(db => db.WorldSessions.Where(s => s.CharacterId == id).ExecuteDeleteAsync(Ct));
        await api.DbAsync(db => db.JoinTickets.Where(t => t.CharacterId == id).ExecuteDeleteAsync(Ct));
        await api.DbAsync(db => db.Database.ExecuteSqlAsync($"DELETE FROM characters WHERE id = {id}", Ct));
        Assert.Equal(0, await RowsAsync(api));
    }

#if GAME_RULES
    /// <summary>
    /// Unity's JSON writes every field of a class, so an ordinary entry would name the mission too. An API from before that field
    /// refuses unknown ones: without a mission the batch must not mention it.
    /// </summary>
    [Fact]
    public void AnOrdinaryBatch_LooksAsItDidBeforeMissions()
    {
        var character = NewId();
        var ordinary = new JournalRequest { firstSeq = 7, entries = [State(character, 5), Item(NewId(), Ammo, ItemReasons.LootSpawn, None, Ground(3)), Left(character)] };
        var text = Json(Game.Persistence.PlainJournalRequest.Of(ordinary));
        Assert.DoesNotContain("mission", text, StringComparison.Ordinal);
        var read = JsonSerializer.Deserialize<JournalRequest>(text, JsonBody.Strict)!;
        Assert.Equal((7L, 5f, 3, character), (read.firstSeq, read.entries[0].state.x, read.entries[1].item.after.quantity, read.entries[2].characterId));

        // Every other field of an entry has to be in the plain one: a new one must not get lost there.
        Assert.Equal(
            typeof(JournalEntryDto).GetFields().Select(f => f.Name).Where(n => n != "mission").Order(StringComparer.Ordinal),
            typeof(Game.Persistence.PlainJournalEntry).GetFields().Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.Equal(
            typeof(JournalRequest).GetFields().Select(f => f.Name).Order(StringComparer.Ordinal),
            typeof(Game.Persistence.PlainJournalRequest).GetFields().Select(f => f.Name).Order(StringComparer.Ordinal));

        ordinary.entries[2] = Mission(character, "mission.t03", 1);
        Assert.Same(ordinary, Game.Persistence.PlainJournalRequest.Of(ordinary));

        static string Json(object body) => JsonSerializer.Serialize(body, body.GetType(), JsonBody.Options);
    }
#endif
}

#if GAME_RULES
/// <summary>The game server's side: when it says something about a mission, and when it must not.</summary>
public sealed partial class SaveLinkWithoutDatabaseTests
{
    private static MissionProgressDto Step(int step) => new() { missionId = "mission.t03", started = true, step = step, openAgainAt = "" };

    [Fact]
    public void AMission_IsNeverSentToAnApiThatDoesNotListIt()
    {
        var api = new HandApi(); // from before: it lists no kinds at all
        var link = api.Started();
        Assert.False(link.Mission(Guid.NewGuid(), Step(1), withItems: false));
        link.World.Spawn(link.World.Ground.Id, [new Game.Inventory.ItemSpec(0, 1)]);
        Assert.False(link.Mission(Guid.NewGuid(), Step(2), withItems: true));
        Assert.Equal(1, link.LastSeq);
        link.Tick(2);
        Assert.Equal([JournalKinds.Item], Assert.Single(api.Batches).Request.entries.Select(e => e.kind));
    }

    [Fact]
    public void AfterTheApiWasRolledBack_NoMissionIsSent_FromItsNextAnswerOn()
    {
        var api = new HandApi { Kinds = ["mission"] };
        var link = api.Started();
        Assert.True(link.Mission(Guid.NewGuid(), Step(1), withItems: false));
        link.Tick(2);
        HandApi.Store(Assert.Single(api.Batches)); // the answer of the older one: no kinds
        Assert.False(link.Mission(Guid.NewGuid(), Step(2), withItems: false));
        Assert.Equal((1L, 1L, Game.Persistence.SaveState.Ready), (link.LastSeq, link.StoredSeq, link.State));
    }

    [Fact]
    public void TheEndOfAMission_IsInTheSameOperationAsItsCrate()
    {
        var api = new HandApi { Kinds = ["mission"] };
        var link = api.Started();
        for (var i = 0; i < (Game.Persistence.SaveLink.BatchEntries / 2) - 1; i++)
        {
            link.World.Spawn(link.World.Ground.Id, [new Game.Inventory.ItemSpec(0, 1), new Game.Inventory.ItemSpec(0, 1)]);
        }

        // Room for two more, and an operation of three: it does not fit into this batch and must not be cut in two.
        link.World.Spawn(link.World.Ground.Id, [new Game.Inventory.ItemSpec(0, 1), new Game.Inventory.ItemSpec(0, 1)]);
        Assert.True(link.Mission(Guid.NewGuid(), Step(0), withItems: true));
        link.Tick(2);
        Assert.Equal(Game.Persistence.SaveLink.BatchEntries - 2, Assert.Single(api.Batches).Request.entries.Length);
        HandApi.Store(api.Batches[0]);
        link.Tick(4);
        Assert.Equal([JournalKinds.Item, JournalKinds.Item, JournalKinds.Mission], api.Batches[1].Request.entries.Select(e => e.kind));
    }

    /// <summary>What the API knows counts when a character comes; while it is here, this server knows better.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASession_GivesItsMissionsOnce(bool apiKnowsMissions)
    {
        var api = new HandApi { Kinds = apiKnowsMissions ? ["mission"] : null };
        var link = api.Started();
        var sessions = new Game.Persistence.SaveSessions(link, link.World);
        var (character, client) = (Guid.NewGuid(), new Game.Persistence.JoinAttempt(1));
        var got = new List<Game.Persistence.CharacterSession>();
        for (var i = 0; i < 2; i++)
        {
            sessions.Join(client, "t", (s, _) => got.Add(s));
            sessions.Tick(i + 1);
            link.Tick(i + 1);
            api.Redeems[i].Answer(new Game.Persistence.ApiAnswer<RedeemTicketResponse>(200, new RedeemTicketResponse
            {
                accountId = Guid.NewGuid().ToString(), characterId = character.ToString(), characterName = "x", items = [], stash = [], stashSlots = 10,
                missions = apiKnowsMissions ? [Step(i + 1)] : null,
            }));
        }

        Assert.True(sessions.IsHere(character));
        Assert.Same(got[0], got[1]);
        Assert.Equal(apiKnowsMissions ? 1 : null, got[0].TakeMissions()?.Single().step);
        Assert.Null(got[0].TakeMissions());

        sessions.ClientGone(client);
        sessions.Tick(3);
        Assert.False(sessions.IsHere(character));
    }
}
#endif
