using System;
using System.Collections.Generic;
using System.Linq;
using Game.Inventory.Server;
using NUnit.Framework;
using static Game.Inventory.Tests.Fixture;

namespace Game.Inventory.Tests
{
    /// <summary>Parts on weapons (ADR 034): a part is an item or it is on a weapon, never both and never neither.</summary>
    public sealed class WeaponPartsTests
    {
        private const int Optic = 0, Muzzle = 1, Magazine = 3;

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
        public void TheBooksAreRight() => AssertSound(_world, _journal);

        private static int Number(string id) => Catalog[Item(id)].PartNumber;

        private static List<string> Refusals(InventoryResult result) =>
            result.Ok ? new List<string>() : new List<string> { result.Error.ToString() };

        [Test]
        public void FiveBytes_InAnyOrder_AndEqualOnlyWhenAllAre()
        {
            var parts = default(WeaponParts).With(4, 255).With(0, 7).With(2, 1);
            Assert.That(Enumerable.Range(0, 5).Select(p => parts[p]), Is.EqualTo(new[] { 7, 0, 1, 0, 255 }));
            Assert.That(new WeaponParts(parts.Packed), Is.EqualTo(parts));
            Assert.That(parts.With(2, 0), Is.EqualTo(default(WeaponParts).With(0, 7).With(4, 255)));
            Assert.That(parts.With(0, 0).With(2, 0).With(4, 0).IsEmpty);
            Assert.That(new WeaponParts(ulong.MaxValue), Is.EqualTo(new WeaponParts(0xffffffffffUL)));
            Assert.Throws<ArgumentOutOfRangeException>(() => parts.With(5, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => parts.With(0, 256));

            var gun = new ItemInstance(Alice, 3, 1, 0, 0, 5, parts);
            Assert.That(gun.WithParts(default), Is.Not.EqualTo(gun));
            Assert.That(gun.WithLoaded(0, 4).WithDurability(1).WithQuantity(1).Parts, Is.EqualTo(parts), "it goes along");
        }

        [Test]
        public void Fitting_UsesUpTheItem_AndTakingOffMakesANewOne()
        {
            var gun = _world.Give(Alice, "weapon.pistol", loaded: 7);
            var part = _world.Give(Alice, "attachment.silencer");
            var grams = _alice.CarriedGrams;

            var fit = _world.Fit(Alice, part, gun);
            Assert.That(fit.Ok, fit.Error.ToString());
            Assert.That(fit.Changes.Select(c => c.Reason), Is.All.EqualTo(ItemChangeReason.Fit));
            Assert.That(_world.TryFind(part, out _, out _), Is.False, "the item is used up");
            Assert.That(_world.Find(gun).Parts[Muzzle], Is.EqualTo(Number("attachment.silencer")));
            Assert.That(_world.Find(gun).LoadedRounds, Is.EqualTo(7));
            Assert.That(_alice.CarriedGrams, Is.EqualTo(grams), "it weighs the same on the weapon");

            var unfit = _world.Unfit(Alice, gun, Muzzle);
            Assert.That(unfit.Ok, unfit.Error.ToString());
            var made = unfit.Changes.Single(c => c.Created);
            Assert.That(made.ItemId, Is.Not.EqualTo(part), "a new id");
            Assert.That(made.After.Item, Is.EqualTo(Item("attachment.silencer")));
            Assert.That(made.Related, Is.EqualTo(gun));
            Assert.That(_world.Find(gun).Parts.IsEmpty);
            Assert.That(_alice.CarriedGrams, Is.EqualTo(grams));
        }

        [Test]
        public void ThePartInThePlace_ComesBack_EvenIntoAFullBackpack()
        {
            var gun = _world.Give(Alice, "weapon.pistol");
            _world.Give(Alice, "med.bandage");
            var scope = _world.Give(Alice, "attachment.scope");
            var redDot = _world.Give(Alice, "attachment.red_dot"); // four of four slots
            Assert.That(_world.Fit(Alice, scope, gun).Ok);
            _world.Give(Alice, "ammo.9mm", 50);
            Assert.That(_world.Fit(Alice, redDot, gun).Ok, "the old part takes the slot the new one left");
            Assert.That(_world.Find(gun).Parts[Optic], Is.EqualTo(Number("attachment.red_dot")));
            Assert.That(_alice.CountInBackpack(Item("attachment.scope")), Is.EqualTo(1));

            var before = Snapshot(_world);
            Assert.That(_world.Unfit(Alice, gun, Optic).Error, Is.EqualTo(InventoryError.NoSpace));
            Assert.That(Snapshot(_world), Is.EqualTo(before), "refused as a whole");
        }

        [Test]
        public void ALargeMagazine_HoldsMore_AndItsSurplusComesBack()
        {
            var gun = _world.Give(Alice, "weapon.ar", loaded: 30);
            var ammo = _world.Give(Alice, "ammo.556", 60);
            Assert.That(_world.Load(Alice, gun, Item("ammo.556"), 60).Error, Is.EqualTo(InventoryError.MagazineFull));
            Assert.That(_world.Fit(Alice, _world.Give(Alice, "attachment.magazine_large"), gun).Ok);
            Assert.That(_world.Load(Alice, gun, Item("ammo.556"), 60).Amount, Is.EqualTo(10));
            Assert.That(_world.Find(gun).LoadedRounds, Is.EqualTo(40));
            Assert.That(_world.Find(ammo).Quantity, Is.EqualTo(50));

            Assert.That(_world.Unfit(Alice, gun, Magazine).Ok);
            Assert.That(_world.Find(gun).LoadedRounds, Is.EqualTo(30));
            Assert.That(_alice.CountInBackpack(Item("ammo.556")), Is.EqualTo(60));
        }

        [Test]
        public void NoRoomForTheSurplus_RefusesAllOfIt()
        {
            var gun = _world.Give(Alice, "weapon.ar", loaded: 30);
            Assert.That(_world.Fit(Alice, _world.Give(Alice, "attachment.magazine_large"), gun).Ok);
            _world.Give(Alice, "ammo.556", 40);
            Assert.That(_world.Load(Alice, gun, Item("ammo.556"), 10).Ok);
            _world.Give(Alice, "ammo.556_ap", 60);
            _world.Give(Alice, "med.bandage");
            Assert.That(_world.Drop(Alice, _alice.Backpack[1].Id).Ok); // one free slot, for the part or the rounds
            _world.Give(Alice, "ammo.9mm", 5);
            var before = Snapshot(_world);
            Assert.That(_world.Unfit(Alice, gun, Magazine).Error, Is.EqualTo(InventoryError.NoSpace));
            Assert.That(Snapshot(_world), Is.EqualTo(before));
        }

        [Test]
        public void WhatIsNotAllowed_ChangesNothing()
        {
            var ar = _world.Give(Alice, "weapon.ar");
            var pistol = _world.Give(Alice, "weapon.pistol");
            var silencer = _world.Give(Alice, "attachment.silencer");
            var bobs = _world.Give(Bob, "weapon.pistol");
            var bobsPart = _world.Give(Bob, "attachment.silencer");
            var onTheGround = _world.Put("attachment.silencer");
            var before = Snapshot(_world);
            Assert.That(_world.Fit(Alice, silencer, ar).Error, Is.EqualTo(InventoryError.DoesNotFit));
            Assert.That(_world.Fit(Alice, ar, pistol).Error, Is.EqualTo(InventoryError.DoesNotFit));
            Assert.That(_world.Fit(Alice, silencer, silencer).Error, Is.EqualTo(InventoryError.DoesNotFit));
            Assert.That(_world.Fit(Alice, silencer, bobs).Error, Is.EqualTo(InventoryError.NotYours));
            Assert.That(_world.Fit(Alice, bobsPart, pistol).Error, Is.EqualTo(InventoryError.NotYours));
            Assert.That(_world.Fit(Alice, onTheGround, pistol).Error, Is.EqualTo(InventoryError.NotYours));
            Assert.That(_world.Fit(Alice, Guid.Empty, pistol).Error, Is.EqualTo(InventoryError.ItemGone));
            Assert.That(_world.Fit(Guid.Empty, silencer, pistol).Error, Is.EqualTo(InventoryError.UnknownCharacter));
            Assert.That(_world.Unfit(Alice, pistol, Muzzle).Error, Is.EqualTo(InventoryError.NothingToDo));
            Assert.That(_world.Unfit(Alice, pistol, 5).Error, Is.EqualTo(InventoryError.InvalidSlot));
            Assert.That(_world.Unfit(Alice, pistol, -1).Error, Is.EqualTo(InventoryError.InvalidSlot));
            Assert.That(_world.Unfit(Alice, bobs, Muzzle).Error, Is.EqualTo(InventoryError.NotYours));
            Assert.That(Snapshot(_world), Is.EqualTo(before));

            Assert.That(_world.Fit(Alice, silencer, pistol).Ok);
            Assert.That(_world.Fit(Alice, silencer, pistol).Error, Is.EqualTo(InventoryError.ItemGone), "asked twice");
            var second = _world.Give(Alice, "attachment.silencer");
            Assert.That(_world.Fit(Alice, second, pistol).Error, Is.EqualTo(InventoryError.NothingToDo), "it has the same");
        }

        [Test]
        public void ThePartsGoWhereTheWeaponGoes_AndAreGoneWithIt()
        {
            var gun = _world.Give(Alice, "weapon.pistol", loaded: 5);
            Assert.That(_world.Fit(Alice, _world.Give(Alice, "attachment.silencer"), gun).Ok);
            Assert.That(_world.Fit(Alice, _world.Give(Alice, "attachment.scope"), gun).Ok);
            var parts = _world.Find(gun).Parts;

            Assert.That(_world.Equip(Alice, gun).Ok);
            Assert.That(_world.Drop(Alice, gun).Ok);
            Assert.That(_world.Pickup(Bob, gun).Ok);
            Assert.That(_world.SetLoadedRounds(gun, 4).Ok);
            Assert.That(_world.Unload(Bob, gun).Ok);
            Assert.That(_world.Find(gun).Parts, Is.EqualTo(parts));
            Assert.That(_world.MoveToBody(Bob, out var body).Ok);
            Assert.That(_world.Find(gun).Parts, Is.EqualTo(parts), "who takes the gun has its parts");
            Assert.That(_world.RemoveContainer(body.Id).Ok);
            Assert.That(_journal.Units[Item("attachment.silencer")], Is.Zero, "used up with the weapon");
        }

        [Test]
        public void ATradeWithACopyThatHasOtherParts_IsRefused()
        {
            var gun = _world.Give(Alice, "weapon.pistol");
            var shown = _world.Find(gun);
            Assert.That(_world.Fit(Alice, _world.Give(Alice, "attachment.silencer"), gun).Ok);
            Assert.That(_world.Trade(Alice, new[] { shown }, Bob, null).Error, Is.EqualTo(InventoryError.ItemGone));
            Assert.That(_world.Trade(Alice, new[] { _world.Find(gun) }, Bob, null).Ok);
        }

        [Test]
        public void APartThatNoLongerGoesThere_ComesOffWhenTheCharacterComesBack([Values] bool inTheStash)
        {
            // Saved under today's content: a rifle with a scope and 40 rounds in the large magazine.
            var parts = default(WeaponParts).With(Optic, Number("attachment.scope")).With(Magazine, Number("attachment.magazine_large"));
            var saved = new ItemInstance(CountingIds.Of(500), Item("weapon.ar"), 1, 0, Item("ammo.556"), 40, parts);

            // Since then neither goes on a rifle.
            var items = Items();
            foreach (var item in items.Where(i => i.PartNumber > 0))
            {
                item.PartWeaponIds = new[] { "weapon.pistol" };
            }

            var journal = new MirrorJournal();
            var world = new InventoryWorld(new ItemCatalog(items), Carry, journal, new CountingIds());
            var stored = new[] { new StoredItem(!inTheStash, 0, saved) };
            var alice = world.LoadCharacter(Alice, inTheStash ? Array.Empty<StoredItem>() : stored);
            var heldBack = new List<HeldBackItem>();
            world.LoadStash(Alice, CountingIds.Of(900), 4, inTheStash ? stored : Array.Empty<StoredItem>(), heldBack);
            Assert.That(heldBack, Is.Empty);
            journal.Items[saved.Id] = (world.PlaceOf(saved.Id), saved); // the API had it before

            var steps = world.Repair(Alice);
            Assert.That(steps.SelectMany(Refusals), Is.Empty);
            Assert.That(steps.Select(s => s.Changes[0].Reason),
                Is.EqualTo(new[] { ItemChangeReason.Unfit, ItemChangeReason.Unfit, ItemChangeReason.Unloaded }));
            Assert.That(world.FindProblems(), Is.Empty);
            Assert.That(world.Find(saved.Id).Parts.IsEmpty);
            Assert.That(world.Find(saved.Id).LoadedRounds, Is.EqualTo(30));
            var there = inTheStash ? alice.Stash.Items : alice.Backpack;
            Assert.That(Enumerable.Range(0, 4).Select(s => there[s]).Where(i => !i.IsEmpty && i.Id != saved.Id)
                .Select(i => (world.Catalog[i.Item].Id, i.Quantity)), Is.EquivalentTo(new[]
                {
                    ("attachment.scope", 1), ("attachment.magazine_large", 1), ("ammo.556", 10),
                }));
        }

        [Test]
        public void TooLittleRoomToRepairItInTheStash_HoldsItBack()
        {
            var parts = default(WeaponParts).With(Optic, Number("attachment.silencer")); // a silencer where the scope goes
            var saved = new ItemInstance(CountingIds.Of(500), Item("weapon.ar"), 1, 0, -1, 0, parts);
            _world.RemoveCharacter(Alice);
            _world.LoadCharacter(Alice, Array.Empty<StoredItem>());
            var heldBack = new List<HeldBackItem>();
            _world.LoadStash(Alice, CountingIds.Of(900), 1, new[] { new StoredItem(false, 0, saved) }, heldBack);
            Assert.That(heldBack.Select(h => h.Reason), Is.EqualTo(new[] { HeldBackReason.NoRoomToRepair }));
        }

        [Test]
        public void APartNobodyKnows_IsNeverTakenIn()
        {
            var saved = new ItemInstance(CountingIds.Of(500), Item("weapon.ar"), 1, 0, -1, 0, default(WeaponParts).With(2, 99));
            _world.RemoveCharacter(Alice);
            Assert.Throws<ArgumentException>(() => _world.LoadCharacter(Alice, new[] { new StoredItem(false, 0, saved) }));
            _world.AddCharacter(Alice);
        }

        [Test]
        public void TheCatalog_RefusesPartsThatCannotWork()
        {
            string Problem(Action<ItemSettings> change, string id = "attachment.scope")
            {
                var items = Items();
                change(items.Single(i => i.Id == id));
                return string.Join(" ", ItemCatalog.Validate(items));
            }

            Assert.That(Problem(i => { }), Is.Empty);
            Assert.That(Problem(i => i.PartNumber = 0), Does.Contain("not in the list"));
            Assert.That(Problem(i => i.PartNumber = 256), Does.Contain("not in the list"));
            Assert.That(Problem(i => i.PartNumber = 2), Does.Contain("already"));
            Assert.That(Problem(i => i.PartPlace = 5), Does.Contain("place 5"));
            Assert.That(Problem(i => i.MaxStack = 2), Does.Contain("does not stack"));
            Assert.That(Problem(i => i.PartWeaponIds = new[] { "med.bandage" }), Does.Contain("not a weapon"));
            Assert.That(Problem(i => i.PartNumber = 9, "misc.anvil"), Does.Contain("only an attachment"));
        }
    }
}
