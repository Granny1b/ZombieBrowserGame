#if GAME_RULES
using Game.Api.GameServers;
using Game.Contracts.Common;
using Game.Contracts.GameServer;
using Game.Contracts.Items;
using Game.Inventory;
using Game.Inventory.Server;
using Game.Persistence;
using GameItem = Game.Inventory.ItemInstance;

namespace Game.Api.Tests.Persistence;

/// <summary>The stash in the game (ADR 020 Z2, Z3), one rule at a time. <see cref="GameRulesTests"/> plays it at random.</summary>
public sealed class StashRulesTests
{
    private const int AmmoA = 0;
    private const int AmmoB = 1;
    private const int Gun = 2;
    private const int Vest = 3;
    private const int Pack = 4;

    private static readonly Guid Alice = Guid.NewGuid();
    private static readonly Guid Account = Guid.NewGuid();

    private readonly List<ItemChange> _journal = [];
    private readonly List<HeldBackItem> _heldBack = [];

    private InventoryWorld World(int carryGrams = 100_000) => new(
        new ItemCatalog(
        [
            new ItemSettings { Id = "ammo.a", Category = ItemCategory.Ammo, MaxStack = 10, WeightGrams = 10 },
            new ItemSettings { Id = "ammo.b", Category = ItemCategory.Ammo, MaxStack = 10, WeightGrams = 10 },
            new ItemSettings { Id = "weapon.gun", Category = ItemCategory.Weapon, EquipSlots = EquipSlotFlags.Sidearm, MagazineSize = 5, AmmoIds = ["ammo.a"], WeightGrams = 1000 },
            new ItemSettings { Id = "armor.vest", Category = ItemCategory.Armor, EquipSlots = EquipSlotFlags.Armor, MaxDurability = 50, WeightGrams = 4000 },
            new ItemSettings { Id = "backpack.small", Category = ItemCategory.Backpack, EquipSlots = EquipSlotFlags.Backpack, ExtraSlots = 4 },
        ]), new CarrySettings(4, carryGrams), new ListJournal(_journal));

    private static GameItem Item(int item, int quantity = 1, int durability = 0, int ammo = -1, int rounds = 0) =>
        new(Guid.NewGuid(), item, quantity, durability, ammo, rounds);

    private static StoredItem At(int slot, in GameItem item) => new(false, slot, item);

    private CharacterStash Enter(InventoryWorld world, int slots, params StoredItem[] stash)
    {
        world.LoadCharacter(Alice, []);
        return world.LoadStash(Alice, Account, slots, stash, _heldBack);
    }

    private static SlotAddress Slot(ItemContainer container, int slot) => new(container.Id, slot);

    [Fact]
    public void LoadingAndUnloading_IsNotInTheJournal_AndLeavesNothing()
    {
        var world = World();
        var vest = Item(Vest, 1, 20);
        var stash = Enter(world, 200, At(7, vest), At(0, Item(AmmoA, 10)));
        Assert.Equal((200, 200, vest), (stash.UsableSlots, stash.Items.SlotCount, stash.Items[7]));
        Assert.Equal(0, world.FindCharacter(Alice).CarriedGrams);
        Assert.Equal(0, world.FindCharacter(Alice).CountInBackpack(AmmoA));
        Assert.Empty(world.Repair(Alice));
        Assert.Empty(world.FindProblems());
        Assert.False(world.RemoveCharacter(Alice)); // it still has things

        Assert.True(world.UnloadCharacter(Alice));
        Assert.Empty(_journal);
        Assert.Empty(world.FindProblems());
        Assert.Null(world.FindContainer(stash.Items.Id));
        Assert.False(world.TryFind(vest.Id, out _, out _));
    }

    [Fact]
    public void OneAccount_HasOneStashInTheWorld()
    {
        var world = World();
        Enter(world, 200, At(0, Item(Vest, 1, 20)));
        var second = Guid.NewGuid();
        world.LoadCharacter(second, []);
        Assert.Throws<ArgumentException>(() => world.LoadStash(second, Account, 200, [], _heldBack));
        Assert.Throws<ArgumentException>(() => world.LoadStash(Alice, Guid.NewGuid(), 200, [], _heldBack));
        Assert.Throws<ArgumentException>(() => world.LoadStash(Guid.NewGuid(), Guid.NewGuid(), 200, [], _heldBack));
        Assert.Throws<ArgumentException>(() => world.LoadStash(second, Guid.Empty, 200, [], _heldBack));
        Assert.Empty(world.FindProblems());
    }

    [Fact]
    public void Death_LeavesTheStashAlone()
    {
        var world = World();
        var stash = Enter(world, 200, At(3, Item(Vest, 1, 20)));
        world.GiveKit(Alice, [new ItemSpec(Gun, 1, 5)]);
        Assert.True(world.MoveToBody(Alice, out var body).Ok);
        Assert.False(stash.Items[3].IsEmpty);
        Assert.Single(Enumerable.Range(0, body.SlotCount), s => !body[s].IsEmpty);
        Assert.Empty(world.FindProblems());
    }

    [Fact]
    public void Take_WearsOrPacksWhatFits_AsAMove()
    {
        var world = World(carryGrams: 4050);
        var stash = Enter(world, 200, At(0, Item(Vest, 1, 20)), At(1, Item(AmmoA, 9)), At(2, Item(Gun)));
        var character = world.FindCharacter(Alice);
        Assert.True(world.Take(Alice, stash.Items[0].Id).Ok);
        Assert.False(character.Equipment[(int)EquipSlot.Armor].IsEmpty);
        Assert.Equal(5, world.Take(Alice, stash.Items[1].Id).Amount); // 50 grams are left
        Assert.Equal(4, stash.Items[1].Quantity);
        Assert.Equal(InventoryError.TooHeavy, world.Take(Alice, stash.Items[2].Id).Error);
        Assert.All(_journal, c => Assert.Equal(ItemChangeReason.Move, c.Reason));
        Assert.Empty(world.FindProblems());
    }

    [Fact]
    public void AboveTheLimit_ThingsOnlyComeOut()
    {
        var world = World();
        var stash = Enter(world, 2, At(0, Item(AmmoA, 4)), At(5, Item(Gun)), At(6, Item(AmmoA, 3)));
        Assert.Equal((2, 7), (stash.UsableSlots, stash.Items.SlotCount));
        world.GiveKit(Alice, [new ItemSpec(Gun), new ItemSpec(AmmoA, 10), new ItemSpec(Vest)]);
        var character = world.FindCharacter(Alice);
        var ammo = character.Backpack[0].Id;
        Assert.Equal(InventoryError.InvalidSlot, world.Move(Alice, ammo, Slot(stash.Items, 4)).Error);
        Assert.Equal(InventoryError.InvalidSlot, world.Move(Alice, ammo, Slot(stash.Items, 6)).Error);
        Assert.Equal(InventoryError.NoSpace, world.Equip(Alice, stash.Items[5].Id).Error); // the worn one would go there
        Assert.True(world.Put(Alice, ammo, stash.Items.Id).Ok);
        Assert.Equal((10, 4), (stash.Items[0].Quantity, stash.Items[1].Quantity));
        Assert.Equal(InventoryError.NoSpace, world.Put(Alice, character.Equipment[(int)EquipSlot.Armor].Id, stash.Items.Id).Error);
        Assert.True(world.Take(Alice, stash.Items[6].Id).Ok);
        Assert.True(world.Take(Alice, stash.Items[5].Id).Ok);
        Assert.Empty(world.FindProblems());
    }

    [Fact]
    public void WhatIsHeldBack_KeepsItsSlot()
    {
        var world = World();
        _heldBack.Add(new HeldBackItem(1, HeldBackReason.UnknownItem, "item.unknown"));
        _heldBack.Add(new HeldBackItem(9, HeldBackReason.UnknownItem, "item.unknown"));
        _heldBack.Add(new HeldBackItem(600, HeldBackReason.UnknownItem, "item.unknown"));
        var stash = Enter(world, 3, At(0, Item(Gun)), At(254, Item(Gun)), At(253, Item(Gun)));
        Assert.Equal((254, HeldBackReason.SlotTooHigh), (_heldBack[^1].Slot, _heldBack[^1].Reason));
        Assert.Equal(254, stash.Items.SlotCount);
        Assert.True(stash.Items.IsLocked(1) && stash.Items.IsLocked(9));

        world.GiveKit(Alice, [new ItemSpec(Vest), new ItemSpec(Vest), new ItemSpec(Vest)]);
        var character = world.FindCharacter(Alice);
        Assert.Equal(InventoryError.InvalidSlot, world.Move(Alice, character.Backpack[0].Id, Slot(stash.Items, 1)).Error);
        Assert.True(world.Put(Alice, character.Backpack[0].Id, stash.Items.Id).Ok);
        Assert.False(stash.Items[2].IsEmpty); // not slot 1
        Assert.Equal(InventoryError.NoSpace, world.Put(Alice, character.Backpack[1].Id, stash.Items.Id).Error);
        Assert.Equal(0, world.InternalErrors);

        // Should a new operation ever forget it, the last check does not.
        var vest = character.Backpack[1];
        var result = world.Run(ItemChangeReason.Move, tx =>
        {
            tx.Set(Slot(character.Backpack, 1), default);
            tx.Set(Slot(stash.Items, 1), vest);
            return InventoryError.None;
        });
        Assert.Equal((InventoryError.Internal, vest), (result.Error, character.Backpack[1]));
        Assert.Empty(world.FindProblems());
    }

    [Fact]
    public void AfterAContentChange_NothingIsDestroyed()
    {
        var world = World();
        var gun = Item(Gun, 1, 0, AmmoA, 17); // 12 too many: two stacks
        var wrongAmmo = Item(Gun, 1, 0, AmmoB, 3);
        var stack = Item(AmmoB, 34); // four stacks
        var vest = Item(Vest, 1, 80);
        var stash = Enter(world, 11, At(0, gun), At(1, wrongAmmo), At(2, stack), At(8, vest), At(30, Item(AmmoA, 10)));
        Assert.Empty(_heldBack);
        Assert.Empty(_journal);

        var steps = world.Repair(Alice);
        Assert.All(steps, s => Assert.True(s.Ok));
        Assert.Equal((5, 0, 10, 50), (stash.Items[0].LoadedRounds, stash.Items[1].LoadedRounds, stash.Items[2].Quantity, stash.Items[8].Durability));
        Assert.Equal((22, 37), (Units(stash, AmmoA), Units(stash, AmmoB))); // and 5 in the gun
        Assert.Empty(world.FindProblems());
        Assert.Empty(world.Repair(Alice));
        Assert.All(_journal, c => Assert.Equal(OwnerKind.Stash, c.ToOwner.Kind));
        Assert.DoesNotContain(_journal, c => c.Destroyed || c.Reason is ItemChangeReason.Fired or ItemChangeReason.Used);
    }

    [Fact]
    public void WithoutRoomToPutItRight_ItStaysWithTheApi()
    {
        var world = World();
        var stash = Enter(world, 4, At(0, Item(AmmoB, 34)), At(1, Item(AmmoB, 20)), At(2, Item(Gun, 1, 0, AmmoA, 9)));
        Assert.Equal([(0, HeldBackReason.NoRoomToRepair), (2, HeldBackReason.NoRoomToRepair)], _heldBack.Select(h => (h.Slot, h.Reason)));
        Assert.True(stash.Items.IsLocked(0) && stash.Items[0].IsEmpty);
        world.Repair(Alice);
        Assert.Equal((10, 10), (stash.Items[1].Quantity, stash.Items[3].Quantity));
        Assert.Empty(world.FindProblems());
    }

    [Fact]
    public void WhatTheCharacterCannotCarryAnyMore_GoesToItsStash_BeforeTheGround()
    {
        var world = World();
        world.LoadCharacter(Alice,
        [
            At(0, Item(AmmoB, 18)), At(1, Item(AmmoB, 18)), At(2, Item(Gun, 1, 0, AmmoA, 9)), At(3, Item(Vest, 1, 10)),
        ]);
        var stash = world.LoadStash(Alice, Account, 3, [At(0, Item(Vest, 1, 10))], _heldBack);
        Assert.All(world.Repair(Alice), s => Assert.True(s.Ok));
        Assert.Equal((8, 8), (stash.Items[1].Quantity, stash.Items[2].Quantity));
        Assert.Equal(4, Assert.Single(Enumerable.Range(0, world.Ground.SlotCount).Select(s => world.Ground[s]), i => !i.IsEmpty).Quantity);
        Assert.DoesNotContain(_journal, c => c.Destroyed || c.Reason == ItemChangeReason.Fired);
        Assert.Empty(world.FindProblems());
    }

    [Fact]
    public void NonsenseIsHeldBack_AndTheRestComesIn()
    {
        var world = World();
        var lying = world.Spawn(world.Ground.Id, [new ItemSpec(Vest)]);
        Assert.True(world.TryFind(lying.Changes[0].ItemId, out _, out var inWorld));
        var twice = Item(Vest, 1, 10);
        var good = Item(Vest, 1, 10);
        var stash = Enter(world, 20, At(0, inWorld), At(1, twice), At(2, twice), At(3, Item(Gun)), At(3, Item(Gun)), At(-1, Item(Gun)),
            At(4, Item(Gun, 0)), new StoredItem(true, 5, Item(Gun)), At(6, good));
        Assert.Equal(8, _heldBack.Count(h => h.Reason == HeldBackReason.Wrong));
        Assert.Equal(good, stash.Items[6]);
        Assert.Single(Enumerable.Range(0, 20), s => !stash.Items[s].IsEmpty);
        Assert.True(Enumerable.Range(0, 6).All(stash.Items.IsLocked));
        Assert.Empty(world.FindProblems());
    }

    [Fact]
    public void Joining_IsNeverRefusedForTheStash_AndAResumedOneIgnoresIt()
    {
        var api = new OneCharacter();
        var problems = new List<string>();
        var link = new SaveLink(api);
        var world = link.World = new InventoryWorld(World().Catalog, new CarrySettings(4, 100_000), link);
        var sessions = new SaveSessions(link, world);
        sessions.Problem += problems.Add;
        link.Begin("1", "map", "", 0);
        link.Tick(0);

        api.Answer.stash =
        [
            new ItemDto { itemId = Guid.NewGuid().ToString(), definitionId = "item.from_tomorrow", quantity = 1, slot = 0 },
            new ItemDto { itemId = Guid.NewGuid().ToString(), definitionId = "weapon.gun", quantity = 1, slot = 1, loadedAmmoId = "ammo.gone", loadedRounds = 2 },
            new ItemDto { itemId = "nonsense", definitionId = "weapon.gun", quantity = 1, slot = 2 },
            new ItemDto { itemId = Guid.NewGuid().ToString(), definitionId = "armor.vest", quantity = 1, slot = 3, durability = 12 },
        ];
        var first = new JoinAttempt(1);
        CharacterSession? session = null;
        sessions.Join(first, "t", (s, _) => session = s);
        link.Tick(1);
        Assert.NotNull(session);
        Assert.Equal((api.Account, 200), (session.Account, session.StashSlots));
        Assert.Equal([HeldBackReason.UnknownItem, HeldBackReason.UnknownItem, HeldBackReason.Wrong], session.HeldBack.Select(h => h.Reason));
        Assert.Single(problems);
        sessions.Enter(session, new object());
        var stash = world.FindCharacter(session.Character).Stash;
        Assert.True(world.Take(session.Character, stash.Items[3].Id).Ok);

        // Another window: the answer still has the vest in the stash, and is too old.
        sessions.Join(new JoinAttempt(2), "t", (s, _) => Assert.Same(session, s));
        link.Tick(1.1);
        Assert.NotSame(first, session.Client);
        Assert.Same(stash, world.FindCharacter(session.Character).Stash);
        Assert.True(stash.Items[3].IsEmpty);
        Assert.Empty(world.FindProblems());

        // It leaves: everything goes with it.
        sessions.ClientGone(session.Client);
        sessions.BodyGone(session, null);
        sessions.Tick(2);
        Assert.Null(world.FindCharacter(session.Character));
        Assert.Empty(world.FindProblems());
    }

    [Fact]
    public void TheJournal_NamesTheAccountAndTheSlot()
    {
        var world = World();
        var vest = Item(Vest, 1, 20);
        Enter(world, 200, At(7, vest));
        world.Take(Alice, vest.Id, autoEquip: false);
        var entry = JournalEntries.Of(Assert.Single(_journal), world).item;
        Assert.Equal((ItemReasons.Move, ItemOwners.Stash, Account.ToString(), "", 7, 20),
            (entry.reason, entry.before.owner, entry.before.ownerId, entry.before.container, entry.before.slot, entry.before.durability));
        Assert.Equal((ItemOwners.Character, Alice.ToString(), ItemContainers.Backpack), (entry.after.owner, entry.after.ownerId, entry.after.container));
    }

    private static int Units(CharacterStash stash, int item) =>
        Enumerable.Range(0, stash.Items.SlotCount).Where(s => !stash.Items[s].IsEmpty && stash.Items[s].Item == item).Sum(s => stash.Items[s].Quantity);

    private sealed class ListJournal(List<ItemChange> into) : IItemJournal
    {
        public void Append(IReadOnlyList<ItemChange> changes) => into.AddRange(changes);
    }

    /// <summary>An API that stores everything and always gives the same character.</summary>
    private sealed class OneCharacter : ISaveApi
    {
        public Guid Account { get; } = Guid.NewGuid();

        public RedeemTicketResponse Answer { get; }

        public OneCharacter() => Answer = new RedeemTicketResponse
        {
            accountId = Account.ToString(), characterId = Guid.NewGuid().ToString(), characterName = "x", items = [], stashSlots = 200,
        };

        public void StartRun(StartRunRequest request, Action<ApiAnswer<StartRunResponse>> answer) =>
            answer(new ApiAnswer<StartRunResponse>(201, new StartRunResponse { runId = Guid.NewGuid().ToString(), reasons = RunService.ExtraReasons }));

        public void SendJournal(string runId, JournalRequest request, Action<ApiAnswer<JournalResponse>> answer) =>
            answer(new ApiAnswer<JournalResponse>(200, new JournalResponse { lastSeq = request.firstSeq + request.entries.Length - 1, code = "" }));

        public void Redeem(string runId, RedeemTicketRequest request, Action<ApiAnswer<RedeemTicketResponse>> answer) =>
            answer(new ApiAnswer<RedeemTicketResponse>(200, Answer));
    }
}
#endif
