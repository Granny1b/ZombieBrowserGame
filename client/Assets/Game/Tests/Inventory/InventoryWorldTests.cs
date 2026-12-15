using System;
using System.Linq;
using Game.Inventory.Server;
using NUnit.Framework;
using static Game.Inventory.Tests.Fixture;

namespace Game.Inventory.Tests
{
    /// <summary>Each operation of <see cref="InventoryWorld"/> (ADR 007 I2-I6).</summary>
    public sealed class InventoryWorldTests
    {
        private InventoryWorld _world;
        private MirrorJournal _journal;
        private CharacterInventory _alice;

        [SetUp]
        public void SetUp()
        {
            _world = World(out _journal);
            _alice = _world.AddCharacter(Alice);
            _world.AddCharacter(Bob);
        }

        [TearDown]
        public void TearDown() => AssertSound(_world, _journal);

        private void AssertRefused(InventoryError expected, Func<InventoryResult> operation)
        {
            var before = Snapshot(_world);
            var result = operation();
            Assert.That(result.Error, Is.EqualTo(expected));
            Assert.That(result.Changes, Is.Empty);
            Assert.That(Snapshot(_world), Is.EqualTo(before), "a refused operation changes nothing");
        }

        private static void AssertOk(InventoryResult result, int amount)
        {
            Assert.That(result.Error, Is.EqualTo(InventoryError.None));
            Assert.That(result.Amount, Is.EqualTo(amount));
        }

        private void WearLargePack() => AssertOk(_world.Pickup(Alice, _world.Put("backpack.large")), 1);

        // ------------------------------------------------------------------ pickup

        [Test]
        public void Pickup_WearsAnItemWhoseSlotIsEmpty_AndKeepsItsId()
        {
            var rifle = _world.Put("weapon.ar", loaded: 20);
            var result = _world.Pickup(Alice, rifle);

            AssertOk(result, 1);
            Assert.That(result.Item, Is.EqualTo(rifle));
            Assert.That(_world.PlaceOf(rifle), Is.EqualTo(_alice.Equipment.Slot(EquipSlot.Primary)));
            Assert.That(_world.Find(rifle).LoadedRounds, Is.EqualTo(20));
            Assert.That(result.Changes.Single().FromOwner, Is.EqualTo(ItemOwner.World));
            Assert.That(result.Changes.Single().ToOwner, Is.EqualTo(ItemOwner.Character(Alice)));
        }

        [Test]
        public void Pickup_SecondLongGun_GoesInSecondary_AndThirdInTheBackpack()
        {
            WearLargePack();
            var guns = Enumerable.Range(0, 3).Select(_ => _world.Put("weapon.ar")).ToArray();
            foreach (var gun in guns)
            {
                AssertOk(_world.Pickup(Alice, gun), 1);
            }

            Assert.That(_world.PlaceOf(guns[1]), Is.EqualTo(_alice.Equipment.Slot(EquipSlot.Secondary)));
            Assert.That(_world.PlaceOf(guns[2]), Is.EqualTo(_alice.Backpack.Slot(0)));
        }

        [Test]
        public void Pickup_WithoutAutoEquip_GoesInTheBackpack()
        {
            var axe = _world.Put("weapon.axe");
            AssertOk(_world.Pickup(Alice, axe, autoEquip: false), 1);
            Assert.That(_world.PlaceOf(axe), Is.EqualTo(_alice.Backpack.Slot(0)));
        }

        [Test]
        public void Pickup_FillsStacksFirst_ThenAFreeSlot()
        {
            var have = _world.Give(Alice, "ammo.556", 50);
            var found = _world.Put("ammo.556", 40);
            AssertOk(_world.Pickup(Alice, found), 40);

            Assert.That(_world.Find(have).Quantity, Is.EqualTo(60));
            Assert.That(_world.Find(found).Quantity, Is.EqualTo(30), "the rest keeps the id of the found stack");
            Assert.That(_world.PlaceOf(found), Is.EqualTo(_alice.Backpack.Slot(1)));
        }

        [Test]
        public void Pickup_WhenSlotsAreFull_TakesWhatFits_AndLeavesTheRest()
        {
            var have = _world.Give(Alice, "ammo.556", 50);
            for (var i = 1; i < BaseSlots; i++)
            {
                _world.Give(Alice, "med.bandage");
            }

            var found = _world.Put("ammo.556", 40);
            AssertOk(_world.Pickup(Alice, found), 10);
            Assert.That(_world.Find(have).Quantity, Is.EqualTo(60));
            Assert.That(_world.Find(found).Quantity, Is.EqualTo(30));
            Assert.That(_world.PlaceOf(found).Container, Is.EqualTo(_world.Ground.Id));

            AssertRefused(InventoryError.NoSpace, () => _world.Pickup(Alice, found));
        }

        [Test]
        public void Pickup_AboveTheWeightLimit_TakesTheRoundsThatFit()
        {
            _world.Give(Alice, "misc.anvil"); // 9000 of 10000 g
            _world.Give(Alice, "weapon.pistol"); // 9900
            var found = _world.Put("ammo.556", 40);
            AssertOk(_world.Pickup(Alice, found), 8); // 8 x 12 g = 96 g
            Assert.That(_world.Find(found).Quantity, Is.EqualTo(32));

            AssertRefused(InventoryError.TooHeavy, () => _world.Pickup(Alice, found));
            AssertRefused(InventoryError.TooHeavy, () => _world.Pickup(Alice, found, 1));
        }

        [Test]
        public void Pickup_CountsTheRoundsInAWeapon()
        {
            _world.Give(Alice, "misc.anvil");
            var pistol = _world.Put("weapon.pistol", loaded: 15); // 900 + 120 g
            AssertRefused(InventoryError.TooHeavy, () => _world.Pickup(Alice, pistol));
            AssertOk(_world.SetLoadedRounds(pistol, 12), 3); // 996 g
            AssertOk(_world.Pickup(Alice, pistol), 1);
        }

        [Test]
        public void Pickup_ABackpackCountsItsOwnCarryBonus()
        {
            _world.Give(Alice, "misc.anvil");
            _world.Give(Alice, "weapon.pistol"); // 9900 g: no room for 1500 g without the pack's own 12000 g
            WearLargePack();
            Assert.That(_alice.LimitGrams, Is.EqualTo(BaseGrams + 12000));
            Assert.That(_alice.UsableSlots, Is.EqualTo(BaseSlots + 8));
        }

        [Test]
        public void TwoPlayersGrabTheSameItem_OnlyTheFirstGetsIt()
        {
            var axe = _world.Put("weapon.axe");
            AssertOk(_world.Pickup(Alice, axe), 1);
            AssertRefused(InventoryError.NotYours, () => _world.Pickup(Bob, axe));

            // A stack that was merged away no longer exists at all.
            _world.Give(Alice, "ammo.556", 10);
            var rounds = _world.Put("ammo.556", 10);
            AssertOk(_world.Pickup(Alice, rounds), 10);
            AssertRefused(InventoryError.ItemGone, () => _world.Pickup(Bob, rounds));
        }

        // ------------------------------------------------------------------ drop

        [Test]
        public void Drop_PutsItemsOnTheGround_AndPartOfAStackGetsANewId()
        {
            var rounds = _world.Give(Alice, "ammo.556", 50);
            var part = _world.Drop(Alice, rounds, 20);
            AssertOk(part, 20);
            Assert.That(part.Item, Is.Not.EqualTo(rounds));
            Assert.That(_world.Find(part.Item).Quantity, Is.EqualTo(20));
            Assert.That(_world.Find(rounds).Quantity, Is.EqualTo(30));
            Assert.That(part.Changes.Single(c => c.Created).Related, Is.EqualTo(rounds));

            var rest = _world.Drop(Alice, rounds);
            AssertOk(rest, 30);
            Assert.That(rest.Item, Is.EqualTo(rounds));
            Assert.That(_alice.Backpack.IsEmpty, Is.True);
        }

        [Test]
        public void Drop_SomebodyElsesItem_IsRefused()
        {
            var axe = _world.Give(Bob, "weapon.axe");
            AssertRefused(InventoryError.NotYours, () => _world.Drop(Alice, axe));
            var onTheGround = _world.Put("weapon.axe");
            AssertRefused(InventoryError.NotYours, () => _world.Drop(Alice, onTheGround));
        }

        // ------------------------------------------------------------------ move, merge, swap, split

        [Test]
        public void Move_PartOfAStack_Splits_AndOntoAStack_Merges()
        {
            var rounds = _world.Give(Alice, "ammo.556", 50);
            var split = _world.Move(Alice, rounds, _alice.Backpack.Slot(3), 20);
            AssertOk(split, 20);
            Assert.That(_world.PlaceOf(split.Item), Is.EqualTo(_alice.Backpack.Slot(3)));

            var merge = _world.Move(Alice, split.Item, _alice.Backpack.Slot(0));
            AssertOk(merge, 20);
            Assert.That(merge.Item, Is.EqualTo(rounds), "the target keeps its id");
            Assert.That(_world.Find(rounds).Quantity, Is.EqualTo(50));
            Assert.That(_world.TryFind(split.Item, out _, out _), Is.False, "the emptied stack is gone");
            Assert.That(merge.Changes.Single(c => c.Destroyed).Related, Is.EqualTo(rounds));
        }

        [Test]
        public void Move_OntoAStackWithLessRoom_FillsIt()
        {
            var a = _world.Give(Alice, "ammo.556", 50);
            var b = _world.Give(Alice, "ammo.556", 40);
            AssertOk(_world.Move(Alice, b, _world.PlaceOf(a)), 10);
            Assert.That(_world.Find(a).Quantity, Is.EqualTo(60));
            Assert.That(_world.Find(b).Quantity, Is.EqualTo(30));
            AssertRefused(InventoryError.StackFull, () => _world.Move(Alice, b, _world.PlaceOf(a)));
        }

        [Test]
        public void Move_OntoAnotherItem_Swaps()
        {
            var rounds = _world.Give(Alice, "ammo.556", 50);
            var bandage = _world.Give(Alice, "med.bandage", 2);
            AssertRefused(InventoryError.SlotOccupied, () => _world.Move(Alice, rounds, _alice.Backpack.Slot(1), 10));
            AssertOk(_world.Move(Alice, rounds, _alice.Backpack.Slot(1)), 50);
            Assert.That(_world.PlaceOf(rounds), Is.EqualTo(_alice.Backpack.Slot(1)));
            Assert.That(_world.PlaceOf(bandage), Is.EqualTo(_alice.Backpack.Slot(0)));
        }

        [Test]
        public void Move_ToAndFromACrate()
        {
            var crate = _world.AddCrate(3);
            var rounds = _world.Put("ammo.556", 30, into: crate);
            AssertOk(_world.Move(Alice, rounds, _alice.Backpack.Slot(2)), 30);
            AssertOk(_world.Move(Alice, rounds, crate.Slot(1)), 30);
            AssertOk(_world.Pickup(Bob, rounds), 30);
            AssertRefused(InventoryError.NotYours, () => _world.Move(Alice, rounds, crate.Slot(1)));
        }

        [Test]
        public void Move_RefusesBadTargets()
        {
            var rounds = _world.Give(Alice, "ammo.556", 50);
            var bob = _world.FindCharacter(Bob);
            AssertRefused(InventoryError.NotYours, () => _world.Move(Alice, rounds, bob.Backpack.Slot(0)));
            AssertRefused(InventoryError.UnknownContainer, () => _world.Move(Alice, rounds, new SlotAddress(999, 0)));
            AssertRefused(InventoryError.InvalidSlot, () => _world.Move(Alice, rounds, _alice.Backpack.Slot(-1)));
            AssertRefused(InventoryError.InvalidSlot, () => _world.Move(Alice, rounds, _alice.Backpack.Slot(BaseSlots)));
            AssertRefused(InventoryError.InvalidSlot, () => _world.Move(Alice, rounds, _alice.Backpack.Slot(int.MaxValue)));
            AssertRefused(InventoryError.InvalidSlot, () => _world.Move(Alice, rounds, _world.Ground.Slot(0)));
            AssertRefused(InventoryError.NothingToDo, () => _world.Move(Alice, rounds, _world.PlaceOf(rounds)));
            AssertRefused(InventoryError.InvalidAmount, () => _world.Move(Alice, rounds, _alice.Backpack.Slot(1), 0));
            AssertRefused(InventoryError.InvalidAmount, () => _world.Move(Alice, rounds, _alice.Backpack.Slot(1), -5));
            AssertRefused(InventoryError.ItemGone, () => _world.Move(Alice, Guid.NewGuid(), _alice.Backpack.Slot(1)));
            AssertRefused(InventoryError.UnknownCharacter, () => _world.Move(Guid.NewGuid(), rounds, _alice.Backpack.Slot(1)));
            AssertRefused(InventoryError.WrongSlot,
                () => _world.Move(Alice, rounds, _alice.Equipment.Slot(EquipSlot.Primary)));
        }

        [Test]
        public void Move_AHeavyItemFromACrate_RespectsTheLimit()
        {
            var crate = _world.AddCrate(2);
            _world.Give(Alice, "misc.anvil");
            var second = _world.Put("misc.anvil", into: crate);
            AssertRefused(InventoryError.TooHeavy, () => _world.Move(Alice, second, _alice.Backpack.Slot(1)));
            AssertOk(_world.Move(Alice, second, _alice.Backpack.Slot(0)), 1); // a swap weighs the same
        }

        [Test]
        public void Split_UsesTheFirstFreeSlot()
        {
            var rounds = _world.Give(Alice, "ammo.556", 50);
            AssertRefused(InventoryError.InvalidAmount, () => _world.Split(Alice, rounds, 0));
            AssertRefused(InventoryError.InvalidAmount, () => _world.Split(Alice, rounds, 50));
            for (var i = 1; i < BaseSlots; i++)
            {
                AssertOk(_world.Split(Alice, rounds, 10), 10);
            }

            AssertRefused(InventoryError.NoSpace, () => _world.Split(Alice, rounds, 10));
            Assert.That(_world.Find(rounds).Quantity, Is.EqualTo(20));
        }

        // ------------------------------------------------------------------ equipment and backpacks

        [Test]
        public void Equip_SwapsWithWhatIsWorn()
        {
            var worn = _world.Put("weapon.axe");
            AssertOk(_world.Pickup(Alice, worn), 1);
            var other = _world.Give(Alice, "weapon.axe");
            AssertOk(_world.Equip(Alice, other), 1);
            Assert.That(_world.PlaceOf(other), Is.EqualTo(_alice.Equipment.Slot(EquipSlot.Melee)));
            Assert.That(_world.PlaceOf(worn), Is.EqualTo(_alice.Backpack.Slot(0)));

            AssertRefused(InventoryError.NothingToDo, () => _world.Equip(Alice, other));
            var anvil = _world.Give(Bob, "misc.anvil");
            AssertRefused(InventoryError.WrongSlot, () => _world.Equip(Bob, anvil));
        }

        [Test]
        public void Equip_ARifleInTheWrongSlot_IsRefused()
        {
            var rifle = _world.Give(Alice, "weapon.ar");
            foreach (var slot in new[] { EquipSlot.Sidearm, EquipSlot.Melee, EquipSlot.Armor, EquipSlot.Helmet, EquipSlot.Backpack })
            {
                AssertRefused(InventoryError.WrongSlot, () => _world.Move(Alice, rifle, _alice.Equipment.Slot(slot)));
            }
        }

        [Test]
        public void SmallerBackpack_MovesItemsTogether_WhenTheyFit()
        {
            WearLargePack();
            var rounds = _world.Put("ammo.556", 10);
            AssertOk(_world.Move(Alice, rounds, _alice.Backpack.Slot(11)), 10);
            var small = _world.Give(Alice, "backpack.small");
            AssertOk(_world.Equip(Alice, small), 1);

            Assert.That(_alice.UsableSlots, Is.EqualTo(BaseSlots + 2));
            Assert.That(_world.PlaceOf(rounds).Slot, Is.LessThan(_alice.UsableSlots));
        }

        [Test]
        public void TakingOffABackpack_IsRefused_WhenTheSlotsOrTheWeightDoNotFit()
        {
            WearLargePack();
            var pack = _alice.Equipment[(int)EquipSlot.Backpack].Id;
            for (var i = 0; i < BaseSlots + 1; i++)
            {
                _world.Give(Alice, "med.bandage");
            }

            AssertRefused(InventoryError.NoSpace, () => _world.Drop(Alice, pack));
            AssertOk(_world.Drop(Alice, _alice.Backpack[0].Id), 1);
            AssertOk(_world.Drop(Alice, pack), 1);

            AssertOk(_world.Pickup(Alice, pack), 1);
            AssertOk(_world.Drop(Alice, _alice.Backpack[0].Id), 1);
            AssertOk(_world.Drop(Alice, _alice.Backpack[1].Id), 1);
            _world.Give(Alice, "misc.anvil");
            _world.Give(Alice, "weapon.axe"); // 11500 g + pack: too much without the pack's bonus
            AssertRefused(InventoryError.TooHeavy, () => _world.Drop(Alice, pack));
        }

        [Test]
        public void ADroppedBackpack_IsEmpty()
        {
            WearLargePack();
            _world.Give(Alice, "ammo.556", 30);
            var pack = _alice.Equipment[(int)EquipSlot.Backpack].Id;
            AssertOk(_world.Drop(Alice, pack), 1);
            Assert.That(_alice.CountInBackpack(Item("ammo.556")), Is.EqualTo(30));
        }

        // ------------------------------------------------------------------ ammo

        [Test]
        public void Load_TakesTheSmallestStackFirst()
        {
            var rifle = _world.Put("weapon.ar", loaded: 5);
            AssertOk(_world.Pickup(Alice, rifle), 1);
            var large = _world.Give(Alice, "ammo.556", 50);
            var small = _world.Give(Alice, "ammo.556", 10);
            AssertOk(_world.Load(Alice, rifle, Item("ammo.556"), 25), 25);

            Assert.That(_world.Find(rifle).LoadedRounds, Is.EqualTo(30));
            Assert.That(_world.TryFind(small, out _, out _), Is.False);
            Assert.That(_world.Find(large).Quantity, Is.EqualTo(35));
            AssertRefused(InventoryError.MagazineFull, () => _world.Load(Alice, rifle, Item("ammo.556"), 1));
        }

        [Test]
        public void Load_NeverTakesMoreThanThereIs()
        {
            var rifle = _world.Put("weapon.ar");
            AssertOk(_world.Pickup(Alice, rifle), 1);
            AssertRefused(InventoryError.NoAmmo, () => _world.Load(Alice, rifle, Item("ammo.556"), 30));
            AssertRefused(InventoryError.WrongAmmo, () => _world.Load(Alice, rifle, Item("ammo.9mm"), 30));
            AssertRefused(InventoryError.WrongAmmo, () => _world.Load(Alice, rifle, -1, 30));
            _world.Give(Alice, "ammo.556", 12);
            AssertOk(_world.Load(Alice, rifle, Item("ammo.556"), InventoryWorld.All), 12);
            Assert.That(_alice.Backpack.IsEmpty, Is.True);
        }

        [Test]
        public void Load_AnotherAmmo_ReturnsTheOldRounds_OrDoesNothing()
        {
            var rifle = _world.Put("weapon.ar", loaded: 20);
            AssertOk(_world.Pickup(Alice, rifle), 1);
            var ap = _world.Give(Alice, "ammo.556_ap", 40);
            for (var i = 1; i < BaseSlots; i++)
            {
                _world.Give(Alice, "med.bandage");
            }

            AssertRefused(InventoryError.NoSpace, () => _world.Load(Alice, rifle, Item("ammo.556_ap"), 30));
            AssertOk(_world.Drop(Alice, ap, 10), 10); // exactly one magazine left: its slot becomes free
            AssertOk(_world.Load(Alice, rifle, Item("ammo.556_ap"), 30), 30);
            Assert.That(_world.Find(rifle).LoadedAmmo, Is.EqualTo(Item("ammo.556_ap")));
            Assert.That(_alice.CountInBackpack(Item("ammo.556")), Is.EqualTo(20));
        }

        [Test]
        public void Unload_AndFire()
        {
            var rifle = _world.Put("weapon.ar", loaded: 30);
            AssertOk(_world.Pickup(Alice, rifle), 1);
            AssertOk(_world.SetLoadedRounds(rifle, 22), 8);
            AssertOk(_world.SetLoadedRounds(rifle, 22), 0);
            AssertRefused(InventoryError.InvalidAmount, () => _world.SetLoadedRounds(rifle, 23));
            AssertRefused(InventoryError.InvalidAmount, () => _world.SetLoadedRounds(rifle, -1));
            AssertOk(_world.Unload(Alice, rifle), 22);
            Assert.That(_alice.CountInBackpack(Item("ammo.556")), Is.EqualTo(22));
            AssertRefused(InventoryError.NothingToDo, () => _world.Unload(Alice, rifle));
            Assert.That(_journal.Units[Item("ammo.556")], Is.EqualTo(22));
        }

        [Test]
        public void Use_AndWear()
        {
            var bandages = _world.Give(Alice, "med.bandage", 2);
            AssertRefused(InventoryError.InvalidAmount, () => _world.Use(Alice, bandages, 3));
            AssertOk(_world.Use(Alice, bandages), 1);
            AssertOk(_world.Use(Alice, bandages), 1);
            AssertRefused(InventoryError.ItemGone, () => _world.Use(Alice, bandages));

            var vest = _world.Put("armor.vest");
            AssertRefused(InventoryError.NotYours, () => _world.Use(Alice, vest));
            AssertOk(_world.Pickup(Alice, vest), 1);
            AssertRefused(InventoryError.NotUsable, () => _world.Use(Alice, vest));
            AssertOk(_world.Wear(vest, 70), 70);
            AssertOk(_world.Wear(vest, 70), 30);
            AssertRefused(InventoryError.NothingToDo, () => _world.Wear(vest, 1));
        }

        // ------------------------------------------------------------------ server events

        [Test]
        public void Spawn_IsAllOrNothing()
        {
            var crate = _world.AddCrate(2);
            AssertRefused(InventoryError.NoSpace,
                () => _world.Spawn(crate.Id, new[] { new ItemSpec(Item("weapon.axe")), new ItemSpec(Item("ammo.556"), 61) }));
            AssertOk(_world.Spawn(crate.Id, new[] { new ItemSpec(Item("ammo.556"), 61) }), 61);
            Assert.That(new[] { crate[0].Quantity, crate[1].Quantity }, Is.EqualTo(new[] { 60, 1 }));
            AssertRefused(InventoryError.InvalidAmount, () => _world.Spawn(_world.Ground.Id, new[] { new ItemSpec(99) }));
            AssertRefused(InventoryError.InvalidAmount,
                () => _world.Spawn(_world.Ground.Id, new[] { new ItemSpec(Item("weapon.ar"), 1, 31) }));
            AssertRefused(InventoryError.UnknownContainer,
                () => _world.Spawn(_alice.Backpack.Id, new[] { new ItemSpec(Item("weapon.axe")) }));
        }

        [Test]
        public void Refill_JoinsStacks_PlacesWhatFits_AndLeavesTheRestOut()
        {
            var crate = _world.AddCrate(2);
            AssertOk(_world.Refill(crate.Id, new[]
            {
                new ItemSpec(Item("ammo.556"), 50), new ItemSpec(Item("ammo.556"), 25), new ItemSpec(Item("weapon.axe")),
                new ItemSpec(Item("ammo.556"), 70),
            }), 120);
            Assert.That(new[] { crate[0].Quantity, crate[1].Quantity }, Is.EqualTo(new[] { 60, 60 }));
            Assert.That(_journal.Units[Item("ammo.556")], Is.EqualTo(120));
            Assert.That(_journal.Units.ContainsKey(Item("weapon.axe")), Is.False, "never existed");
            AssertOk(_world.Refill(crate.Id, new[] { new ItemSpec(Item("weapon.axe")) }), 0);

            var ground = _world.Ground;
            AssertOk(_world.Refill(ground.Id, new[] { new ItemSpec(Item("ammo.556"), 5), new ItemSpec(Item("ammo.556"), 5) }), 10);
            Assert.That(Enumerable.Range(0, ground.SlotCount).Count(s => !ground[s].IsEmpty), Is.EqualTo(2), "two heaps on the ground");

            var other = _world.AddCrate(2);
            AssertRefused(InventoryError.InvalidAmount,
                () => _world.Refill(other.Id, new[] { new ItemSpec(Item("weapon.axe")), new ItemSpec(Item("ammo.556"), 0) }));
            AssertRefused(InventoryError.InvalidAmount, () => _world.Refill(other.Id, new[] { new ItemSpec(99) }));
            AssertRefused(InventoryError.UnknownContainer,
                () => _world.Refill(_alice.Backpack.Id, new[] { new ItemSpec(Item("weapon.axe")) }));
        }

        [Test]
        public void StarterKit_IsWornAndLoaded()
        {
            var kit = new[]
            {
                new ItemSpec(Item("weapon.axe")), new ItemSpec(Item("weapon.pistol"), 1, 15), new ItemSpec(Item("ammo.9mm"), 15),
            };
            Assert.That(_world.GiveKit(Alice, kit).Ok, Is.True);
            Assert.That(_alice.Equipment[(int)EquipSlot.Sidearm].LoadedRounds, Is.EqualTo(15));
            Assert.That(_alice.Equipment[(int)EquipSlot.Melee].IsEmpty, Is.False);
            Assert.That(_alice.CountInBackpack(Item("ammo.9mm")), Is.EqualTo(15));
            Assert.That(_journal.Units[Item("ammo.9mm")], Is.EqualTo(30));
        }

        [Test]
        public void Death_MovesEverythingToABody_ThatOthersCanLoot_AndThatExpires()
        {
            WearLargePack();
            var rifle = _world.Put("weapon.ar", loaded: 12);
            AssertOk(_world.Pickup(Alice, rifle), 1);
            var rounds = _world.Give(Alice, "ammo.556", 40);
            AssertOk(_world.Move(Alice, rounds, _alice.Backpack.Slot(9)), 40);
            Assert.That(_world.RemoveCharacter(Alice), Is.False, "never with items");

            Assert.That(_world.MoveToBody(Alice, out var body).Ok, Is.True);
            Assert.That(_alice.Equipment.IsEmpty && _alice.Backpack.IsEmpty, Is.True);
            Assert.That(_world.PlaceOf(rifle), Is.EqualTo(body.Slot(EquipSlot.Primary)));
            Assert.That(_world.PlaceOf(rounds), Is.EqualTo(body.Slot(CarryRules.EquipSlotCount + 9)));
            Assert.That(_journal.All.Where(c => c.Reason == ItemChangeReason.Death).All(c => c.IsAudited), Is.True);

            AssertOk(_world.Pickup(Bob, rifle), 1);
            Assert.That(_world.RemoveCharacter(Alice), Is.True);
            Assert.That(_world.RemoveContainer(body.Id).Ok, Is.True);
            Assert.That(_world.FindContainer(body.Id), Is.Null);
            Assert.That(_world.TryFind(rounds, out _, out _), Is.False);
            AssertRefused(InventoryError.UnknownContainer, () => _world.RemoveContainer(body.Id));
            AssertRefused(InventoryError.UnknownContainer, () => _world.RemoveContainer(_world.Ground.Id));
        }

        [Test]
        public void Expire_OnlyTakesWorldItems()
        {
            var axe = _world.Put("weapon.axe");
            var mine = _world.Give(Alice, "weapon.axe");
            AssertRefused(InventoryError.NotYours, () => _world.Expire(mine));
            AssertOk(_world.Expire(axe), 1);
            AssertRefused(InventoryError.ItemGone, () => _world.Expire(axe));
        }

        [Test]
        public void OnlyASlotChangeOfTheSameOwner_IsNotAudited()
        {
            var rounds = _world.Give(Alice, "ammo.556", 50);
            Assert.That(_world.Move(Alice, rounds, _alice.Backpack.Slot(2)).Changes.Single().IsAudited, Is.False);

            // Rounds go from the world to Alice although neither stack changes owner.
            var found = _world.Put("ammo.556", 20);
            var pickup = _world.Pickup(Alice, found, 5);
            Assert.That(pickup.Changes, Has.Count.EqualTo(2));
            Assert.That(pickup.Changes.All(c => c.IsAudited), Is.True);
        }

        // ------------------------------------------------------------------ the safety net

        [Test]
        public void ABuggyOperation_IsUndone()
        {
            var world = World(out var journal);
            world.AddCharacter(Alice);
            var rounds = world.Put("ammo.556", 50);
            var axe = world.Put("weapon.axe");
            var from = world.PlaceOf(rounds);
            var crate = world.AddCrate(2);
            var stack = world.Find(rounds);
            var buggy = new Func<InventoryTransaction, InventoryError>[]
            {
                tx => Write(tx, crate.Slot(0), stack), // in two places
                tx => Write(tx, crate.Slot(0), new ItemInstance(tx.Mint(), stack.Item, 5)), // from nothing
                tx => Write(tx, from, default), // lost
                tx => Write(tx, from, stack.WithQuantity(51)), // one round more
                tx => Write(tx, from, stack.WithQuantity(0)),
                tx => Write(tx, from, stack.WithQuantity(-1)),
                tx => // moved, but under an id nobody created
                {
                    tx.Set(from, default);
                    return Write(tx, crate.Slot(0), new ItemInstance(CountingIds.Of(777), stack.Item, 50));
                },
                tx => // two items trade their types
                {
                    tx.Set(from, new ItemInstance(rounds, Item("weapon.axe"), 1));
                    return Write(tx, world.PlaceOf(axe), new ItemInstance(axe, stack.Item, 50));
                },
            };

            var before = Snapshot(world);
            for (var i = 0; i < buggy.Length; i++)
            {
                Assert.That(world.Run(ItemChangeReason.Move, buggy[i]).Error, Is.EqualTo(InventoryError.Internal), $"bug {i}");
                Assert.That(Snapshot(world), Is.EqualTo(before), $"bug {i}");
                Assert.That(world.FindProblems(), Is.Empty, $"bug {i}");
            }

            Assert.That(world.InternalErrors, Is.EqualTo(buggy.Length));
            Assert.That(journal.All, Has.Count.EqualTo(2));
        }

        private static InventoryError Write(InventoryTransaction tx, SlotAddress at, ItemInstance item)
        {
            tx.Set(at, item);
            return InventoryError.None;
        }

        [Test]
        public void WhenTheJournalFails_NothingHappens()
        {
            var rounds = _world.Give(Alice, "ammo.556", 50);
            var before = Snapshot(_world);
            _journal.Fails = true;
            Assert.Throws<InvalidOperationException>(() => _world.Drop(Alice, rounds, 20));
            Assert.Throws<InvalidOperationException>(() => _world.MoveToBody(Alice, out _));
            Assert.That(Snapshot(_world), Is.EqualTo(before));
            _journal.Fails = false;
            AssertOk(_world.Drop(Alice, rounds, 20), 20);
        }

        [Test]
        public void OverALoweredLimit_ACharacterCanStillGetLighter_ButNotHeavier()
        {
            var rounds = _world.Give(Alice, "ammo.556", 30);
            var anvil = _world.Give(Alice, "misc.anvil");
            var bandage = _world.Give(Alice, "med.bandage");
            var axe = _world.Put("weapon.axe");
            _world.Carry = new CarrySettings(2, 5000);

            Assert.That(_alice.CarriedGrams, Is.GreaterThan(_alice.LimitGrams));
            Assert.That(_world.PlaceOf(bandage).Slot, Is.EqualTo(_alice.UsableSlots), "one item too many");
            AssertRefused(InventoryError.TooHeavy, () => _world.Pickup(Alice, axe));
            AssertRefused(InventoryError.NoSpace, () => _world.Split(Alice, rounds, 10));
            AssertOk(_world.Move(Alice, rounds, _world.PlaceOf(anvil)), 30);
            AssertOk(_world.Drop(Alice, rounds, 10), 10);
            AssertOk(_world.Drop(Alice, anvil), 1);
            Assert.That(_world.PlaceOf(bandage).Slot, Is.LessThan(_alice.UsableSlots), "moved to the slot that came free");
        }

        [Test]
        public void OverALoweredSlotLimit_OneForOneSwapsStillWork_ButNothingIsAdded()
        {
            var worn = _world.Put("weapon.axe");
            AssertOk(_world.Pickup(Alice, worn), 1);
            var bandage = _world.Give(Alice, "med.bandage");
            var rounds = _world.Give(Alice, "ammo.556", 30);
            var spare = _world.Give(Alice, "weapon.axe");
            _world.Carry = new CarrySettings(2, BaseGrams);
            Assert.That(_world.PlaceOf(spare).Slot, Is.EqualTo(_alice.UsableSlots), "one item too many");

            AssertOk(_world.Equip(Alice, spare), 1);
            Assert.That(_world.PlaceOf(spare), Is.EqualTo(_alice.Equipment.Slot(EquipSlot.Melee)));
            Assert.That(_world.PlaceOf(worn), Is.EqualTo(_alice.Backpack.Slot(2)));
            AssertOk(_world.Move(Alice, worn, _world.PlaceOf(bandage)), 1);
            Assert.That(_world.PlaceOf(bandage), Is.EqualTo(_alice.Backpack.Slot(2)));

            AssertRefused(InventoryError.NoSpace, () => _world.Split(Alice, rounds, 10));
            var more = _world.Put("ammo.9mm", 10);
            AssertRefused(InventoryError.NoSpace, () => _world.Pickup(Alice, more));
            AssertOk(_world.Drop(Alice, rounds), 30);
            Assert.That(_world.PlaceOf(bandage).Slot, Is.LessThan(2), "moved to the slot that came free");
        }
    }
}
