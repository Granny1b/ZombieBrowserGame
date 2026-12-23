#if GAME_RULES
using System.Net;
using Game.Api.GameServers;
using Game.Contracts.Api;
using Game.Contracts.Characters;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Game.Contracts.Items;
using Game.Contracts.Stash;
using Game.Inventory;
using Game.Inventory.Server;
using Game.Persistence;
using Microsoft.EntityFrameworkCore;
using static Game.Api.Tests.Persistence.Journal;
using GameItem = Game.Inventory.ItemInstance;

namespace Game.Api.Tests.Persistence;

/// <summary>
/// The game's own item rules (<see cref="InventoryWorld"/>, compiled from client/) play at random and write the journal, over a
/// bad connection: answers get lost, batches come twice, the server crashes, players leave, use the menu and come back
/// (ADR 010 V1, V2). Nothing may be refused, doubled or lost, apart from what a crash had not sent yet.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class GameRulesTests(PostgresFixture postgres)
{
    [Fact]
    public async Task RandomPlay_OverABadConnection_IsStoredExactly()
    {
        var done = new Dictionary<string, int>();
        for (var seed = 1; seed <= 6; seed++)
        {
            await using var api = await TestApi.CreateAsync(postgres);
            await RandomGame.PlayAsync(new ApiStore(api), seed, done);
            await api.AssertAuditTellsAllAsync();
            Assert.Equal(0, await api.DbAsync(db => db.JournalRefusals.CountAsync(TestContext.Current.CancellationToken)));
        }

        RandomGame.AssertEverythingHappened(done);
    }
}

/// <summary>The same game on the journal rules alone, without API and database: quick, and it runs everywhere.</summary>
public sealed class GameRulesWithoutDatabaseTests
{
    [Fact]
    public async Task RandomPlay_IsAcceptedByTheJournalRules()
    {
        var done = new Dictionary<string, int>();
        for (var seed = 1; seed <= 20; seed++)
        {
            await RandomGame.PlayAsync(new MemoryStore(), seed, done);
        }

        RandomGame.AssertEverythingHappened(done);
    }
}

/// <summary>An item as both sides must see it.</summary>
internal sealed record Seen(
    string Definition, string Owner, string OwnerId, string Container, int Slot, int Quantity, int Durability, string Ammo, int Rounds, string Parts = "")
{
    /// <summary>In one order: the text follows the places, and the content may move a part to another one.</summary>
    public string Parts { get; init; } = string.Join(',', Parts.Split(',').Order(StringComparer.Ordinal));

    public static Seen Of(string definition, ItemStateDto s) => new(
        definition, s.owner, s.ownerId ?? "", s.container ?? "", s.slot, s.quantity, s.durability, s.loadedAmmoId ?? "", s.loadedRounds,
        s.attachments ?? "");

    public static Seen Of(ItemDto i, string owner, string ownerId) => new(
        i.definitionId, owner, ownerId, i.container, i.slot, i.quantity, i.durability, i.loadedAmmoId, i.loadedRounds, i.attachments);
}

/// <summary>What the game knows of the API.</summary>
internal interface IStore
{
    Task<(Player Player, string Character)> NewPlayerAsync();

    Task StartServerAsync();

    Task<(HttpStatusCode Status, JournalResponse Answer)> SendAsync(long firstSeq, JournalEntryDto[] entries);

    Task<RedeemTicketResponse> JoinAsync(Player player, string character, long journalSeq);

    /// <summary>The item in its new place; null = no room there.</summary>
    Task<ItemDto?> MoveInMenuAsync(Player player, string character, string item, bool deposit);

    Task<List<Data.ItemInstance>> ItemsAsync();

    Task<string> SnapshotAsync();
}

/// <summary>The real thing.</summary>
internal sealed class ApiStore(TestApi api) : IStore
{
    private TestServer _server = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async Task<(Player Player, string Character)> NewPlayerAsync()
    {
        var player = await api.RegisterAsync();
        return (player, await api.CreateCharacterAsync(player));
    }

    public async Task StartServerAsync() => _server = await api.StartServerAsync();

    public Task<(HttpStatusCode Status, JournalResponse Answer)> SendAsync(long firstSeq, JournalEntryDto[] entries) =>
        _server.SendAsync(firstSeq, entries);

    public async Task<RedeemTicketResponse> JoinAsync(Player player, string character, long journalSeq)
    {
        using var response = await _server.RedeemAsync(await api.TicketAsync(player, character), journalSeq: journalSeq);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.ReadAsync<RedeemTicketResponse>(Ct);
    }

    public async Task<ItemDto?> MoveInMenuAsync(Player player, string character, string item, bool deposit)
    {
        using var response = await api.SendAsync(HttpMethod.Post, deposit ? ApiRoutes.StashDeposit : ApiRoutes.StashWithdraw,
            new StashMoveRequest { characterId = character, itemId = item }, player.Access);
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            Assert.True((await response.ReadAsync<ApiErrorResponse>(Ct)).code is ApiErrorCodes.NoSpace or ApiErrorCodes.BackpackInUse);
            return null;
        }

        return (await response.ReadAsync<StashMoveResponse>(Ct)).item;
    }

    public Task<List<Data.ItemInstance>> ItemsAsync() => api.DbAsync(db => db.ItemInstances.AsNoTracking().ToListAsync(Ct));

    public Task<string> SnapshotAsync() => api.SnapshotAsync();
}

/// <summary>Lists instead of tables around the real <see cref="JournalReplay"/>.</summary>
internal sealed class MemoryStore : IStore
{
    private readonly Dictionary<Guid, Data.ItemInstance> _items = [];
    private readonly Dictionary<Guid, Data.Character> _characters = [];
    private readonly HashSet<Guid> _present = [];
    private readonly HashSet<Guid> _born = [];
    private Guid _run;
    private long _lastSeq;

    public Task<(Player Player, string Character)> NewPlayerAsync()
    {
        var character = new Data.Character { Id = Guid.NewGuid(), AccountId = Guid.NewGuid(), Name = "x", NameKey = "x", KitDue = true };
        _characters.Add(character.Id, character);
        return Task.FromResult((new Player(character.AccountId.ToString(), "x", "", ""), character.Id.ToString()));
    }

    public Task StartServerAsync()
    {
        (_run, _lastSeq) = (Guid.NewGuid(), 0);
        _present.Clear();
        foreach (var item in _items.Values.Where(i => i.WorldRunId is not null).ToList())
        {
            _items.Remove(item.Id);
        }

        return Task.CompletedTask;
    }

    public Task<(HttpStatusCode Status, JournalResponse Answer)> SendAsync(long firstSeq, JournalEntryDto[] entries)
    {
        if (firstSeq + entries.Length - 1 <= _lastSeq)
        {
            return Answer(HttpStatusCode.OK, "", "");
        }

        if (firstSeq != _lastSeq + 1)
        {
            return Answer(HttpStatusCode.Conflict, ApiErrorCodes.JournalOrder, "");
        }

        var replay = new JournalReplay(_run, DateTimeOffset.UnixEpoch,
            _present.Select(id => (new Data.WorldSession { AccountId = _characters[id].AccountId, CharacterId = id, RunId = _run }, _characters[id])),
            _items.Values, _born.Where(id => !_items.ContainsKey(id)));
        for (var i = 0; i < entries.Length; i++)
        {
            var (entry, problem) = JournalEntry.Parse(entries[i]);
            if ((problem ?? replay.Apply(entry!, firstSeq + i)) is { } wrong)
            {
                return Answer(HttpStatusCode.Conflict, ApiErrorCodes.JournalInvalid, wrong);
            }
        }

        if (replay.Finish() is { } unbalanced)
        {
            return Answer(HttpStatusCode.Conflict, ApiErrorCodes.JournalInvalid, unbalanced);
        }

        foreach (var (id, item) in replay.Items)
        {
            _born.Add(id);
            if (item.Now is null)
            {
                _items.Remove(id);
                continue;
            }

            if (!_items.TryGetValue(id, out var row))
            {
                _items.Add(id, row = new Data.ItemInstance { Id = id, DefinitionId = item.DefinitionId });
            }

            item.Now.WriteTo(row, _run, DateTimeOffset.UnixEpoch);
        }

        foreach (var (id, visitor) in replay.Characters)
        {
            _characters[id].KitDue = visitor.KitDue;
            if (visitor.Left)
            {
                _present.Remove(id);
            }
        }

        _lastSeq += entries.Length;
        return Answer(HttpStatusCode.OK, "", "");
    }

    public Task<RedeemTicketResponse> JoinAsync(Player player, string character, long journalSeq)
    {
        Assert.Equal(_lastSeq, journalSeq);
        var id = Guid.Parse(character);
        Assert.True(_present.Add(id));
        return Task.FromResult(new RedeemTicketResponse
        {
            kitDue = _characters[id].KitDue,
            items = _items.Values.Where(i => i.CharacterId == id).ToDtos(),
            stash = _items.Values.Where(i => i.StashAccountId == _characters[id].AccountId).ToDtos(),
            stashSlots = 200,
        });
    }

    public long LastSeq => _lastSeq;

    public bool IsPresent(string character) => _present.Contains(Guid.Parse(character));

    public HashSet<string> Present() => [.. _present.Select(id => id.ToString())];

    /// <summary>As <c>JoinService</c> answers, also for a character that is still here.</summary>
    public RedeemTicketResponse Redeem(string character)
    {
        var id = Guid.Parse(character);
        return new RedeemTicketResponse
        {
            resumed = !_present.Add(id),
            accountId = _characters[id].AccountId.ToString(),
            characterId = character,
            characterName = "x",
            kitDue = _characters[id].KitDue,
            items = _items.Values.Where(i => i.CharacterId == id).ToDtos(),
            stash = _items.Values.Where(i => i.StashAccountId == _characters[id].AccountId).ToDtos(),
            stashSlots = 200,
        };
    }

    /// <summary>The menu is <c>StashService</c>'s business; here nobody uses it.</summary>
    public Task<ItemDto?> MoveInMenuAsync(Player player, string character, string item, bool deposit) => Task.FromResult<ItemDto?>(null);

    public Task<List<Data.ItemInstance>> ItemsAsync() => Task.FromResult(_items.Values.ToList());

    public Task<string> SnapshotAsync() => Task.FromResult(System.Text.Json.JsonSerializer.Serialize(_items.Values.OrderBy(i => i.Id)));

    private Task<(HttpStatusCode Status, JournalResponse Answer)> Answer(HttpStatusCode status, string code, string error) =>
        Task.FromResult((status, new JournalResponse { lastSeq = _lastSeq, code = code, error = error, reasons = RunService.ExtraReasons }));
}

/// <summary>A game server with three players, as the Unity side will have to be.</summary>
internal sealed class RandomGame(IStore store, Random random)
{
    private const int Steps = 1500;

    /// <summary>Plays one whole game, compares everything, and counts what happened.</summary>
    public static async Task PlayAsync(IStore store, int seed, Dictionary<string, int> done)
    {
        var game = new RandomGame(store, new Random(seed));
        await game.StartAsync();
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

        await game.FlushAsync();
        await game.CompareAsync();
        foreach (var (operation, times) in game.Done)
        {
            done[operation] = done.GetValueOrDefault(operation) + times;
        }
    }

    /// <summary>The games only prove something if every operation did something, and more than once.</summary>
    public static void AssertEverythingHappened(Dictionary<string, int> done)
    {
        TestContext.Current.TestOutputHelper?.WriteLine(string.Join(", ", done.OrderBy(d => d.Key).Select(d => $"{d.Key} {d.Value}")));
        Assert.DoesNotContain(Operations, o => done.GetValueOrDefault(o) < 10);
        Assert.DoesNotContain(Rare, o => !done.ContainsKey(o));
    }

    /// <summary>Not operations, but a game without them proves less.</summary>
    private static readonly string[] Rare = ["repair", "a part no longer fits", "two parts in one place", "parts in another order", "held back: " + HeldBackReason.UnknownItem, "held back: " + HeldBackReason.NoRoomToRepair];

    /// <summary>The ones that are there more often are picked more often.</summary>
    public static readonly string[] Operations =
    [
        "pickup", "pickup", "pickup", "drop", "move", "move", "split", "equip", "use", "load", "load", "unload", "fire", "fire", "wear",
        "fit", "fit", "fit", "unfit", "unfit", "spawn", "spawn", "refill", "death", "expire", "body gone", "state", "stash in", "stash in", "stash out", "stash tidy", "steal",
        "send", "send", "send", "send", "answer lost", "answer lost", "send again", "leave", "crash",
    ];

    private static readonly ItemCatalog Catalog = Content(60, 30, 100, Rifle, Ammo, "ammo.556_ap");

    /// <summary>The same items after a designer was busy: what is stored breaks half of these limits.</summary>
    private static readonly ItemCatalog Stricter = Content(25, 20, 60, "weapon.axe", Ammo);

    /// <summary>The silencer has another place: behind the magazine, so the parts are told in another order.</summary>
    private static readonly ItemCatalog Moved = Content(60, 30, 100, Rifle, 4, Ammo, "ammo.556_ap");

    /// <summary>And here the very place of the magazine.</summary>
    private static readonly ItemCatalog Clashing = Content(60, 30, 100, Rifle, 3, Ammo, "ammo.556_ap");

    private static ItemCatalog Content(int ammoStack, int magazine, int vest, string silencerFits, params string[] ammo) =>
        Content(ammoStack, magazine, vest, silencerFits, 1, ammo);

    private static ItemCatalog Content(int ammoStack, int magazine, int vest, string silencerFits, int silencerPlace, params string[] ammo) => new(
    [
        new ItemSettings { Id = Ammo, Category = ItemCategory.Ammo, MaxStack = ammoStack },
        new ItemSettings { Id = "ammo.556_ap", Category = ItemCategory.Ammo, MaxStack = ammoStack },
        new ItemSettings
        {
            Id = Rifle, Category = ItemCategory.Weapon, EquipSlots = EquipSlotFlags.LongGun, MagazineSize = magazine, AmmoIds = ammo,
        },
        new ItemSettings { Id = "weapon.axe", Category = ItemCategory.Weapon, EquipSlots = EquipSlotFlags.Melee },
        new ItemSettings { Id = Vest, Category = ItemCategory.Armor, EquipSlots = EquipSlotFlags.Armor, MaxDurability = vest, ArmorPermille = 250 },
        new ItemSettings { Id = "backpack.small", Category = ItemCategory.Backpack, EquipSlots = EquipSlotFlags.Backpack, ExtraSlots = 4 },
        new ItemSettings { Id = "med.bandage", Category = ItemCategory.Medical, MaxStack = 5, Usable = true },
        new ItemSettings { Id = Silencer, Category = ItemCategory.Attachment, PartNumber = 1, PartPlace = silencerPlace, PartWeaponIds = [silencerFits] },
        new ItemSettings { Id = LongMagazine, Category = ItemCategory.Attachment, PartNumber = 2, PartPlace = 3, PartRounds = 10, PartWeaponIds = [Rifle] },
    ]);

    /// <summary>One after the other with every start, so that a few games are enough to see each of them.</summary>
    private static readonly ItemCatalog[] Contents = [Catalog, Moved, Catalog, Clashing, Stricter];

    private int _starts;

    /// <summary>The limits the items were stored with.</summary>
    private static readonly CarrySettings Roomy = new(8, ItemCatalog.MaxWeightGrams);

    private readonly List<(Player Player, string Character)> _players = [];
    private readonly Dictionary<string, bool> _kitDue = [];

    /// <summary>What the API has stored, followed from the entries alone.</summary>
    private readonly Dictionary<string, Seen> _stored = [];

    /// <summary>Not confirmed yet: one array per operation, because an operation is never split.</summary>
    private readonly List<JournalEntryDto[]> _waiting = [];

    private readonly List<ItemContainer> _bodies = [];
    private readonly Recorder _recorder = new();
    private InventoryWorld _world = null!;
    private int _stashSlots;
    private ItemContainer _crate = null!;
    private long _confirmed;
    private long _followed;
    private (long FirstSeq, JournalEntryDto[] Entries) _lastSent = (1, []);

    /// <summary>How often each operation did something.</summary>
    public Dictionary<string, int> Done { get; } = [];

    public async Task StartAsync()
    {
        for (var i = 0; i < 3; i++)
        {
            _players.Add(await store.NewPlayerAsync());
        }

        await RestartAsync();
    }

    public async Task StepAsync()
    {
        var operation = Any(Operations);
        var (player, character) = Any(_players);
        var happened = operation switch
        {
            "send" => await SendAsync(answerLost: false),
            "answer lost" => await SendAsync(answerLost: true),
            "send again" => await SendAgainAsync(),
            "leave" => random.Next(4) == 0 && await LeaveAndReturnAsync(player, character),
            "crash" => random.Next(8) == 0 && await CrashAsync(),
            "stash in" => StashIn(Guid.Parse(character)),
            "stash out" => StashOut(Guid.Parse(character)),
            "stash tidy" => StashTidy(Guid.Parse(character)),
            "steal" => Steal(Guid.Parse(character)),
            "death" => random.Next(5) == 0 && Die(character),
            "state" => Add(State(character, random.Next(1000))),
            _ => Play(operation, Guid.Parse(character)),
        };
        if (happened)
        {
            Count(operation);
        }

        Assert.Equal(0, _world.InternalErrors);

        // More in the backpack than today's limit allows may stay there (ADR 007 I3).
        Assert.DoesNotContain(_world.FindProblems(), p => !p.Contains("uses backpack slot"));
    }

    private void Count(string what) => Done[what] = Done.GetValueOrDefault(what) + 1;

    // ------------------------------------------------------------------ playing

    private bool Play(string operation, Guid actor)
    {
        var world = _world;
        var result = operation switch
        {
            "pickup" => world.Pickup(actor, Some(ItemOwner.World), Amount(), random.Next(2) == 0),
            "drop" => world.Drop(actor, Some(ItemOwner.Character(actor)), Amount()),
            "move" => world.Move(actor, Some(ItemOwner.Character(actor)), Place(actor), Amount()),
            "split" => world.Split(actor, Some(ItemOwner.Character(actor), i => i.Quantity > 1), random.Next(1, 20)),
            "equip" => world.Equip(actor, Some(ItemOwner.Character(actor))),
            "fit" => world.Fit(actor, Some(ItemOwner.Character(actor), i => Catalog[i.Item].PartNumber > 0),
                Some(ItemOwner.Character(actor), i => Catalog[i.Item].Id == Rifle)),
            "unfit" => Unfit(actor),
            "use" => world.Use(actor, Some(ItemOwner.Character(actor), i => Catalog[i.Item].Usable)),
            "load" => world.Load(actor, Some(ItemOwner.Character(actor), i => Catalog[i.Item].MagazineSize > 0), random.Next(2), Amount()),
            "unload" => world.Unload(actor, Some(ItemOwner.Character(actor), i => i.LoadedRounds > 0)),
            "fire" => world.SetLoadedRounds(Some(ItemOwner.Character(actor), i => i.LoadedRounds > 0), random.Next(25)),
            "wear" => world.Wear(Some(ItemOwner.Character(actor), i => i.Durability > 0), random.Next(1, 40)),
            "spawn" => world.Spawn(world.Ground.Id, [Spec(), Spec()]),
            "refill" => world.Refill(random.Next(2) == 0 ? _crate.Id : world.Ground.Id, [Spec(), Spec()]),
            "expire" => world.Expire(Some(ItemOwner.World)),
            _ => RemoveBody(),
        };
        return Add(_recorder.Take()) || (result.Ok && result.Changes.Count > 0);
    }

    private InventoryResult Unfit(Guid actor)
    {
        var gun = Some(ItemOwner.Character(actor), i => !i.Parts.IsEmpty);
        return gun == Guid.Empty || !_world.TryFind(gun, out _, out var item)
            ? InventoryResult.Refused(InventoryError.ItemGone)
            : _world.Unfit(actor, gun, Any(Enumerable.Range(0, WeaponParts.Places).Where(p => item.Parts[p] != 0).ToList()));
    }

    /// <summary>The contract's text for the parts of a weapon, written a second time on purpose.</summary>
    private static string PartsOf(in GameItem item)
    {
        var parts = item.Parts;
        return string.Join(',', Enumerable.Range(0, WeaponParts.Places).Where(p => parts[p] != 0).Select(p => Catalog[Catalog.PartItem(parts[p])].Id));
    }

    private InventoryResult RemoveBody()
    {
        if (_bodies.Count == 0)
        {
            return InventoryResult.Refused(InventoryError.UnknownContainer);
        }

        var body = _bodies[0];
        _bodies.RemoveAt(0);
        return _world.RemoveContainer(body.Id);
    }

    /// <summary>Everything falls, and the next life begins with a kit. One operation, so one piece of a batch.</summary>
    private bool Die(string character)
    {
        _world.MoveToBody(Guid.Parse(character), out var body);
        _bodies.Add(body);
        Add([.. _recorder.Take(), Died(character)]);
        _kitDue[character] = true;
        if (random.Next(2) == 0)
        {
            GiveKit(character); // else it leaves or crashes first
        }

        return true;
    }

    private void GiveKit(string character)
    {
        var result = _world.GiveKit(Guid.Parse(character),
            [new ItemSpec(Catalog.IndexOf("weapon.axe")), new ItemSpec(Catalog.IndexOf(Rifle), 1, 12), new ItemSpec(Catalog.IndexOf(Ammo), 80)]);
        Add(_recorder.Take());
        if (result.Ok)
        {
            _kitDue[character] = false;
        }
    }

    private Guid Some(ItemOwner owner, Func<GameItem, bool>? fits = null)
    {
        var items = _world.Containers.Where(c => c.Owner.Equals(owner))
            .SelectMany(c => Enumerable.Range(0, c.SlotCount).Select(s => c[s])).Where(i => !i.IsEmpty && (fits is null || fits(i))).ToList();
        return items.Count == 0 ? Guid.Empty : Any(items).Id;
    }

    private SlotAddress Place(Guid actor)
    {
        var character = _world.FindCharacter(actor);
        return random.Next(6) switch
        {
            0 => new SlotAddress(character.Equipment.Id, random.Next(7)),
            1 => new SlotAddress(_crate.Id, random.Next(_crate.SlotCount)),
            2 when _bodies.Count > 0 => new SlotAddress(Any(_bodies).Id, random.Next(10)),
            _ => new SlotAddress(character.Backpack.Id, random.Next(character.UsableSlots)),
        };
    }

    private ItemSpec Spec()
    {
        var item = random.Next(Catalog.Count);
        var settings = _world.Catalog[item];
        return new ItemSpec(item, settings.MaxStack > 1 ? random.Next(1, settings.MaxStack + 1) : 1,
            settings.MagazineSize > 0 ? random.Next(settings.MagazineSize + 1) : 0, settings.MaxDurability > 0 ? random.Next(1, settings.MaxDurability + 1) : -1);
    }

    private int Amount() => random.Next(2) == 0 ? InventoryWorld.All : random.Next(1, 40);

    private T Any<T>(IReadOnlyList<T> list) => list[random.Next(list.Count)];

    // ------------------------------------------------------------------ the stash

    private bool StashIn(Guid actor)
    {
        var stash = _world.FindCharacter(actor).Stash;

        // Above the limit nothing may go in, and nothing may change places with what is there.
        var slot = new SlotAddress(stash.Items.Id, random.Next(stash.Items.SlotCount + 1));
        var before = Above(stash);
        var item = random.Next(3) == 0 ? Some(ItemOwner.World) : Some(ItemOwner.Character(actor));
        var result = random.Next(2) == 0 ? _world.Put(actor, item, stash.Items.Id, Amount()) : _world.Move(actor, item, slot, Amount());
        Assert.Equal(before, Above(stash));
        return Add(_recorder.Take()) && result.Ok;
    }

    private bool StashOut(Guid actor)
    {
        var character = _world.FindCharacter(actor);
        var item = Some(character.Stash.Items.Owner);
        var above = Above(character.Stash);
        var result = random.Next(5) switch
        {
            0 => _world.Equip(actor, item), // can send the worn one into the stash
            1 => _world.Put(actor, item, random.Next(2) == 0 ? character.Backpack.Id : _crate.Id, Amount()),
            2 => _world.Move(actor, item, Place(actor), Amount()),
            _ => _world.Take(actor, item, Amount(), random.Next(2) == 0),
        };
        OnlyLess(above, Above(character.Stash));
        return Add(_recorder.Take()) && result.Ok;
    }

    private bool StashTidy(Guid actor)
    {
        var stash = _world.FindCharacter(actor).Stash;
        var slot = new SlotAddress(stash.Items.Id, random.Next(stash.Items.SlotCount + 1));
        var above = Above(stash);
        var result = _world.Move(actor, Some(stash.Items.Owner), slot, Amount());
        OnlyLess(above, Above(stash));
        return result.Ok && Add(_recorder.Take());
    }

    /// <summary>Above the limit of a stash things only become fewer.</summary>
    private static void OnlyLess(List<(Guid Id, int Quantity)> before, List<(Guid Id, int Quantity)> after)
    {
        for (var i = 0; i < after.Count; i++)
        {
            Assert.True(after[i].Quantity == 0 || after[i].Id == before[i].Id && after[i].Quantity <= before[i].Quantity);
        }
    }

    /// <summary>Everything that only the owner may do, and what nobody may do with something in a stash.</summary>
    private bool Steal(Guid actor)
    {
        var stash = _world.FindCharacter(actor).Stash;
        var other = _world.Characters.Where(c => c.Id != actor).Select(c => c.Stash).OrderBy(_ => random.Next()).First();
        var (theirs, mine, own) = (Some(other.Items.Owner), Some(stash.Items.Owner), Some(ItemOwner.Character(actor)));
        if (theirs == Guid.Empty || mine == Guid.Empty || own == Guid.Empty)
        {
            return false;
        }

        var to = new SlotAddress(other.Items.Id, random.Next(other.Items.SlotCount));
        Assert.All(new[]
        {
            _world.Take(actor, theirs), _world.Equip(actor, theirs), _world.Pickup(actor, theirs), _world.Drop(actor, theirs),
            _world.Put(actor, theirs, stash.Items.Id), _world.Move(actor, theirs, Place(actor)), _world.Put(actor, own, other.Items.Id),
            _world.Pickup(actor, mine), _world.Drop(actor, mine), _world.Split(actor, mine, 1), _world.Use(actor, mine),
            _world.Load(actor, mine, 0, 1), _world.Unload(actor, mine), _world.Expire(mine), _world.Take(actor, own),
            _world.Move(actor, own, to),
        }, refused => Assert.True(refused.Error is InventoryError.NotYours or InventoryError.WrongSlot or InventoryError.InvalidSlot, refused.ToString()));
        Assert.Empty(_recorder.Take());
        return true;
    }

    /// <summary>The units in each slot above the limit; only taking out may change them.</summary>
    private static List<(Guid, int)> Above(CharacterStash stash) =>
        [.. Enumerable.Range(0, stash.Items.SlotCount).Skip(stash.UsableSlots).Select(s => (stash.Items[s].Id, stash.Items[s].Quantity))];

    /// <summary>What the API has in a stash and the game left there, by item.</summary>
    private readonly Dictionary<string, Seen> _heldBack = [];

    // ------------------------------------------------------------------ the journal

    private bool Add(params JournalEntryDto[] entries)
    {
        if (entries.Length > 0)
        {
            _waiting.Add(entries);
        }

        return entries.Length > 0;
    }

    private async Task<bool> SendAsync(bool answerLost)
    {
        if (_waiting.Count == 0)
        {
            return false;
        }

        var entries = _waiting.Take(random.Next(1, _waiting.Count + 1)).SelectMany(o => o).ToArray();
        var (status, answer) = await store.SendAsync(_confirmed + 1, entries);

        // After a lost answer the server starts where the API has been already: it is told how far that is.
        Assert.True(status == HttpStatusCode.OK || answer.code == ApiErrorCodes.JournalOrder, $"{answer.code}: {answer.error}");
        if (status == HttpStatusCode.OK)
        {
            _lastSent = (_confirmed + 1, entries);
        }

        Follow(answer.lastSeq);
        if (!answerLost)
        {
            Confirm(answer.lastSeq);
        }

        return true;
    }

    private async Task<bool> SendAgainAsync()
    {
        var before = await store.SnapshotAsync();
        var (status, answer) = await store.SendAsync(_lastSent.FirstSeq, _lastSent.Entries);
        Assert.Equal((HttpStatusCode.OK, _followed), (status, answer.lastSeq));
        Assert.Equal(before, await store.SnapshotAsync());
        return _lastSent.Entries.Length > 0;
    }

    public async Task FlushAsync()
    {
        while (_waiting.Count > 0)
        {
            await SendAsync(answerLost: false);
        }
    }

    private void Follow(long lastSeq)
    {
        var skip = (int)(_followed - _confirmed);
        foreach (var entry in _waiting.SelectMany(o => o).Skip(skip).Take((int)(lastSeq - _followed)))
        {
            if (entry.kind != JournalKinds.Item)
            {
                continue;
            }

            if (entry.item.after.owner == ItemOwners.None)
            {
                _stored.Remove(entry.item.itemId);
            }
            else
            {
                _stored[entry.item.itemId] = Seen.Of(entry.item.definitionId, entry.item.after);
            }
        }

        _followed = lastSeq;
    }

    private void Confirm(long lastSeq)
    {
        while (_confirmed < lastSeq)
        {
            _confirmed += _waiting[0].Length;
            _waiting.RemoveAt(0);
        }

        Assert.Equal(lastSeq, _confirmed); // never in the middle of an operation
    }

    // ------------------------------------------------------------------ leaving, crashing, coming back

    private async Task<bool> CrashAsync()
    {
        await CompareAsync();
        await RestartAsync();
        return true;
    }

    /// <summary>A new process: what was not sent is gone, and so is everything on the ground.</summary>
    private async Task RestartAsync()
    {
        await store.StartServerAsync();
        _world = new InventoryWorld(Contents[_starts++ % Contents.Length], Roomy, _recorder);

        // A designer lowered it since the last start: some have more in their backpack or stash than may be in it now.
        _world.Carry = random.Next(2) == 0 ? Roomy : new CarrySettings(5, Roomy.BaseCarryGrams);
        _stashSlots = Any([200, 30, 12, 5, 3]);
        _recorder.World = _world;
        _crate = _world.AddCrate(6);
        _waiting.Clear();
        _bodies.Clear();
        _heldBack.Clear();
        (_confirmed, _followed, _lastSent) = (0, 0, (1, []));
        foreach (var lost in _stored.Where(s => s.Value.Owner == ItemOwners.World).Select(s => s.Key).ToList())
        {
            _stored.Remove(lost);
        }

        foreach (var (player, character) in _players)
        {
            await EnterAsync(player, character);
        }

        await CompareAsync();
    }

    private async Task EnterAsync(Player player, string character)
    {
        var loaded = await store.JoinAsync(player, character, _confirmed);
        Assert.False(loaded.resumed);

        var id = Guid.Parse(character);
        var items = new List<StoredItem>();
        Assert.True(JournalEntries.TryRead(loaded.items, _world.Catalog, items, out var problem), problem);
        _world.LoadCharacter(id, items);
        if (loaded.items.Any(i => i.attachments.Contains(',')) && _world.Catalog == Moved)
        {
            Count("parts in another order");
        }

        if (items.Any(i => _world.Catalog == Clashing && i.Item.Parts[3] != 0 && _world.Catalog.FirstWrongPart(i.Item.Item, i.Item.Parts) >= 0))
        {
            Count("two parts in one place");
        }

        // Some of it is unknown to this build.
        var heldBack = new List<HeldBackItem>();
        JournalEntries.ReadStash(loaded.stash, _world.Catalog, items, heldBack);
        Assert.Empty(heldBack);
        foreach (var unknown in items.Where(_ => random.Next(5) == 0).ToList())
        {
            items.Remove(unknown);
            heldBack.Add(new HeldBackItem(unknown.Slot, HeldBackReason.UnknownItem, ""));
        }

        _world.LoadStash(id, Guid.Parse(player.AccountId), _stashSlots, items, heldBack);
        Assert.DoesNotContain(heldBack, h => h.Reason == HeldBackReason.Wrong);
        foreach (var held in heldBack)
        {
            var item = loaded.stash.Single(i => i.slot == held.Slot);
            _heldBack.Add(item.itemId, Seen.Of(item, ItemOwners.Stash, player.AccountId));
            Count("held back: " + held.Reason);
        }

        Assert.Empty(_recorder.Take());
        var steps = _world.Repair(id);
        Assert.All(steps, step => Assert.True(step.Ok, step.ToString()));
        if (steps.Any(s => s.Changes.Any(c => c.Reason == ItemChangeReason.Unfit)))
        {
            Count("a part no longer fits");
        }

        if (Add(_recorder.Take()))
        {
            Count("repair");
        }

        _kitDue[character] = loaded.kitDue;
        if (loaded.kitDue)
        {
            GiveKit(character);
        }
    }

    private async Task<bool> LeaveAndReturnAsync(Player player, string character)
    {
        Add(Left(character));
        await FlushAsync();
        Assert.True(_world.UnloadCharacter(Guid.Parse(character)));
        Assert.Empty(_recorder.Take());
        foreach (var held in _heldBack.Where(h => h.Value.OwnerId == player.AccountId).Select(h => h.Key).ToList())
        {
            _heldBack.Remove(held);
        }

        await UseTheMenuAsync(player, character);
        await EnterAsync(player, character);
        return true;
    }

    /// <summary>A few moves between character and stash while the others play on.</summary>
    private async Task UseTheMenuAsync(Player player, string character)
    {
        var mine = _stored.Where(s => s.Value.OwnerId == character || s.Value.OwnerId == player.AccountId).Select(s => s.Key).ToList();
        for (var i = random.Next(5); i > 0 && mine.Count > 0; i--)
        {
            var item = Any(mine);
            var deposit = _stored[item].Owner == ItemOwners.Character;
            if (await store.MoveInMenuAsync(player, character, item, deposit) is not { } moved)
            {
                continue;
            }

            var before = _stored[item];
            var after = deposit ? Seen.Of(moved, ItemOwners.Stash, player.AccountId) : Seen.Of(moved, ItemOwners.Character, character);
            Assert.Equal(before with { Owner = after.Owner, OwnerId = after.OwnerId, Container = after.Container, Slot = after.Slot }, after);
            _stored[item] = after;
        }
    }

    // ------------------------------------------------------------------ is it right?

    /// <summary>The database has exactly what the confirmed and the received entries say, and that is what the game has.</summary>
    public async Task CompareAsync()
    {
        var rows = await store.ItemsAsync();
        var database = rows.ToDictionary(r => r.Id.ToString(), r => new Seen(
            r.DefinitionId, r.CharacterId is not null ? ItemOwners.Character : r.StashAccountId is not null ? ItemOwners.Stash : ItemOwners.World,
            (r.CharacterId ?? r.StashAccountId)?.ToString() ?? "", r.Container ?? "", r.Slot ?? 0, r.Quantity, r.Durability, r.LoadedAmmoId ?? "", r.LoadedRounds, r.Attachments ?? ""));

        // Of the world it knows only what somebody had in their hands.
        Assert.All(database, item => Assert.Equal(_stored[item.Key], item.Value));
        Assert.Equal(_stored.Where(s => s.Value.Owner != ItemOwners.World).Select(s => s.Key).Order(), database
            .Where(d => d.Value.Owner != ItemOwners.World).Select(d => d.Key).Order());

        if (_waiting.Count > 0)
        {
            return;
        }

        var game = new Dictionary<string, Seen>();
        foreach (var container in _world.Containers)
        {
            for (var slot = 0; slot < container.SlotCount; slot++)
            {
                var item = container[slot];
                if (!item.IsEmpty)
                {
                    game.Add(item.Id.ToString(), Seen.Of(Catalog[item.Item].Id, Recorder.Describe(item, new SlotAddress(container.Id, slot), _world)));
                }
            }
        }

        foreach (var (id, item) in _heldBack)
        {
            game.Add(id, item);
        }

        Assert.Equal(_stored.OrderBy(s => s.Key), game.OrderBy(g => g.Key));
    }

    /// <summary>Turns the game's changes into journal entries. This is what the Unity side has to write.</summary>
    private sealed class Recorder : IItemJournal
    {
        private readonly List<JournalEntryDto> _entries = [];

        public InventoryWorld World { get; set; } = null!;

        public JournalEntryDto[] Take()
        {
            JournalEntryDto[] entries = [.. _entries];
            _entries.Clear();
            return entries;
        }

        public void Append(IReadOnlyList<ItemChange> changes)
        {
            foreach (var change in changes)
            {
                if (JournalEntries.Of(change, World) is { } entry) // as the game server writes it
                {
                    _entries.Add(entry);
                }
            }
        }

        public static ItemStateDto Describe(in GameItem item, SlotAddress at, InventoryWorld world)
        {
            if (item.IsEmpty)
            {
                return None;
            }

            var container = world.FindContainer(at.Container);
            var ammo = item.LoadedRounds > 0 ? Catalog[item.LoadedAmmo].Id : "";
            if (container.Owner.Kind == OwnerKind.World)
            {
                var lying = Ground(item.Quantity, item.Durability, ammo, item.LoadedRounds);
                lying.attachments = PartsOf(item);
                return lying;
            }

            var state = Pack(container.Owner.Id.ToString(), at.Slot, item.Quantity, item.Durability, ammo, item.LoadedRounds);
            state.attachments = PartsOf(item);
            (state.owner, state.container) = container.Kind switch
            {
                ContainerKind.Stash => (ItemOwners.Stash, ""),
                ContainerKind.Equipment => (ItemOwners.Character, ItemContainers.Equipment),
                _ => (ItemOwners.Character, ItemContainers.Backpack),
            };
            return state;
        }
    }
}
#endif
