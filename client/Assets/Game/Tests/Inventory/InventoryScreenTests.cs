using System.Collections.Generic;
using System.Linq;
using Game.Inventory.Server;
using Game.Net;
using Game.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Inventory.Tests
{
    /// <summary>The inventory screen (ADR 007 round 3) against a real match server: what a gesture asks for, and what is shown.</summary>
    public sealed partial class InventoryScreenTests
    {
        private readonly List<Object> _created = new List<Object>();

        private static ItemContent Content => TestMatch.Content;

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _created)
            {
                if (o != null)
                {
                    Object.DestroyImmediate(o);
                }
            }

            _created.Clear();
            GameScreens.Clear();
            Game.Player.PlayerInputSampler.CloseScreens();
        }

        private static int Item(string id) => Content.Catalog.IndexOf(id);

        /// <summary>The owner changes these in the Weapon Creator, so no test may know them by heart (ADR 012 E8).</summary>
        private static int KitRounds => Content.Weapons.StarterKit.ReserveOf("ammo.9mm");

        private static int PistolMagazine => Content.Catalog[Item("weapon.pistol_light")].MagazineSize;

        private static ItemView Own(ItemSpot spot, ClientInventory inventory) => InventoryActions.At(inventory, spot);

        private static ItemSpot Worn(EquipSlot slot) => new ItemSpot(ItemArea.Equipment, (int)slot);

        private static ItemSpot Pack(int slot = -1) => new ItemSpot(ItemArea.Backpack, slot);

        private static int FirstPacked(ClientInventory inventory)
        {
            for (var i = 0; i < inventory.Backpack.Count; i++)
            {
                if (!inventory.Backpack[i].IsEmpty)
                {
                    return i;
                }
            }

            return -1;
        }

        // ------------------------------------------------------------------ what a gesture means

        [Test]
        public void ARightClick_TakesAWeaponOff_AndPutsItOnAgain()
        {
            var match = new TestMatch();
            var p = match.Join();
            match.Run(10);
            var pistol = p.Inventory.Equipment[(int)EquipSlot.Sidearm];

            Assert.That(InventoryActions.Transfer(p.Inventory, Content, Worn(EquipSlot.Sidearm), pistol, false).Send(p.Inventory));
            match.Run(40);
            Assert.That(p.Inventory.Equipment[(int)EquipSlot.Sidearm].IsEmpty);
            var slot = Enumerable.Range(0, p.Inventory.Backpack.Count).First(i => p.Inventory.Backpack[i].Item == pistol.Item && !p.Inventory.Backpack[i].IsEmpty);

            Assert.That(InventoryActions.Transfer(p.Inventory, Content, Pack(slot), p.Inventory.Backpack[slot], false).Send(p.Inventory));
            match.Run(40);
            Assert.That(p.Inventory.Equipment[(int)EquipSlot.Sidearm].Item, Is.EqualTo(pistol.Item));
            match.AssertBooksBalance();
        }

        /// <summary>The owner's wish of 2026-12-17: a right-click equips, also when a weapon is there already.</summary>
        [TestCase(-1, 0)]
        [TestCase(0, 0)]
        [TestCase(1, 1)]
        [TestCase(2, 0)]
        public void ARightClick_ChangesPlacesWithAWornWeapon(int inHands, int expected)
        {
            var match = new TestMatch();
            var givers = new[] { "weapon.ar_carbine", "weapon.shotgun_pump", "weapon.ar_battle" }
                .Select((id, i) => (Item: Item(id), Player: match.Join(new Vector3(0.2f * i, 0f, 0.2f), Content.WeaponOf(Item(id))))).ToArray();
            var p = match.Join(new Vector3(0f, 0f, 2.5f)); // where the weapons land: a weapon in the hands is thrown
            match.Run(20);
            foreach (var (item, giver) in givers)
            {
                Assert.That(giver.Inventory.Request(InventoryRequestKind.Drop, giver.Inventory.Equipment.Single(e => !e.IsEmpty && e.Item == item).Handle));
                match.Run(60);
                Assert.That(p.Inventory.Request(InventoryRequestKind.Pickup, p.Inventory.Ground.Values.Single(g => g.Item == item).Handle));
                match.Run(60);
            }

            var packed = Enumerable.Range(0, p.Inventory.Backpack.Count).Single(i => !p.Inventory.Backpack[i].IsEmpty && p.Inventory.Backpack[i].Item == givers[2].Item);
            var gun = p.Inventory.Backpack[packed];
            var worn = p.Inventory.Equipment[expected];
            var other = p.Inventory.Equipment[1 - expected];
            Assert.That(worn.IsEmpty || other.IsEmpty, Is.False, "both places for long guns are taken");

            // An impatient second click must not undo the first.
            var plan = InventoryActions.Transfer(p.Inventory, Content, Pack(packed), gun, false, inHands);
            Assert.That((plan.Valid, plan.Slot), Is.EqualTo((true, expected)));
            Assert.That(plan.Send(p.Inventory));
            Assert.That(plan.Send(p.Inventory), Is.False, "the first is still on its way");
            match.Run(80);
            Assert.That(p.Inventory.Equipment[expected].Item, Is.EqualTo(gun.Item));
            Assert.That(p.Inventory.Equipment[expected].LoadedRounds, Is.EqualTo(gun.LoadedRounds));
            Assert.That(p.Inventory.Equipment[1 - expected].Item, Is.EqualTo(other.Item));
            Assert.That(p.Inventory.Backpack[packed].Item, Is.EqualTo(worn.Item), "they changed places");
            Assert.That(p.Inventory.Backpack[packed].LoadedRounds, Is.EqualTo(worn.LoadedRounds));
            Assert.That(p.Loadout.WeaponIndexAt(expected), Is.EqualTo(Content.WeaponOf(gun.Item)));
            match.AssertBooksBalance();
        }

        [Test]
        public void ADrag_GoesToTheNamedSlot_AndHalfSplitsAStack()
        {
            var match = new TestMatch();
            var p = match.Join();
            match.Run(10);
            var from = FirstPacked(p.Inventory);
            var ammo = p.Inventory.Backpack[from];
            Assert.That(ammo.Quantity, Is.EqualTo(KitRounds));

            Assert.That(InventoryActions.Drag(p.Inventory, Content, Pack(from), ammo, Pack(6), true).Send(p.Inventory));
            match.Run(10);
            Assert.That(p.Inventory.Backpack[6].Quantity, Is.EqualTo(KitRounds - KitRounds / 2));
            Assert.That(p.Inventory.Backpack[from].Quantity, Is.EqualTo(KitRounds / 2));

            // Back onto the other one: they are one stack again.
            Assert.That(InventoryActions.Drag(p.Inventory, Content, Pack(6), p.Inventory.Backpack[6], Pack(from), false).Send(p.Inventory));
            match.Run(10);
            Assert.That(p.Inventory.Backpack[from].Quantity, Is.EqualTo(KitRounds));
            Assert.That(p.Inventory.Backpack[6].IsEmpty);
            match.AssertBooksBalance();
        }

        [Test]
        public void WhatCannotBe_IsRefusedWithoutAsking()
        {
            var match = new TestMatch();
            var p = match.Join();
            match.Run(10);
            var from = FirstPacked(p.Inventory);
            var ammo = p.Inventory.Backpack[from];
            var pistol = p.Inventory.Equipment[(int)EquipSlot.Sidearm];

            var plan = InventoryActions.Drag(p.Inventory, Content, Pack(from), ammo, Worn(EquipSlot.Primary), false);
            Assert.That((plan.Valid, plan.Reason), Is.EqualTo((false, InventoryError.WrongSlot)), "ammo in the hands");

            plan = InventoryActions.Drag(p.Inventory, Content, Worn(EquipSlot.Sidearm), pistol, Pack(from), false);
            Assert.That((plan.Valid, plan.Reason), Is.EqualTo((false, InventoryError.WrongSlot)), "the ammo would be worn in exchange");

            plan = InventoryActions.Drag(p.Inventory, Content, Pack(from), ammo, Pack(Content.Carry.BaseSlots), false);
            Assert.That((plan.Valid, plan.Reason), Is.EqualTo((false, InventoryError.InvalidSlot)), "a slot of a backpack that is not worn");

            plan = InventoryActions.Drag(p.Inventory, Content, Pack(from), ammo, Pack(from), false);
            Assert.That((plan.Valid, plan.Reason), Is.EqualTo((false, InventoryError.None)), "nowhere");
            Assert.That(InventoryActions.Drag(p.Inventory, Content, Pack(from), default, Pack(3), false).Valid, Is.False);
        }

        [Test]
        public void BesideTheBoard_MeansDrop()
        {
            var match = new TestMatch();
            var p = match.Join();
            match.Run(10);
            var from = FirstPacked(p.Inventory);
            var plan = InventoryActions.Drag(p.Inventory, Content, Pack(from), p.Inventory.Backpack[from], new ItemSpot(ItemArea.Ground), true);
            Assert.That((plan.Kind, plan.Amount), Is.EqualTo((InventoryRequestKind.Drop, KitRounds - KitRounds / 2)));
            Assert.That(plan.Send(p.Inventory));
            match.Run(40);
            Assert.That(p.Inventory.Ground.Values.Single(g => g.Item == Item("ammo.9mm")).Quantity, Is.EqualTo(KitRounds - KitRounds / 2));
            Assert.That(p.Inventory.Backpack[from].Quantity, Is.EqualTo(KitRounds / 2));
        }

        [Test]
        public void ADeadPlayersBody_IsShownAndEmptied_AndTakesThingsBack()
        {
            var match = new TestMatch();
            var dead = match.Join(new Vector3(1f, 0f, 0f));
            var p = match.Join();
            match.Run(10);
            match.Server.OnDied(dead);
            dead.IsAlive = false;
            match.Run(10);
            var body = p.Inventory.Ground.Values.Single(g => g.Kind == GroundKind.Body);

            var screen = Screen(p.Inventory);
            screen.OpenContainer(body.Handle, 0f);
            Assert.That(screen.IsOpen);
            Show(screen, p, 0.1f);
            match.Run(10);
            Show(screen, p, 0.4f);
            var left = screen.Slots.Take(InventoryScreen.LeftCells).Where(s => !s.IsEmpty).ToArray();
            Assert.That(left.Length, Is.EqualTo(3), "pistol, axe and ammo");
            Assert.That(left.Select(s => s.Spot.Area), Is.All.EqualTo(ItemArea.Open));

            // One thing is taken: the others stay where they are on the screen.
            var taken = left[0];
            var others = left.Skip(1).Select(s => (s, s.Item.Handle)).ToArray();
            Assert.That(InventoryActions.Transfer(p.Inventory, Content, taken.Spot, taken.Item, true).Send(p.Inventory));
            match.Run(40);
            Show(screen, p, 2f);
            Assert.That(taken.IsEmpty);
            foreach (var (slot, handle) in others)
            {
                Assert.That(slot.Item.Handle, Is.EqualTo(handle));
            }

            // With a body open a right-click puts things in.
            var from = FirstPacked(p.Inventory);
            var plan = InventoryActions.Transfer(p.Inventory, Content, Pack(from), p.Inventory.Backpack[from], true);
            Assert.That((plan.Kind, plan.Place), Is.EqualTo((InventoryRequestKind.Move, InventoryPlace.Open)));
            Assert.That(plan.Send(p.Inventory));
            match.Run(20);
            Assert.That(p.Inventory.OpenItems.Any(i => !i.IsEmpty && i.Item == Item("ammo.9mm")));
            match.AssertBooksBalance();

            // Out of reach the server closes it. The screen stays: a click meant for it must not fire the weapon.
            p.Feet = new Vector3(0f, 0f, 30f);
            match.Run(10);
            Assert.That(p.Inventory.OpenHandle, Is.Zero);
            Step(screen, p, 3f);
            Assert.That(screen.IsOpen);
            Assert.That(screen.Slots.Take(InventoryScreen.LeftCells).All(s => s.IsEmpty));
        }

        /// <summary>The answer takes a round trip: what is asked twice before it must not name the same free slot.</summary>
        [Test]
        public void TwoQuickTransfers_DoNotSwapWithEachOther()
        {
            var match = new TestMatch();
            var dead = match.Join(new Vector3(1f, 0f, 0f));
            var p = match.Join();
            match.Run(10);
            Assert.That(InventoryActions.Transfer(p.Inventory, Content, Worn(EquipSlot.Sidearm), p.Inventory.Equipment[2], false).Send(p.Inventory));
            Assert.That(InventoryActions.Transfer(p.Inventory, Content, Worn(EquipSlot.Melee), p.Inventory.Equipment[3], false).Send(p.Inventory));
            match.Run(60);
            Assert.That(p.Inventory.Equipment.All(i => i.IsEmpty));
            Assert.That(p.Inventory.Backpack.Count(i => !i.IsEmpty), Is.EqualTo(3));

            match.Server.OnDied(dead);
            dead.IsAlive = false;
            match.Run(10);
            var body = p.Inventory.Ground.Values.Single(g => g.Kind == GroundKind.Body);
            Assert.That(p.Inventory.Request(InventoryRequestKind.Open, body.Handle));
            match.Run(10);
            for (var i = 0; i < p.Inventory.Backpack.Count; i++)
            {
                if (!p.Inventory.Backpack[i].IsEmpty)
                {
                    Assert.That(InventoryActions.Transfer(p.Inventory, Content, Pack(i), p.Inventory.Backpack[i], true).Send(p.Inventory));
                }
            }

            match.Run(40);
            Assert.That(p.Inventory.Backpack.All(i => i.IsEmpty), "nothing came back");
            Assert.That(p.Inventory.OpenItems.Single(i => !i.IsEmpty && i.Item == Item("ammo.9mm")).Quantity, Is.EqualTo(2 * KitRounds));
            match.AssertBooksBalance();
        }

        /// <summary>Closed before the server has answered, the body must not stay open unseen, and things must not go into it.</summary>
        [Test]
        public void ClosedTooEarly_TheBodyIsClosedAsWell()
        {
            var match = new TestMatch();
            var dead = match.Join(new Vector3(1f, 0f, 0f));
            var p = match.Join();
            match.Run(10);
            match.Server.OnDied(dead);
            dead.IsAlive = false;
            match.Run(10);
            var body = p.Inventory.Ground.Values.Single(g => g.Kind == GroundKind.Body);
            var screen = Screen(p.Inventory);
            screen.OpenContainer(body.Handle, 0f);
            screen.Close(false);
            for (var i = 0; i < 20; i++)
            {
                match.Run(1);
                Step(screen, p, 1f + i / 30f);
            }

            Assert.That(p.Inventory.OpenHandle, Is.Zero);

            // Closed and opened again at once: it opens, and stays.
            screen.OpenContainer(body.Handle, 2f);
            for (var i = 0; i < 20; i++)
            {
                match.Run(1);
                Step(screen, p, 2f + i / 30f);
            }

            Assert.That(p.Inventory.OpenHandle, Is.EqualTo(body.Handle));
            screen.Close(false);
            screen.OpenContainer(body.Handle, 3f);
            for (var i = 0; i < 40; i++)
            {
                match.Run(1);
                Step(screen, p, 3f + i / 30f);
            }

            Assert.That(p.Inventory.OpenHandle, Is.EqualTo(body.Handle));
            Assert.That(screen.Slots.Take(InventoryScreen.LeftCells).Count(s => !s.IsEmpty), Is.EqualTo(3));
        }

        [Test]
        public void TakeAll_EmptiesABody_AndFClosesTheEmptyScreen()
        {
            var match = new TestMatch();
            var dead = match.Join(new Vector3(1f, 0f, 0f));
            var p = match.Join();
            match.Run(10);
            match.Server.OnDied(dead);
            dead.IsAlive = false;
            match.Run(10);
            var looter = new ContainerLooter(p.Inventory);
            var screen = Screen(p.Inventory, looter);
            screen.Open(0f);

            // F opens the body, F takes everything.
            var f = new InventoryScreen.Input { TakeAll = true };
            Step(screen, p, 0.1f);
            Step(screen, p, 0.2f, f);
            for (var i = 0; i < 100; i++)
            {
                match.Run(1);
                looter.Update(1f + i / 30f);
                Step(screen, p, 1f + i / 30f, i == 20 ? f : default);
            }

            Assert.That(p.Inventory.Ground, Is.Empty);
            Assert.That(p.Inventory.Count(Item("ammo.9mm")), Is.EqualTo(2 * KitRounds));
            Assert.That(p.Inventory.Backpack.Count(i => !i.IsEmpty), Is.EqualTo(3), "ammo, and the pistol and axe of the other");
            Assert.That(screen.IsOpen);
            screen.Step(Content, f, true, p.Feet, p.Eye, HeldWeapon.None, string.Empty, 9f);
            Assert.That(screen.IsOpen, Is.False);
            match.AssertBooksBalance();
        }

        [Test]
        public void AWornVest_ProtectsTheBody_UntilItIsWornOut()
        {
            var match = new TestMatch();
            var p = match.Join();
            match.Run(10);
            Assert.That(match.Server.ArmorPermille(p, HitboxRegion.Torso), Is.Zero);
            var character = match.Server.World.FindCharacter(match.Server.CharacterIdOf(p));
            var vest = Content.Catalog[Item("armor.vest_light")];
            Assert.That(match.Server.World.GiveKit(character.Id, new[] { new ItemSpec(Item("armor.vest_light"), 1, 0, vest.MaxDurability) }).Ok);
            Assert.That(match.Server.ArmorPermille(p, HitboxRegion.Torso), Is.EqualTo(vest.ArmorPermille));
            Assert.That(match.Server.ArmorPermille(p, HitboxRegion.Head), Is.Zero);
            Assert.That(match.Server.ArmorPermille(p, HitboxRegion.Legs), Is.Zero);

            match.Server.WearArmor(p, HitboxRegion.Torso, 520);
            match.Run(10);
            Assert.That(p.Inventory.Equipment[(int)EquipSlot.Armor].Durability, Is.EqualTo(vest.MaxDurability - 6), "the owner sees it");
            match.Server.WearArmor(p, HitboxRegion.Torso, 100000);
            Assert.That(match.Server.ArmorPermille(p, HitboxRegion.Torso), Is.Zero);
            match.Server.WearArmor(p, HitboxRegion.Torso, 100);
            match.AssertBooksBalance();
        }

        // ------------------------------------------------------------------ the pointer and the keys

        [Test]
        public void ThePointer_DragsDropsAndClicks()
        {
            var match = new TestMatch();
            var p = match.Join();
            match.Run(10);
            var from = FirstPacked(p.Inventory);
            var screen = Screen(p.Inventory);
            screen.Open(0f);
            Step(screen, p, 1f);

            // Slot to slot.
            var now = 1f;
            Drag(screen, p, Centre(screen, Pack(from)), Centre(screen, Pack(7)), false, ref now);
            match.Run(10);
            Assert.That(p.Inventory.Backpack[7].Quantity, Is.EqualTo(KitRounds));

            // Half of it beside the board: on the ground.
            Step(screen, p, now);
            Drag(screen, p, Centre(screen, Pack(7)), new Vector2(-940f, 500f), true, ref now);
            match.Run(40);
            Assert.That(p.Inventory.Backpack[7].Quantity, Is.EqualTo(KitRounds / 2));
            Assert.That(p.Inventory.Ground.Values.Single().Quantity, Is.EqualTo(KitRounds - KitRounds / 2));

            // In a gap: nothing.
            Step(screen, p, now);
            var requests = p.Inventory.Requests;
            var gap = (Centre(screen, Pack(0)) + Centre(screen, Pack(1))) * 0.5f;
            Drag(screen, p, Centre(screen, Pack(7)), gap, false, ref now);

            // One click, and a second one much later: nothing. Two quick ones: taken.
            var ground = screen.Slots.First(s => s.Spot.Area == ItemArea.Ground && !s.IsEmpty);
            Click(screen, p, Centre(ground), ref now);
            now += 1f;
            Click(screen, p, Centre(ground), ref now);
            Assert.That(p.Inventory.Requests, Is.EqualTo(requests));
            Click(screen, p, Centre(ground), ref now);
            Assert.That(p.Inventory.Requests, Is.EqualTo(requests + 1));
            match.Run(40);
            Assert.That(p.Inventory.Ground, Is.Empty);

            // Right-click takes the pistol off; with Shift it halves the stack.
            Step(screen, p, now);
            Step(screen, p, now, Mouse(Centre(screen, Worn(EquipSlot.Sidearm)), right: true));
            match.Run(40);
            Assert.That(p.Inventory.Equipment[(int)EquipSlot.Sidearm].IsEmpty);
            Step(screen, p, now);
            Step(screen, p, now, Mouse(Centre(screen, Pack(7)), right: true, shift: true));
            match.Run(10);
            Assert.That(p.Inventory.Backpack.Count(i => !i.IsEmpty && i.Item == Item("ammo.9mm")), Is.EqualTo(2));

            // G drops what the pointer is over.
            Step(screen, p, now);
            var g = Mouse(Centre(screen, Pack(7)));
            g.Drop = true;
            Step(screen, p, now, g);
            match.Run(40);
            Assert.That(p.Inventory.Backpack[7].IsEmpty);
            match.AssertBooksBalance();
        }

        /// <summary>The window lost the focus with the button down: no release arrives.</summary>
        [Test]
        public void ADrag_EndsWhenTheButtonIsUp_OrTheThingIsGone()
        {
            var match = new TestMatch();
            var p = match.Join();
            match.Run(10);
            var from = FirstPacked(p.Inventory);
            var screen = Screen(p.Inventory);
            screen.Open(0f);
            Step(screen, p, 1f);
            var requests = p.Inventory.Requests;
            Step(screen, p, 1.1f, Mouse(Centre(screen, Pack(from)), down: true, held: true));
            Step(screen, p, 1.2f, Mouse(Centre(screen, Pack(5)), held: true));
            Step(screen, p, 1.3f, Mouse(Centre(screen, Pack(5))));
            Step(screen, p, 1.4f, Mouse(Centre(screen, Pack(5)), down: true, held: true));
            Step(screen, p, 1.5f, Mouse(Centre(screen, Pack(5)), up: true));
            Assert.That(p.Inventory.Requests, Is.EqualTo(requests));

            // The cell holds something else when the button comes up: that must not be dropped.
            Step(screen, p, 2f, Mouse(Centre(screen, Pack(from)), down: true, held: true));
            Step(screen, p, 2.1f, Mouse(new Vector2(-940f, 500f), held: true));
            var pistol = p.Inventory.Equipment[(int)EquipSlot.Sidearm];
            Assert.That(p.Inventory.Request(InventoryRequestKind.Drop, p.Inventory.Backpack[from].Handle));
            match.Run(20);
            Assert.That(p.Inventory.Request(InventoryRequestKind.Move, pistol.Handle, 0, InventoryPlace.Backpack, from));
            match.Run(40);
            Assert.That(p.Inventory.Backpack[from].Handle, Is.EqualTo(pistol.Handle));
            Step(screen, p, 2.2f, Mouse(new Vector2(-940f, 500f), up: true));
            match.Run(40);
            Assert.That(p.Inventory.Backpack[from].Handle, Is.EqualTo(pistol.Handle));
        }

        [Test]
        public void TheKeys_OpenAndClose_AndDeathCloses()
        {
            var match = new TestMatch();
            var p = match.Join();
            match.Run(10);
            var screen = Screen(p.Inventory);
            var tab = new InventoryScreen.Input { Toggle = true };
            Step(screen, p, 1f, tab);
            Assert.That(screen.IsOpen);
            Step(screen, p, 1.1f, new InventoryScreen.Input { Escape = true });
            Assert.That(screen.IsOpen, Is.False);
            Step(screen, p, 1.2f, tab);
            Step(screen, p, 1.3f, tab);
            Assert.That(screen.IsOpen, Is.False);
            Step(screen, p, 1.4f, tab);
            screen.Step(Content, default, false, p.Feet, p.Eye, HeldWeapon.None, string.Empty, 1.5f);
            Assert.That(screen.IsOpen, Is.False);
            Assert.That(Game.Player.PlayerInputSampler.ScreenOpen, Is.False);
        }

        private sealed class OtherScreen : IGameScreen
        {
            public void OnClosed()
            {
            }
        }

        [Test]
        public void AnotherScreen_ClosesTheInventory()
        {
            var match = new TestMatch();
            var p = match.Join();
            match.Run(10);
            var screen = Screen(p.Inventory);
            screen.Open(1f);
            Assert.That(GameScreens.Current, Is.SameAs(screen));
            var board = screen.Slots[0].Root.root.Find("Inventory").gameObject;
            Assert.That(board.activeSelf);

            var map = new OtherScreen();
            GameScreens.Open(map);
            Assert.That(screen.IsOpen, Is.False);
            Assert.That(board.activeSelf, Is.False);
            Step(screen, p, 1.1f);
            screen.Close(true);
            Assert.That(GameScreens.Current, Is.SameAs(map), "the inventory has nothing to close any more");
            Assert.That(Game.Player.PlayerInputSampler.ScreenOpen);
        }

        [Test]
        public void TheWeaponInTheHands_ShowsItsOwnRounds()
        {
            var match = new TestMatch();
            var p = match.Join();
            match.Run(10);
            var screen = Screen(p.Inventory);
            screen.Open(0f);
            var pistol = p.Inventory.Equipment[(int)EquipSlot.Sidearm].Item;
            screen.Step(Content, default, true, p.Feet, p.Eye, new HeldWeapon((int)EquipSlot.Sidearm, Content.WeaponOf(pistol), 5), string.Empty, 1f);
            Assert.That(screen.Slots.Single(s => s.Spot.Area == ItemArea.Equipment && s.Spot.Slot == (int)EquipSlot.Sidearm).Count.text,
                Is.EqualTo($"5/{PistolMagazine}"));
        }

        // ------------------------------------------------------------------ the screen

        [Test]
        public void TheScreen_ShowsTheKit_AndOnlyTheSlotsThereAre()
        {
            var match = new TestMatch();
            var p = match.Join();
            match.Run(10);
            var screen = Screen(p.Inventory);
            screen.Open(0f);
            Assert.That(Game.Player.PlayerInputSampler.ScreenOpen);
            Show(screen, p, 1f);

            var pistol = screen.Slots.Single(s => s.Spot.Area == ItemArea.Equipment && s.Spot.Slot == (int)EquipSlot.Sidearm);
            Assert.That(pistol.Name.text, Is.EqualTo(Content.NameOf(Item("weapon.pistol_light"))), "without an icon the name");
            Assert.That(pistol.Count.text, Is.EqualTo($"{PistolMagazine}/{PistolMagazine}"));
            var pack = screen.Slots.Where(s => s.Spot.Area == ItemArea.Backpack).ToArray();
            Assert.That(pack.Count(s => s.Root.gameObject.activeSelf), Is.EqualTo(Content.Carry.BaseSlots));
            Assert.That(pack.Single(s => !s.IsEmpty).Count.text, Is.EqualTo(KitRounds.ToString()));

            screen.Close(false);
            Assert.That(Game.Player.PlayerInputSampler.ScreenOpen, Is.False);
        }

        [Test]
        public void TheScreen_HasACellForEverySlotABackpackCanGive() =>
            Assert.That(InventoryScreen.PackCells, Is.GreaterThanOrEqualTo(Content.Carry.BaseSlots + Content.Catalog.MaxBackpackExtraSlots));

        [Test]
        public void TheScreen_ShowsEveryThingOfTheLargestBody() =>
            Assert.That(InventoryScreen.LeftCells, Is.GreaterThanOrEqualTo(
                CarryRules.EquipSlotCount + Content.Carry.BaseSlots + Content.Catalog.MaxBackpackExtraSlots));

        [Test]
        public void SlotsDoNotOverlap_AndLieOnTheBoard()
        {
            var match = new TestMatch();
            var screen = Screen(match.Join().Inventory);
            var rects = screen.Slots.Select(s =>
            {
                var corners = new Vector3[4];
                s.Root.GetWorldCorners(corners);
                return (s.Root.parent, Rect.MinMaxRect(corners[0].x, corners[0].y, corners[2].x, corners[2].y));
            }).ToArray();
            for (var i = 0; i < rects.Length; i++)
            {
                for (var k = i + 1; k < rects.Length; k++)
                {
                    Assert.That(rects[i].Item2.Overlaps(rects[k].Item2), Is.False, $"{i} and {k}");
                }

                var panel = new Vector3[4];
                ((RectTransform)rects[i].parent).GetWorldCorners(panel);
                Assert.That(rects[i].Item2.xMin >= panel[0].x && rects[i].Item2.xMax <= panel[2].x && rects[i].Item2.yMin >= panel[0].y &&
                            rects[i].Item2.yMax <= panel[2].y, $"{i} sticks out of its panel");
            }
        }

        [Test]
        public void TakeAll_TakesWhatLiesAround()
        {
            var match = new TestMatch();
            var p = match.Join();
            match.Run(10);
            var from = FirstPacked(p.Inventory);
            Assert.That(p.Inventory.Request(InventoryRequestKind.Drop, p.Inventory.Backpack[from].Handle, 5));
            match.Run(40);
            Assert.That(p.Inventory.Count(Item("ammo.9mm")), Is.EqualTo(KitRounds - 5));

            var screen = Screen(p.Inventory);
            screen.Open(0f);
            Show(screen, p, 1f);
            Assert.That(screen.Slots.Count(s => s.Spot.Area == ItemArea.Ground && !s.IsEmpty), Is.EqualTo(1));
            screen.TakeAll(1f);
            screen.TakeNext(1f);
            match.Run(40);
            Assert.That(p.Inventory.Count(Item("ammo.9mm")), Is.EqualTo(KitRounds));
            screen.Close(false);
        }

        [Test]
        public void StableCells_KeepTheirPlace_AndCountWhatDoesNotFit()
        {
            var cells = new StableCells(3);
            cells.Show(new List<uint> { 5, 6, 7, 8 });
            Assert.That((cells[0], cells[1], cells[2], cells.Left), Is.EqualTo((5u, 6u, 7u, 1)));
            cells.Show(new List<uint> { 5, 7, 8 });
            Assert.That((cells[0], cells[1], cells[2], cells.Left), Is.EqualTo((5u, 8u, 7u, 0)));
            cells.Show(new List<uint> { 7 });
            Assert.That((cells[0], cells[1], cells[2]), Is.EqualTo((0u, 0u, 7u)));
        }

        [Test]
        public void EveryItemHasAnIconId_InTheSetupToolsTable()
        {
            var ids = Game.DevTools.Editor.LocalHudSetup.WeaponIcons.Concat(Game.DevTools.Editor.LocalHudSetup.ItemIcons)
                .Select(i => i.IconId).ToArray();
            Assert.That(ids, Is.Unique);
            var items = Enumerable.Range(0, Content.Catalog.Count).Select(i => Content.Definition(i)).ToArray();
            // The icons of the owner's weapons are made from their models on the owner's PC; a copy may share one.
            bool IsOwn(string id) => id.StartsWith("weapon.", System.StringComparison.Ordinal) && !Game.DevTools.Editor.WeaponVisualsGenerator.IsStarter(id);
            var made = items.Where(d => IsOwn(d.Id)).Select(d => "icon." + d.Id).ToArray();
            foreach (var item in items)
            {
                Assert.That(IsOwn(item.Id) ? ids.Concat(made) : ids, Does.Contain(item.IconId), item.Id);
            }
        }

        [TestCase(0, "0 kg")]
        [TestCase(1500, "1.5 kg")]
        [TestCase(20000, "20 kg")]
        [TestCase(120, "0.1 kg")]
        public void Kilos(int grams, string expected) => Assert.That(InventoryActions.Kilos(grams), Is.EqualTo(expected));

        [TestCase(8, "8 g")]
        [TestCase(999, "999 g")]
        [TestCase(2500, "2.5 kg")]
        public void Weight(int grams, string expected) => Assert.That(InventoryActions.Weight(grams), Is.EqualTo(expected));

        // ------------------------------------------------------------------ fixtures

        private InventoryScreen Screen(ClientInventory inventory, ContainerLooter looter = null)
        {
            var canvas = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
            _created.Add(canvas);
            canvas.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            ((RectTransform)canvas.transform).sizeDelta = new Vector2(1920f, 1080f);
            return new InventoryScreen(inventory, looter ?? new ContainerLooter(inventory), (RectTransform)canvas.transform,
                Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"), _ => null);
        }

        private static void Show(InventoryScreen screen, TestPlayer p, float now)
        {
            screen.FollowContainer(now);
            screen.Refresh(Content, p.Feet, p.Eye, now);
        }

        private static void Step(InventoryScreen screen, TestPlayer p, float now, InventoryScreen.Input input = default) =>
            screen.Step(Content, input, true, p.Feet, p.Eye, HeldWeapon.None, string.Empty, now);

        private static InventoryScreen.Input Mouse(Vector2 at, bool down = false, bool held = false, bool up = false, bool right = false,
            bool shift = false) =>
            new InventoryScreen.Input { HasMouse = true, At = at, Down = down, Held = held, Up = up, Right = right, Shift = shift };

        private static Vector2 Centre(InventoryScreen screen, ItemSpot spot) =>
            Centre(screen.Slots.Single(s => s.Spot.Area == spot.Area && s.Spot.Slot == spot.Slot));

        private static Vector2 Centre(InventoryScreen.Slot slot)
        {
            var corners = new Vector3[4];
            slot.Root.GetWorldCorners(corners);
            return (corners[0] + corners[2]) * 0.5f;
        }

        private static void Drag(InventoryScreen screen, TestPlayer p, Vector2 from, Vector2 to, bool shift, ref float now)
        {
            Step(screen, p, now += 0.02f, Mouse(from, down: true, held: true));
            Step(screen, p, now += 0.02f, Mouse((from + to) * 0.5f, held: true));
            Step(screen, p, now += 0.02f, Mouse(to, held: true, shift: shift));
            Step(screen, p, now += 0.02f, Mouse(to, up: true, shift: shift));
        }

        private static void Click(InventoryScreen screen, TestPlayer p, Vector2 at, ref float now)
        {
            Step(screen, p, now += 0.02f, Mouse(at, down: true, held: true));
            Step(screen, p, now += 0.02f, Mouse(at, up: true));
        }
    }
}
