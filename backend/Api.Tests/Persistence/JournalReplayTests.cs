using Game.Api.Data;
using Game.Api.GameServers;
using Game.Contracts.GameServer;
using Game.Contracts.Items;
using static Game.Api.Tests.Persistence.Journal;

namespace Game.Api.Tests.Persistence;

/// <summary>
/// The rules of the journal, without a database (ADR 010 P6, V4). The world: Ann and Bob play here, each with a stash. Ann has
/// 30 rounds in backpack slot 0, a vest (80) on, and an empty rifle in slot 1; 10 rounds that came from a player lie on the
/// ground.
/// </summary>
public sealed class JournalReplayTests
{
    private const string Pickup = ItemReasons.Pickup;
    private const string Move = ItemReasons.Move;

    private static readonly Guid Run = Guid.NewGuid();
    private static readonly string Ann = NewId();
    private static readonly string AnnAccount = NewId();
    private static readonly string Bob = NewId();
    private static readonly string BobAccount = NewId();
    private static readonly string Rounds = NewId();
    private static readonly string Armor = NewId();
    private static readonly string Gun = NewId();
    private static readonly string Dropped = NewId();
    private static readonly string Destroyed = NewId();
    private static readonly string Elsewhere = NewId();

    private static JournalReplay NewReplay(bool kitDue = false)
    {
        (WorldSession, Character) Player(string character, string account) => (
            new WorldSession { AccountId = Guid.Parse(account), CharacterId = Guid.Parse(character), RunId = Run },
            new Character { Id = Guid.Parse(character), AccountId = Guid.Parse(account), Name = "x", NameKey = "x", KitDue = kitDue });
        ItemInstance Stored(string id, string definition, int quantity, string? container, int slot, int durability = 0, Guid? world = null) => new()
        {
            Id = Guid.Parse(id), DefinitionId = definition, Quantity = quantity, Durability = durability, Container = container,
            CharacterId = container is null ? null : Guid.Parse(Ann), WorldRunId = world, Slot = container is null ? null : slot,
        };
        return new JournalReplay(Run, DateTimeOffset.UtcNow, [Player(Ann, AnnAccount), Player(Bob, BobAccount)],
            [
                Stored(Rounds, Ammo, 30, ItemContainers.Backpack, 0), Stored(Armor, Vest, 1, ItemContainers.Equipment, 4, 80),
                Stored(Gun, Rifle, 1, ItemContainers.Backpack, 1), Stored(Dropped, Ammo, 10, null, 0, world: Run),
                Stored(Elsewhere, Ammo, 10, null, 0, world: Guid.NewGuid()),
            ],
            [Guid.Parse(Destroyed)]);
    }

    /// <summary>What is wrong with the batch; null = nothing.</summary>
    private static string? Play(JournalReplay replay, params JournalEntryDto[] entries)
    {
        for (var i = 0; i < entries.Length; i++)
        {
            var (entry, problem) = JournalEntry.Parse(entries[i]);
            problem ??= replay.Apply(entry!, i + 1);
            if (problem is not null)
            {
                return problem;
            }
        }

        return replay.Finish();
    }

    private static void Good(params JournalEntryDto[] entries) => Assert.Null(Play(NewReplay(), entries));

    private static void Bad(string because, params JournalEntryDto[] entries) =>
        Assert.Contains(because, Play(NewReplay(), entries) ?? "accepted", StringComparison.Ordinal);

    // ------------------------------------------------------------------ what a game does

    [Fact]
    public void OrdinaryOperations_AreAccepted()
    {
        var (a, b) = (NewId(), NewId());
        Good(Item(Rounds, Ammo, ItemReasons.Drop, Pack(Ann, 0, 30), Ground(30))); // drop
        Good(Item(Dropped, Ammo, Pickup, Ground(10), Pack(Bob, 0, 10))); // pick up
        Good(Item(Dropped, Ammo, Pickup, Ground(10), None), Item(Rounds, Ammo, Pickup, Pack(Ann, 0, 30), Pack(Ann, 0, 40))); // onto a stack
        Good(Item(Dropped, Ammo, Pickup, Ground(10), Ground(4)), Item(Rounds, Ammo, Pickup, Pack(Ann, 0, 30), Pack(Ann, 0, 36))); // a part
        Good(Item(Rounds, Ammo, ItemReasons.Split, Pack(Ann, 0, 30), Pack(Ann, 0, 20)), Item(a, Ammo, ItemReasons.Split, None, Pack(Ann, 2, 10)));
        Good(Item(Rounds, Ammo, ItemReasons.Drop, Pack(Ann, 0, 30), Pack(Ann, 0, 20)), Item(a, Ammo, ItemReasons.Drop, None, Ground(10))); // half to the ground
        Good(Item(Rounds, Ammo, Move, Pack(Ann, 0, 30), Pack(Ann, 1, 30)), Item(Gun, Rifle, Move, Pack(Ann, 1), Pack(Ann, 0))); // swap
        Good(Item(Gun, Rifle, ItemReasons.Loaded, Pack(Ann, 1), Pack(Ann, 1, 1, 0, Ammo, 30)), Item(Rounds, Ammo, ItemReasons.Loaded, Pack(Ann, 0, 30), None));
        Good(Item(Gun, Rifle, ItemReasons.Loaded, Pack(Ann, 1), Pack(Ann, 1, 1, 0, Ammo, 30)), Item(Rounds, Ammo, ItemReasons.Loaded, Pack(Ann, 0, 30), None),
            Item(Gun, Rifle, ItemReasons.Fired, Pack(Ann, 1, 1, 0, Ammo, 30), Pack(Ann, 1, 1, 0, Ammo, 28)),
            Item(Gun, Rifle, ItemReasons.Fired, Pack(Ann, 1, 1, 0, Ammo, 28), Pack(Ann, 1)));
        Good(Item(Armor, Vest, ItemReasons.Worn, Worn(Ann, 4, 80), Worn(Ann, 4, 0)));
        Good(Item(Rounds, Ammo, ItemReasons.Used, Pack(Ann, 0, 30), Pack(Ann, 0, 29)), Item(Rounds, Ammo, ItemReasons.Used, Pack(Ann, 0, 29), None));
        Good(Item(Rounds, Ammo, Move, Pack(Ann, 0, 30), InStash(AnnAccount, 5, 30)), Item(Rounds, Ammo, Move, InStash(AnnAccount, 5, 30), Pack(Ann, 0, 30)));
        Good(Item(a, Ammo, ItemReasons.LootSpawn, None, Ground(60)), Item(a, Ammo, Pickup, Ground(60), Pack(Bob, 0, 60)),
            Item(b, Vest, Pickup, Ground(1, 55), Worn(Bob, 4, 55))); // loot, with or without telling where it came from
        Good(Item(Dropped, Ammo, ItemReasons.LootSpawn, Ground(10), Ground(25))); // a refill joins equal stacks
        Good(Item(Dropped, Ammo, ItemReasons.Expired, Ground(10), None));
    }

    [Fact]
    public void LootNobodyHad_IsNotStored()
    {
        var replay = NewReplay();
        var (a, b) = (NewId(), NewId());

        Assert.Null(Play(replay, Item(a, Ammo, ItemReasons.LootSpawn, None, Ground(60)), Item(a, Ammo, Move, Ground(60), Ground(60)),
            Item(b, Ammo, ItemReasons.LootSpawn, None, Ground(5)), Item(b, Ammo, ItemReasons.Expired, Ground(5), None)));

        Assert.Equal(5, replay.Items.Count);
        Assert.Empty(replay.Audit);
    }

    [Fact]
    public void Audit_HasChangesOfOwnerAndAmount_NotOfTheSlot()
    {
        var replay = NewReplay();
        var half = NewId();

        Assert.Null(Play(replay,
            Item(Rounds, Ammo, Move, Pack(Ann, 0, 30), Pack(Ann, 3, 30)),
            Item(Rounds, Ammo, ItemReasons.Drop, Pack(Ann, 3, 30), Pack(Ann, 3, 20)), Item(half, Ammo, ItemReasons.Drop, None, Ground(10)),
            Item(half, Ammo, Pickup, Ground(10), Pack(Bob, 0, 10))));

        Assert.Equal(
            [(Rounds, 2L, 30, 20, false), (half, 3L, 0, 10, true), (half, 4L, 10, 10, false)],
            replay.Audit.Select(a => (a.ItemId.ToString(), a.JournalSeq!.Value, a.QuantityBefore, a.QuantityAfter, a.First)));
        Assert.Equal((Run, Guid.Parse(Bob)), (replay.Audit[^1].FromId!.Value, replay.Audit[^1].ToId!.Value));
    }

    [Fact]
    public void Death_ThenKit_ThenCheckpoint()
    {
        var replay = NewReplay();
        var kit = NewId();
        Assert.Null(Play(replay,
            State(Ann, 5),
            Item(Rounds, Ammo, ItemReasons.Death, Pack(Ann, 0, 30), Ground(30)), Item(Gun, Rifle, ItemReasons.Death, Pack(Ann, 1), Ground()),
            Item(Armor, Vest, ItemReasons.Death, Worn(Ann, 4, 80), Ground(1, 80)), Died(Ann),
            Item(kit, "weapon.axe", ItemReasons.StarterKit, None, Worn(Ann, 3)), Item(NewId(), Ammo, ItemReasons.StarterKit, None, Pack(Ann, 0, 30))));

        var ann = replay.Characters[Guid.Parse(Ann)];
        Assert.Equal((1, false, (object?)null), (ann.Deaths, ann.KitDue, ann.State)); // not where it died
        Assert.Null(Play(replay, State(Ann, 7)));
        Assert.Equal(7, ann.State!.x);
    }

    /// <summary>The backpack got smaller (a setting was lowered): the next operation, whatever it is, tidies up as well.</summary>
    [Fact]
    public void Tidying_IsAcceptedUnderTheReasonOfTheOperation()
    {
        Good(Item(Gun, Rifle, ItemReasons.Loaded, Pack(Ann, 1), Pack(Ann, 1, 1, 0, Ammo, 30)), Item(Rounds, Ammo, ItemReasons.Loaded, Pack(Ann, 0, 30), None),
            Item(Gun, Rifle, ItemReasons.Fired, Pack(Ann, 1, 1, 0, Ammo, 30), Pack(Ann, 0, 1, 0, Ammo, 28)));
        Good(Item(Armor, Vest, ItemReasons.Worn, Worn(Ann, 4, 80), Worn(Ann, 4, 60)), Item(Rounds, Ammo, ItemReasons.Worn, Pack(Ann, 0, 30), Pack(Ann, 5, 30)));
        Good(Item(Rounds, Ammo, ItemReasons.Used, Pack(Ann, 0, 30), Pack(Ann, 5, 29)), Item(Gun, Rifle, ItemReasons.Used, Pack(Ann, 1), Pack(Ann, 0)));

        Bad("reason", Item(Rounds, Ammo, ItemReasons.Used, Pack(Ann, 0, 30), Pack(Ann, 5, 31)));
        Bad("reason", Item(Rounds, Ammo, ItemReasons.Fired, Pack(Ann, 0, 30), Pack(Ann, 0, 30)));
        Bad("reason", Item(Armor, Vest, ItemReasons.Worn, Worn(Ann, 4, 80), Pack(Ann, 5, 1, 80)));
        Bad("reason", Item(Rounds, Ammo, ItemReasons.Used, Pack(Ann, 0, 30), InStash(AnnAccount, 0, 30)));
        Bad("slot", Item(Rounds, Ammo, ItemReasons.Used, Pack(Ann, 0, 30), Pack(Ann, 1, 30)));

        JournalEntryDto Piece(int slot) => Item(NewId(), "med.bandage", ItemReasons.StarterKit, None, Pack(Ann, slot));
        Assert.Null(Play(NewReplay(kitDue: true), Piece(4), Item(Rounds, Ammo, ItemReasons.StarterKit, Pack(Ann, 0, 30), Pack(Ann, 2, 30)), Piece(5)));
    }

    /// <summary>What can come out of JSON: there is no NaN in it, but a number can be too large, and this API reads names in quotes.</summary>
    [Theory]
    [InlineData("1e39")]
    [InlineData("\"NaN\"")]
    [InlineData("\"Infinity\"")]
    public void ImpossibleNumberInJson_IsSkipped(string number)
    {
        var json = $$$"""{"firstSeq":1,"entries":[{"kind":"state","characterId":"{{{Ann}}}","state":{"x":{{{number}}},"healthCentiHp":100}}]}""";
        var replay = NewReplay();
        Assert.Null(Play(replay, System.Text.Json.JsonSerializer.Deserialize<JournalRequest>(json, Http.JsonBody.Strict)!.entries));
        Assert.Equal(1, replay.SkippedStates);
    }

    [Fact]
    public void Kit_OnlyWhenDue_AndOnlyInOneGo()
    {
        JournalEntryDto Piece(int slot) => Item(NewId(), "med.bandage", ItemReasons.StarterKit, None, Pack(Ann, slot));

        Assert.Null(Play(NewReplay(kitDue: true), Piece(4), Piece(5), Piece(6)));
        Assert.NotNull(Play(NewReplay(), Piece(4)));
        Assert.NotNull(Play(NewReplay(kitDue: true), Piece(4), State(Ann), Piece(5)));
    }

    [Fact]
    public void ImpossibleCheckpoint_IsSkipped_NotRefused()
    {
        var replay = NewReplay();
        Assert.Null(Play(replay, State(Ann, 4), State(Ann, float.NaN), State(Ann, float.PositiveInfinity), State(Ann, 4, health: 0),
            new JournalEntryDto { kind = JournalKinds.State, characterId = Ann }));
        Assert.Equal((4, 4f), (replay.SkippedStates, replay.Characters[Guid.Parse(Ann)].State!.x));
    }

    /// <summary>ADR 023 S8: food and water count only when the checkpoint says it has them; a wrong one is skipped like any other.</summary>
    [Fact]
    public void Needs_AreCheckedOnlyWhenThere_AndAWrongOneIsSkipped()
    {
        var replay = NewReplay();
        Assert.Null(Play(replay, State(Ann, 0, 1000, true, x: 4), State(Ann, -1, 500, false), State(Ann, 500, 1001, false),
            State(Ann, int.MaxValue, 0, false)));
        var ann = replay.Characters[Guid.Parse(Ann)];
        Assert.Equal((3, 4f, true, 0, 1000, true), (replay.SkippedStates, ann.State!.x, ann.State.hasNeeds, ann.State.food, ann.State.water, ann.State.bleeding));

        // An older game server sends none: what it sends instead means nothing and is not looked at.
        var old = State(Ann, 7);
        (old.state.food, old.state.water) = (-5, 5000);
        Assert.Null(Play(replay, old));
        Assert.Equal((3, 7f, false), (replay.SkippedStates, ann.State.x, ann.State.hasNeeds));
    }

    /// <summary>An older game server's checkpoint as it comes in: without the fields, it has no needs.</summary>
    [Fact]
    public void CheckpointWithoutNeeds_IsReadAsHavingNone()
    {
        var json = $$$"""{"firstSeq":1,"entries":[{"kind":"state","characterId":"{{{Ann}}}","state":{"x":2,"y":0,"z":0,"yaw":0,"healthCentiHp":100}}]}""";
        var replay = NewReplay();
        Assert.Null(Play(replay, System.Text.Json.JsonSerializer.Deserialize<JournalRequest>(json, Http.JsonBody.Strict)!.entries));
        Assert.Equal((0, false, 0), (replay.SkippedStates, replay.Characters[Guid.Parse(Ann)].State!.hasNeeds, replay.Characters[Guid.Parse(Ann)].State!.food));
    }

    // ------------------------------------------------------------------ what a bug or a cheat would do

    [Fact]
    public void NotAsItWas_IsRefused()
    {
        Bad("not", Item(Rounds, Ammo, ItemReasons.Drop, Pack(Ann, 0, 31), Ground(31))); // amount
        Bad("not", Item(Rounds, Ammo, ItemReasons.Drop, Pack(Ann, 2, 30), Ground(30))); // slot
        Bad("not", Item(Rounds, Ammo, ItemReasons.Drop, Pack(Bob, 0, 30), Ground(30))); // owner
        Bad("not", Item(Rounds, Ammo, Pickup, Ground(30), Pack(Bob, 0, 30))); // it was never dropped
        Bad("not", Item(Armor, Vest, ItemReasons.Drop, Worn(Ann, 4, 100), Ground(1, 100))); // wear
        Bad("not", Item(Gun, Rifle, ItemReasons.Fired, Pack(Ann, 1, 1, 0, Ammo, 5), Pack(Ann, 1, 1, 0, Ammo, 4)));
        Bad("not", Item(Elsewhere, Ammo, Pickup, Ground(10), Pack(Ann, 4, 10))); // lies on another server
        Bad("it is a ammo.556", Item(Rounds, Rifle, ItemReasons.Drop, Pack(Ann, 0, 30), Ground(30)));
        Bad("not stored", Item(NewId(), Ammo, ItemReasons.Drop, Pack(Ann, 7, 30), Ground(30)));
        Bad("neither", Item(Rounds, Ammo, Move, None, None));
    }

    [Fact]
    public void TheSameItemTwice_IsRefused()
    {
        Bad("not", Item(Dropped, Ammo, Pickup, Ground(10), Pack(Ann, 4, 10)), Item(Dropped, Ammo, Pickup, Ground(10), Pack(Bob, 4, 10)));
        Bad("exists already", Item(Rounds, Ammo, ItemReasons.Split, None, Pack(Bob, 3, 30)));
        Bad("no longer exists", Item(Destroyed, Ammo, Pickup, Ground(10), Pack(Ann, 4, 10)));
        Bad("no longer exists", Item(Destroyed, Ammo, ItemReasons.LootSpawn, None, Ground(10)));
        Bad("no longer exists", Item(Dropped, Ammo, ItemReasons.Expired, Ground(10), None), Item(Dropped, Ammo, Pickup, Ground(10), Pack(Ann, 4, 10)));
    }

    [Fact]
    public void SomethingFromNothing_IsRefused()
    {
        foreach (var reason in new[]
                 {
                     Pickup, ItemReasons.Drop, Move, ItemReasons.Split, ItemReasons.Loaded, ItemReasons.Unloaded, ItemReasons.Death, ItemReasons.Fired,
                     ItemReasons.Used, ItemReasons.Worn, ItemReasons.Expired, ItemReasons.LootSpawn, ItemReasons.StarterKit, ItemReasons.ServerStopped, "", "gift",
                 })
        {
            Assert.NotNull(Play(NewReplay(), Item(NewId(), Ammo, reason, None, Pack(Ann, 4, 10))));
            Assert.NotNull(Play(NewReplay(), Item(Rounds, Ammo, reason, Pack(Ann, 0, 30), Pack(Ann, 0, 31))));
            Assert.NotNull(Play(NewReplay(), Item(Armor, Vest, reason, Worn(Ann, 4, 80), Worn(Ann, 4, 100))));
            Assert.NotNull(Play(NewReplay(), Item(Gun, Rifle, reason, Pack(Ann, 1), Pack(Ann, 1, 1, 0, Ammo, 30))));
        }
    }

    [Fact]
    public void HalfAnOperation_IsRefused()
    {
        Bad("units from nowhere", Item(Dropped, Ammo, Pickup, Ground(10), None));
        Bad("units from nowhere", Item(Rounds, Ammo, Pickup, Pack(Ann, 0, 30), Pack(Ann, 0, 40)));
        Bad("units from nowhere", Item(Gun, Rifle, ItemReasons.Loaded, Pack(Ann, 1), Pack(Ann, 1, 1, 0, Ammo, 30)));
        Bad("durability", Item(Armor, Vest, ItemReasons.Drop, Worn(Ann, 4, 80), Ground(1, 100))); // repaired on the way
        Bad("units from nowhere", // another kind of ammo comes out than went in
            Item(Rounds, Ammo, ItemReasons.Split, Pack(Ann, 0, 30), Pack(Ann, 0, 20)), Item(NewId(), "ammo.556_ap", ItemReasons.Split, None, Pack(Ann, 2, 10)));
    }

    [Fact]
    public void ReasonThatDoesNotFit_IsRefused()
    {
        const string because = "the reason does not allow";
        Bad(because, Item(Rounds, Ammo, ItemReasons.Expired, Pack(Ann, 0, 30), None)); // only the world loses things by time
        Bad(because, Item(Rounds, Ammo, ItemReasons.Death, Pack(Ann, 0, 30), InStash(AnnAccount, 4, 30)));
        Bad(because, Item(Rounds, Ammo, ItemReasons.Used, Pack(Ann, 0, 30), Ground(29)));
        Bad(because, Item(Dropped, Ammo, ItemReasons.LootSpawn, Ground(10), Pack(Ann, 4, 10)));
        Bad(because, Item(Dropped, Ammo, ItemReasons.LootSpawn, Ground(10), Ground(9)));
        Bad(because, Item(Armor, Vest, ItemReasons.Worn, Worn(Ann, 4, 80), Worn(Ann, 4, 90)));
        Bad(because, Item(Rounds, Ammo, "", Pack(Ann, 0, 30), Ground(30)));
    }

    [Fact]
    public void FromPlayerToPlayer_IsRefused()
    {
        Bad("straight", Item(Rounds, Ammo, Move, Pack(Ann, 0, 30), Pack(Bob, 0, 30)));
        Bad("straight", Item(Rounds, Ammo, Move, Pack(Ann, 0, 30), InStash(BobAccount, 0, 30)));
        Bad("new owner is not in", Item(Rounds, Ammo, Move, Pack(Ann, 0, 30), Pack(NewId(), 0, 30)));
        Bad("new owner is not in", Item(Rounds, Ammo, Move, Pack(Ann, 0, 30), InStash(NewId(), 0, 30)));
        Bad("new owner is not in", Left(Bob), Item(Dropped, Ammo, Pickup, Ground(10), Pack(Bob, 0, 10))); // gone already
        Bad("new owner is not in", Left(Bob), Item(Dropped, Ammo, Pickup, Ground(10), InStash(BobAccount, 0, 10)));
    }

    // ------------------------------------------------------------------ parts on weapons (ADR 034)

    /// <summary>Ann's rifle with a silencer she picked up, as the first two entries of a batch.</summary>
    private static JournalEntryDto[] Silenced(string part) =>
    [
        Found(part, Silencer, Ann, 2),
        Item(part, Silencer, ItemReasons.Fit, Pack(Ann, 2), None),
        Item(Gun, Rifle, ItemReasons.Fit, Pack(Ann, 1).With(""), Pack(Ann, 1).With(Silencer)),
    ];

    [Fact]
    public void Parts_GoOn_AndComeOffAsANewItem()
    {
        var replay = NewReplay();
        Assert.Null(Play(replay, [.. Silenced(NewId()),
            Item(Gun, Rifle, Move, Pack(Ann, 1).With(Silencer), InStash(AnnAccount, 0).With(Silencer)),
            Item(Gun, Rifle, Move, InStash(AnnAccount, 0).With(Silencer), Pack(Ann, 1).With(Silencer)),
            Item(Gun, Rifle, ItemReasons.Unfit, Pack(Ann, 1).With(Silencer), Pack(Ann, 1).With("")),
            Item(NewId(), Silencer, ItemReasons.Unfit, None, Pack(Ann, 2))]));
        var rows = replay.Audit.Where(a => a.ItemId == Guid.Parse(Gun)).Select(a => (a.Reason, a.AttachmentsBefore, a.AttachmentsAfter));
        Assert.Equal([(ItemReasons.Fit, null, Silencer), (Move, Silencer, Silencer), (Move, Silencer, Silencer), (ItemReasons.Unfit, Silencer, null)], rows);
    }

    /// <summary>One part for another, with the rounds a smaller magazine has no room for.</summary>
    [Fact]
    public void APartInPlaceOfAnother_IsOneOperation()
    {
        var brake = NewId();
        Good([.. Silenced(NewId()), Found(brake, "attachment.brake", Ann, 2),
            Item(brake, "attachment.brake", ItemReasons.Fit, Pack(Ann, 2), None),
            Item(NewId(), Silencer, ItemReasons.Fit, None, Pack(Ann, 2)),
            Item(Gun, Rifle, ItemReasons.Fit, Pack(Ann, 1).With(Silencer), Pack(Ann, 1).With("attachment.brake"))]);
    }

    /// <summary>A stored weapon is put right while the backpack is full.</summary>
    [Fact]
    public void APartThatHasNoRoom_FallsToTheGround() => Good([.. Silenced(NewId()),
        Item(Gun, Rifle, ItemReasons.Unfit, Pack(Ann, 1).With(Silencer), Pack(Ann, 1).With("")),
        Item(NewId(), Silencer, ItemReasons.Unfit, None, Ground())]);

    [Fact]
    public void AnOlderGameServer_LosesNoParts()
    {
        var replay = NewReplay();
        Assert.Null(Play(replay, [.. Silenced(NewId()),
            Item(Gun, Rifle, ItemReasons.Loaded, Pack(Ann, 1), Pack(Ann, 1, 1, 0, Ammo, 30)), // says nothing of parts
            Item(Rounds, Ammo, ItemReasons.Loaded, Pack(Ann, 0, 30), None),
            Item(Gun, Rifle, ItemReasons.Drop, Pack(Ann, 1, 1, 0, Ammo, 30), Ground(1, 0, Ammo, 30)),
            Item(Gun, Rifle, Pickup, Ground(1, 0, Ammo, 30), Pack(Bob, 0, 1, 0, Ammo, 30))]));
        Assert.Equal(Silencer, replay.Items[Guid.Parse(Gun)].Now!.Attachments);
    }

    [Fact]
    public void TheOrderOfTheParts_MeansNothing_AndTheStoredTextStays()
    {
        var magazine = NewId();
        const string stored = Silencer + "," + LongMagazine, other = LongMagazine + "," + Silencer;
        var replay = NewReplay();
        Assert.Null(Play(replay, [.. Silenced(NewId()), Found(magazine, LongMagazine, Ann, 2),
            Item(magazine, LongMagazine, ItemReasons.Fit, Pack(Ann, 2), None),
            Item(Gun, Rifle, ItemReasons.Fit, Pack(Ann, 1).With(Silencer), Pack(Ann, 1).With(stored)),
            Item(Gun, Rifle, Move, Pack(Ann, 1).With(other), Pack(Ann, 3).With(other))])); // the places were changed since
        Assert.Equal(stored, replay.Items[Guid.Parse(Gun)].Now!.Attachments);
        Assert.Null(Play(replay, [Item(NewId(), Silencer, ItemReasons.Unfit, None, Pack(Ann, 1)),
            Item(Gun, Rifle, ItemReasons.Unfit, Pack(Ann, 3).With(other), Pack(Ann, 3).With(LongMagazine))]));
        Assert.Equal(LongMagazine, replay.Items[Guid.Parse(Gun)].Now!.Attachments);
        Bad("it was", [.. Silenced(NewId()), Item(Gun, Rifle, Move, Pack(Ann, 1).With("attachment.silences"), Pack(Ann, 3).With("attachment.silences"))]);
    }

    [Fact]
    public void PartsFromNowhere_AndPartsThatVanish_AreRefused()
    {
        Bad("units from nowhere", Item(Gun, Rifle, ItemReasons.Fit, Pack(Ann, 1).With(""), Pack(Ann, 1).With(Silencer)));
        Bad("units from nowhere", Silenced(NewId())[..2]); // used up, and on no weapon
        Bad("units from nowhere", [.. Silenced(NewId()), Item(Gun, Rifle, ItemReasons.Unfit, Pack(Ann, 1).With(Silencer), Pack(Ann, 1).With(""))]);
        Bad("units from nowhere", [.. Silenced(NewId()),
            Item(Gun, Rifle, ItemReasons.Unfit, Pack(Ann, 1).With(Silencer), Pack(Ann, 1).With("")),
            Item(NewId(), LongMagazine, ItemReasons.Unfit, None, Pack(Ann, 2))]); // another one came off
        Bad("its parts changed", Item(Gun, Rifle, Move, Pack(Ann, 1).With(""), Pack(Ann, 2).With(Silencer)));
        Bad("its parts changed", [.. Silenced(NewId()), Item(Gun, Rifle, ItemReasons.Drop, Pack(Ann, 1).With(Silencer), Ground().With(""))]);
        Bad("it was", [.. Silenced(NewId()), Item(Gun, Rifle, Move, Pack(Ann, 1).With(""), Pack(Ann, 2).With(""))]);
        Bad("does not allow", Item(Gun, Rifle, ItemReasons.Fit, Pack(Ann, 1).With(""), Ground().With("")));
    }

    [Theory]
    [InlineData("Attachment.Silencer")]
    [InlineData("silencer")]
    [InlineData("attachment.a,")]
    [InlineData("attachment.a,attachment.a")]
    [InlineData("attachment.a,attachment.b,attachment.c,attachment.d,attachment.e,attachment.f")]
    public void PartsThatMakeNoSense_AreRefused(string parts) =>
        Bad("not the parts", Item(Gun, Rifle, ItemReasons.Fit, Pack(Ann, 1).With(""), Pack(Ann, 1).With(parts)));

    [Fact]
    public void AStackWithParts_IsRefused() =>
        Bad("not the parts", Item(Rounds, Ammo, ItemReasons.Fit, Pack(Ann, 0, 30).With(""), Pack(Ann, 0, 30).With(Silencer)));

    // ------------------------------------------------------------------ trade (ADR 021 T6, V3)

    private static JournalEntryDto Traded(string id, string definition, ItemStateDto before, ItemStateDto after, string related)
    {
        var entry = Item(id, definition, ItemReasons.Trade, before, after);
        entry.item.relatedId = related;
        return entry;
    }

    [Fact]
    public void ATrade_IsAccepted_AsOneRing()
    {
        Good(Traded(Rounds, Ammo, Pack(Ann, 0, 30), Pack(Bob, 0, 30), Gun), Traded(Gun, Rifle, Pack(Ann, 1), Pack(Bob, 1), Rounds));
        Good(Traded(Rounds, Ammo, Pack(Ann, 0, 30), Pack(Bob, 3, 30), Rounds)); // a present names itself

        var replay = NewReplay();
        Assert.Null(Play(replay, Traded(Rounds, Ammo, Pack(Ann, 0, 30), Pack(Bob, 0, 30), Rounds)));
        var row = Assert.Single(replay.Audit);
        Assert.Equal(ItemReasons.Trade, row.Reason);
        Assert.Equal(Guid.Parse(Bob), row.ToId);
    }

    [Fact]
    public void HalfATrade_IsRefused()
    {
        Bad("half a trade", Traded(Rounds, Ammo, Pack(Ann, 0, 30), Pack(Bob, 0, 30), Gun)); // the rifle never went
        Bad("half a trade", Traded(Rounds, Ammo, Pack(Ann, 0, 30), Pack(Bob, 0, 30), ""));
        Bad("half a trade", Traded(Rounds, Ammo, Pack(Ann, 0, 30), Pack(Bob, 0, 30), Gun),
            Item(Armor, Vest, ItemReasons.Worn, Worn(Ann, 4, 80), Worn(Ann, 4, 70)), // another operation in between
            Traded(Gun, Rifle, Pack(Ann, 1), Pack(Bob, 1), Rounds));
        // Review finding: a half trade right next to a whole one of the same two names an item of that one.
        Bad("half a trade", Traded(Gun, Rifle, Pack(Ann, 1), Pack(Bob, 1), Gun), Traded(Rounds, Ammo, Pack(Ann, 0, 30), Pack(Bob, 0, 30), Gun));
        Good(Traded(Gun, Rifle, Pack(Ann, 1), Pack(Bob, 1), Gun), Traded(Rounds, Ammo, Pack(Ann, 0, 30), Pack(Bob, 0, 30), Rounds));
        Bad("half a trade", Traded(Rounds, Ammo, Pack(Ann, 0, 30), Pack(Bob, 0, 30), Dropped),
            Item(Dropped, Ammo, Pickup, Ground(10), Pack(Ann, 2, 10)));
    }

    [Fact]
    public void ATrade_OnlyFromBackpackToBackpack_Unchanged()
    {
        const string why = "a trade goes only from one character's backpack to another's, unchanged";
        Bad(why, Traded(Rounds, Ammo, Pack(Ann, 0, 30), Pack(Bob, 0, 29), Rounds));
        Bad(why, Traded(Rounds, Ammo, Pack(Ann, 0, 30), Pack(Bob, 0, 31), Rounds));
        Bad(why, Traded(Armor, Vest, Worn(Ann, 4, 80), Pack(Bob, 0, 1, 80), Armor));
        Bad(why, Traded(Rounds, Ammo, Pack(Ann, 0, 30), Worn(Bob, 0, 0), Rounds));
        Bad(why, Traded(Rounds, Ammo, Pack(Ann, 0, 30), InStash(BobAccount, 0, 30), Rounds));
        Bad(why, Traded(Rounds, Ammo, Pack(Ann, 0, 30), InStash(AnnAccount, 0, 30), Rounds));
        Bad("new owner is not in", Traded(Rounds, Ammo, Pack(Ann, 0, 30), Pack(NewId(), 0, 30), Rounds));
        Bad("new owner is not in", Left(Bob), Traded(Rounds, Ammo, Pack(Ann, 0, 30), Pack(Bob, 0, 30), Rounds));
        Bad("", Traded(Dropped, Ammo, Ground(10), Pack(Bob, 0, 10), Dropped)); // not from the ground
        Bad("", Traded(Rounds, Ammo, Pack(Ann, 0, 30), Ground(30), Rounds));
        Bad("", Traded(NewId(), Ammo, None, Pack(Bob, 0, 30), Rounds)); // nothing is made by a trade
    }

    [Fact]
    public void TwoThingsInOneSlot_IsRefused()
    {
        Bad("shares its slot", Item(Dropped, Ammo, Pickup, Ground(10), Pack(Ann, 0, 10)));
        Bad("shares its slot", Item(Rounds, Ammo, Move, Pack(Ann, 0, 30), InStash(AnnAccount, 0, 30)),
            Item(Gun, Rifle, Move, Pack(Ann, 1), InStash(AnnAccount, 0)));
    }

    [Fact]
    public void Characters_OnlyThoseHere()
    {
        Bad("died but still owns", Died(Ann));
        Bad("is not in this run's world", State(NewId()));
        Bad("is not in this run's world", Left(Bob), Died(Bob));
        Bad("is not in this run's world", Left(Bob), Left(Bob));
        Good(Died(Bob), State(Bob), Left(Bob), Left(Ann));
    }

    [Fact]
    public void MalformedEntries_AreRefused()
    {
        static JournalEntryDto Changed(Action<ItemChangeDto> change)
        {
            var entry = Item(Rounds, Ammo, ItemReasons.Drop, Pack(Ann, 0, 30), Ground(30));
            change(entry.item);
            return entry;
        }

        Good(Changed(_ => { }));
        JournalEntryDto?[] wrong =
        [
            null, new(), new() { kind = "item" }, new() { kind = "state", characterId = "me" }, new() { kind = "state" }, new() { kind = "State", characterId = Ann },
            Changed(i => i.itemId = ""), Changed(i => i.itemId = Guid.Empty.ToString()), Changed(i => i.itemId = "{" + Rounds + "}"),
            Changed(i => i.definitionId = null!), Changed(i => i.definitionId = "ammo"), Changed(i => i.definitionId = "ammo..x"),
            Changed(i => i.definitionId = "Ammo.556"), Changed(i => i.definitionId = "ammo." + new string('x', 60)), Changed(i => i.relatedId = "x"),
            Changed(i => i.before = null!), Changed(i => i.after = new ItemStateDto()), Changed(i => i.after.owner = "somebody"),
            Changed(i => i.after.quantity = 0), Changed(i => i.after.quantity = int.MaxValue), Changed(i => i.after.durability = -1),
            Changed(i => i.after.loadedRounds = 5), Changed(i => i.after.loadedAmmoId = Ammo), Changed(i => i.after.loadedRounds = -5),
            Changed(i => i.after = Pack(Ann, -1, 30)), Changed(i => i.after = Worn(Ann, 7)), Changed(i => i.after = Pack("", 1, 30)),
            Changed(i => { i.after = Pack(Ann, 1, 30); i.after.container = "pocket"; }), Changed(i => i.after = InStash(AnnAccount, 10_000, 30)),
        ];
        Assert.All(wrong, entry => Assert.Null(JournalEntry.Parse(entry).Entry));
    }
}
