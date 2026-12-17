using System;
using System.Collections.Generic;
using System.Linq;
using Game.Inventory.Server;
using NUnit.Framework;
using static Game.Inventory.Tests.Fixture;

namespace Game.Inventory.Tests
{
    /// <summary><see cref="InventoryWorld.Trade"/>: two offers swapped in one operation, or nothing at all (ADR 021 T3, V1).</summary>
    public sealed class TradeWorldTests
    {
        private InventoryWorld _world;
        private MirrorJournal _journal;
        private CharacterInventory _alice;
        private CharacterInventory _bob;

        [SetUp]
        public void SetUp()
        {
            _world = World(out _journal);
            _alice = _world.AddCharacter(Alice);
            _bob = _world.AddCharacter(Bob);
        }

        [TearDown]
        public void TearDown() => AssertSound(_world, _journal);

        private List<ItemInstance> Offer(params Guid[] items) => items.Select(i => _world.Find(i)).ToList();

        private void AssertRefused(InventoryError expected, Func<InventoryResult> trade)
        {
            var before = Snapshot(_world);
            var written = _journal.All.Count;
            var result = trade();
            Assert.That(result.Error, Is.EqualTo(expected));
            Assert.That(result.Changes, Is.Empty);
            Assert.That(Snapshot(_world), Is.EqualTo(before), "a refused trade changes nothing");
            Assert.That(_journal.All, Has.Count.EqualTo(written), "and writes nothing");
        }

        [Test]
        public void BothOffers_ChangeHands_KeepTheirIds_AndAreOneEntry()
        {
            var pistol = _world.Give(Alice, "weapon.pistol", loaded: 7);
            var rounds = _world.Give(Alice, "ammo.9mm", 30);
            var vest = _world.Give(Bob, "armor.vest");
            var pistolBefore = _world.Find(pistol);
            var written = _journal.All.Count;

            var result = _world.Trade(Alice, Offer(pistol, rounds), Bob, Offer(vest));

            Assert.That(result.Ok, Is.True, result.ToString());
            Assert.That(_world.PlaceOf(pistol).Container, Is.EqualTo(_bob.Backpack.Id));
            Assert.That(_world.PlaceOf(rounds).Container, Is.EqualTo(_bob.Backpack.Id));
            Assert.That(_world.PlaceOf(vest), Is.EqualTo(_alice.Backpack.Slot(0)), "the first free slot");
            Assert.That(_world.Find(pistol), Is.EqualTo(pistolBefore), "unchanged: rounds, wear and id");
            Assert.That(_world.Find(rounds).Quantity, Is.EqualTo(30), "never merged into another stack");

            var changes = _journal.All.Skip(written).ToList();
            Assert.That(changes, Has.Count.EqualTo(3));
            Assert.That(changes.Select(c => c.Reason), Has.All.EqualTo(ItemChangeReason.Trade));
            Assert.That(changes.All(c => c.IsAudited && !c.FromOwner.Equals(c.ToOwner)), Is.True);
            Assert.That(changes.Select(c => c.Related), Is.EquivalentTo(changes.Select(c => c.ItemId)), "a ring: each names another");
            Assert.That(changes.All(c => c.Related != c.ItemId), Is.True);
        }

        [Test]
        public void APresent_GoesOneWay_AndNamesItself()
        {
            var axe = _world.Give(Alice, "weapon.axe");
            var result = _world.Trade(Alice, Offer(axe), Bob, Array.Empty<ItemInstance>());

            Assert.That(result.Ok, Is.True);
            Assert.That(_world.PlaceOf(axe).Container, Is.EqualTo(_bob.Backpack.Id));
            Assert.That(result.Changes.Single().Related, Is.EqualTo(axe));
        }

        [Test]
        public void ASlotGivenAway_MakesRoomForWhatComes()
        {
            var mine = Enumerable.Range(0, BaseSlots).Select(_ => _world.Give(Alice, "med.bandage")).ToArray();
            var theirs = _world.Give(Bob, "weapon.axe");

            Assert.That(_world.Trade(Alice, Offer(mine[2]), Bob, Offer(theirs)).Ok, Is.True);
            Assert.That(_world.PlaceOf(theirs), Is.EqualTo(_alice.Backpack.Slot(2)));
        }

        [Test]
        public void AnItemThatIsNotAsOffered_RefusesAll()
        {
            var rounds = _world.Give(Alice, "ammo.9mm", 30);
            var axe = _world.Give(Bob, "weapon.axe");
            var shown = _world.Find(rounds);
            Assert.That(_world.Split(Alice, rounds, 10).Ok, Is.True, "fewer than shown now");

            AssertRefused(InventoryError.ItemGone, () => _world.Trade(Alice, new[] { shown }, Bob, Offer(axe)));
        }

        [Test]
        public void AWornItem_OrAnotherOnesItem_OrOneThatIsGone_CannotBeOffered()
        {
            var vest = _world.Give(Alice, "armor.vest");
            var bobs = _world.Give(Bob, "weapon.axe");
            var crate = _world.AddCrate(2);
            var crated = _world.Put("ammo.556", 5, into: crate);
            Assert.That(_world.Equip(Alice, vest).Ok, Is.True);

            AssertRefused(InventoryError.ItemGone, () => _world.Trade(Alice, Offer(vest), Bob, Array.Empty<ItemInstance>()));
            AssertRefused(InventoryError.ItemGone, () => _world.Trade(Alice, Offer(bobs), Bob, Array.Empty<ItemInstance>()));
            AssertRefused(InventoryError.ItemGone, () => _world.Trade(Alice, Offer(crated), Bob, Array.Empty<ItemInstance>()));
            AssertRefused(InventoryError.ItemGone,
                () => _world.Trade(Alice, new[] { new ItemInstance(CountingIds.Of(4242), Item("weapon.axe"), 1) }, Bob, Array.Empty<ItemInstance>()));
        }

        [Test]
        public void NoRoom_RefusesAll_AndSaysWhose()
        {
            for (var i = 0; i < BaseSlots; i++)
            {
                _world.Give(Bob, "med.bandage");
            }

            var axe = _world.Give(Alice, "weapon.axe");
            AssertRefused(InventoryError.NoSpace, () => _world.Trade(Alice, Offer(axe), Bob, Array.Empty<ItemInstance>()));
            Assert.That(_world.RefusedFor, Is.EqualTo(Bob));
        }

        [Test]
        public void TooHeavy_RefusesAll_AndSaysWhose()
        {
            var anvil = _world.Give(Alice, "misc.anvil");
            _world.Give(Bob, "misc.anvil"); // 9 of 10 kg
            var pistol = _world.Give(Bob, "weapon.pistol");

            AssertRefused(InventoryError.TooHeavy, () => _world.Trade(Alice, Offer(anvil), Bob, Array.Empty<ItemInstance>()));
            Assert.That(_world.RefusedFor, Is.EqualTo(Bob));
            AssertRefused(InventoryError.TooHeavy, () => _world.Trade(Alice, Offer(anvil), Bob, Offer(pistol)));
            Assert.That(_world.RefusedFor, Is.EqualTo(Bob), "giving 0.9 kg back is not enough");
        }

        [Test]
        public void Nonsense_IsRefused()
        {
            var axe = _world.Give(Alice, "weapon.axe");
            var copy = _world.Find(axe);
            AssertRefused(InventoryError.NothingToDo, () => _world.Trade(Alice, Offer(axe), Alice, Array.Empty<ItemInstance>()));
            AssertRefused(InventoryError.NothingToDo, () => _world.Trade(Alice, Array.Empty<ItemInstance>(), Bob, null));
            AssertRefused(InventoryError.InvalidAmount, () => _world.Trade(Alice, new[] { copy, copy }, Bob, Array.Empty<ItemInstance>()));
            AssertRefused(InventoryError.InvalidAmount, () => _world.Trade(Alice, Offer(axe), Bob, new[] { copy }));
            AssertRefused(InventoryError.InvalidAmount, () => _world.Trade(Alice, new[] { default(ItemInstance) }, Bob, null));
            AssertRefused(InventoryError.UnknownCharacter, () => _world.Trade(Alice, Offer(axe), CountingIds.Of(99), null));
        }

        [Test]
        public void WhenTheJournalFails_NothingChangesHands()
        {
            var axe = _world.Give(Alice, "weapon.axe");
            var before = Snapshot(_world);
            _journal.Fails = true;
            Assert.Throws<InvalidOperationException>(() => _world.Trade(Alice, Offer(axe), Bob, null));
            Assert.That(Snapshot(_world), Is.EqualTo(before));
            _journal.Fails = false;
        }

        [Test]
        public void Preview_ChangesNothing_AndShowsWhatWouldLeave()
        {
            var axe = _world.Give(Alice, "weapon.axe");
            var before = Snapshot(_world);
            var preview = _world.Preview(w => w.Trade(Alice, Offer(axe), Bob, null));

            Assert.That(preview.Ok, Is.True);
            Assert.That(preview.Changes.Single().From.Container, Is.EqualTo(_alice.Backpack.Id));
            Assert.That(Snapshot(_world), Is.EqualTo(before));
        }
    }
}
