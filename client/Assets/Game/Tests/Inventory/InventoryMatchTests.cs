using System.Collections.Generic;
using System.Linq;
using Game.Inventory.Match;
using Game.Net.Combat;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Game.Inventory.Tests
{
    /// <summary>ADR 007 round 2 without the network library: requests, what clients are told, and the weapons from items.</summary>
    public sealed class InventoryMatchTests
    {
        private static ItemContent Content => TestMatch.Content;

        /// <summary>The owner changes these in the Weapon Creator, so no test may know them by heart (ADR 012 E8).</summary>
        private static int KitRounds => Content.Weapons.StarterKit.ReserveOf("ammo.9mm");

        private static int PistolMagazine => Content.Catalog[Item("weapon.pistol_light")].MagazineSize;

        private static int Item(string id)
        {
            for (var i = 0; i < Content.Catalog.Count; i++)
            {
                if (Content.Definition(i).Id == id)
                {
                    return i;
                }
            }

            throw new KeyNotFoundException(id);
        }

        private static ItemView Find(TestPlayer p, string id) =>
            p.Inventory.Backpack.Concat(p.Inventory.Equipment).First(i => !i.IsEmpty && i.Item == Item(id));

        private static GroundView OnGround(TestPlayer p, string id) =>
            p.Inventory.Ground.Values.First(g => g.Kind == GroundKind.Item && g.Item == Item(id));

        [Test]
        public void ANewPlayer_HasTheSmallKit_InTheItemsAndInTheHands()
        {
            var match = new TestMatch();
            var p = match.Join();
            match.Run(10);

            Assert.That(p.Inventory.Equipment.Where(i => !i.IsEmpty).Select(i => i.Item),
                Is.EquivalentTo(new[] { Item("weapon.pistol_light"), Item("weapon.melee_fireaxe") }));
            Assert.That(p.Inventory.Count(Item("ammo.9mm")), Is.EqualTo(KitRounds));
            Assert.That(p.State.Slot, Is.EqualTo((int)EquipSlot.Sidearm));
            Assert.That(p.State.Magazine, Is.EqualTo(PistolMagazine));
            Assert.That(p.Loadout.Get(2).Reserve, Is.EqualTo(KitRounds));
            Assert.That(p.Carried, Is.EqualTo(0xFFFFu | (uint)Content.WeaponOf(Item("weapon.pistol_light")) << 16 |
                                              (uint)Content.WeaponOf(Item("weapon.melee_fireaxe")) << 24));
            match.AssertBooksBalance();
        }

        [Test]
        public void ADroppedWeapon_LeavesTheHands_AndAnotherPlayerCanTakeIt()
        {
            var match = new TestMatch();
            var a = match.Join();
            var b = match.Join(new Vector3(1f, 0f, 0f));
            match.Run(10);

            Assert.That(a.Inventory.Request(InventoryRequestKind.Drop, a.Inventory.Equipment[2].Handle));
            match.Run(30);
            Assert.That(a.Loadout.Has(2), Is.False);
            Assert.That(a.Inventory.Equipment[2].IsEmpty);
            Assert.That(a.Carried >> 16 & 255u, Is.EqualTo(255u));

            // It is thrown a few steps ahead.
            var lies = OnGround(b, "weapon.pistol_light").Position;
            Assert.That(lies.z, Is.EqualTo(InventoryServer.ThrowDistance).Within(0.5f));
            b.Feet = lies;
            match.Run(2);

            // B has no free sidearm slot: the pistol goes to the backpack with the rounds that were in it.
            Assert.That(b.Inventory.Request(InventoryRequestKind.Pickup, OnGround(b, "weapon.pistol_light").Handle));
            match.Run(30);
            Assert.That(b.Inventory.Backpack.Single(i => !i.IsEmpty && i.Item == Item("weapon.pistol_light")).LoadedRounds, Is.EqualTo(PistolMagazine));
            Assert.That(a.Inventory.Ground, Is.Empty);
            Assert.That(a.Mismatches + b.Mismatches, Is.Zero);
            match.AssertBooksBalance();
        }

        [Test]
        public void Requests_AreCheckedOnTheServer()
        {
            var match = new TestMatch();
            var a = match.Join();
            var b = match.Join(new Vector3(10f, 0f, 0f));
            var answers = new List<InventoryReply>();
            b.Inventory.Answered += (request, reply, amount) => answers.Add(reply);
            match.Run(10);
            a.Inventory.Request(InventoryRequestKind.Drop, Find(a, "ammo.9mm").Handle);
            match.Run(30);

            var rounds = OnGround(b, "ammo.9mm").Handle;
            b.Inventory.Request(InventoryRequestKind.Pickup, rounds);
            b.Inventory.Request(InventoryRequestKind.Drop, a.Inventory.Equipment[2].Handle); // somebody else's pistol
            b.Inventory.Request(InventoryRequestKind.Pickup, 999999u);
            match.Run(20);
            Assert.That(answers, Is.EqualTo(new[]
            {
                InventoryReply.TooFar, (InventoryReply)InventoryError.ItemGone, (InventoryReply)InventoryError.ItemGone,
            }));

            answers.Clear();
            b.Feet = a.Feet;
            b.IsAlive = false;
            b.Inventory.Request(InventoryRequestKind.Pickup, rounds);
            match.Run(20);
            Assert.That(answers, Is.EqualTo(new[] { InventoryReply.Dead }));
            match.AssertBooksBalance();
        }

        [Test]
        public void MoreRequestsThanAHandCanMake_AreRefused()
        {
            var match = new TestMatch();
            var p = match.Join();
            match.Run(10);
            for (var i = 0; i < 60; i++)
            {
                p.Send(new InventoryRequest { Id = (byte)i, Kind = InventoryRequestKind.Close });
            }

            match.Run(5);
            Assert.That(match.Server.Replies[InventoryReply.Done], Is.EqualTo(InventoryServer.RequestBurst));
            Assert.That(match.Server.Replies[InventoryReply.TooFast], Is.EqualTo(60 - InventoryServer.RequestBurst));
        }

        [Test]
        public void ACrate_IsInFrontOfThePlayer_EverybodyCanOpenIt_AndGoesWhenEmpty()
        {
            var match = new TestMatch();
            var a = match.Join();
            var b = match.Join(new Vector3(1.5f, 0f, 1f));
            match.Run(10);
            Assert.That(match.Server.DropCrate(a, new[] { ("ammo.9mm", 100), ("armor.vest_light", 1) }));
            match.Run(5);
            var crate = b.Inventory.Ground.Values.Single();
            Assert.That(crate.Kind, Is.EqualTo(GroundKind.Crate));
            Assert.That((crate.Position - a.Feet).magnitude, Is.EqualTo(1.2f).Within(0.1f));
            b.Inventory.Request(InventoryRequestKind.Open, crate.Handle);
            match.Run(10);
            Assert.That(b.Inventory.OpenItems.Where(i => !i.IsEmpty).Select(i => (i.Item, i.Quantity)), Is.EquivalentTo(new[]
            {
                (Item("ammo.9mm"), 60), (Item("ammo.9mm"), 40), (Item("armor.vest_light"), 1),
            }));
            while (b.Inventory.Ground.Count > 0 && match.Now < 400)
            {
                b.Inventory.Request(InventoryRequestKind.Pickup, b.Inventory.OpenItems.First(i => !i.IsEmpty).Handle);
                match.Run(15);
            }

            Assert.That(b.Inventory.Ground, Is.Empty);
            Assert.That(a.Inventory.Ground, Is.Empty);
            match.AssertBooksBalance();
        }

        [Test]
        public void ACrateNobodyEmpties_GoesAfterAWhile_AndABrokenOneNeverComes()
        {
            var match = new TestMatch();
            var a = match.Join();
            match.Run(5);
            LogAssert.ignoreFailingMessages = true;
            Assert.That(match.Server.DropCrate(a, new[] { ("ammo.9mm", 30), ("no.such_thing", 1) }), Is.False);
            Assert.That(match.Server.DropCrate(a, new[] { ("ammo.9mm", 0) }), Is.False);
            Assert.That(match.Server.DropCrate(a, new (string, int)[0]), Is.False);
            LogAssert.ignoreFailingMessages = false;
            match.Run(5);
            Assert.That(a.Inventory.Ground, Is.Empty);
            match.AssertBooksBalance();

            Assert.That(match.Server.DropCrate(a, new[] { ("ammo.9mm", 30) }));
            match.Run((int)(InventoryServer.BodySeconds * 30f) - 5);
            Assert.That(a.Inventory.Ground.Count, Is.EqualTo(1));
            match.Run(20);
            Assert.That(a.Inventory.Ground, Is.Empty);
            match.AssertBooksBalance();
        }

        /// <summary>For an admin who looks into a bag (ADR 045).</summary>
        [Test]
        public void WhatAPlayerCarries_CanBeLookedAt_AndADeadOneCarriesNothing()
        {
            var match = new TestMatch();
            var a = match.Join();
            match.Run(10);
            var seen = new List<CarriedItem> { default };
            Assert.That(match.Server.TryLook(a, seen));
            Assert.That(seen.Take(2).Select(i => (i.Place, i.Slot, i.Item, i.Amount, i.Rounds)), Is.EqualTo(new[]
            {
                (InventoryPlace.Equipment, (int)EquipSlot.Sidearm, Item("weapon.pistol_light"), 1, PistolMagazine),
                (InventoryPlace.Equipment, (int)EquipSlot.Melee, Item("weapon.melee_fireaxe"), 1, 0),
            }), "worn first, and nothing of what was in the list before");
            Assert.That(seen.Skip(2).Select(i => (i.Place, i.Item)).Distinct(), Is.EqualTo(new[] { (InventoryPlace.Backpack, Item("ammo.9mm")) }));
            Assert.That(seen.Skip(2).Sum(i => i.Amount), Is.EqualTo(KitRounds));
            match.AssertBooksBalance();

            a.IsAlive = false;
            match.Server.OnDied(a);
            Assert.That(match.Server.TryLook(a, seen), "it is known, and has nothing");
            Assert.That(seen, Is.Empty);

            seen.Add(default);
            match.Server.RemovePlayer(a);
            Assert.That(match.Server.TryLook(a, seen), Is.False);
            Assert.That(seen, Is.Empty);
        }

        [Test]
        public void ABody_HoldsEverything_IsSecretUntilOpened_AndDisappearsWhenEmpty()
        {
            var match = new TestMatch();
            var a = match.Join();
            var b = match.Join(new Vector3(1.5f, 0f, 0f));
            match.Run(10);
            a.IsAlive = false;
            match.Server.OnDied(a);
            match.Run(10);

            Assert.That(b.Inventory.OpenHandle, Is.Zero);
            Assert.That(b.Inventory.OpenItems, Is.Empty, "nobody is told what a closed body holds");
            Assert.That(b.ContentsTold, Is.Zero);
            var other = match.Join(new Vector3(0f, 0f, 1.5f)); // near it, and never opens it
            var body = b.Inventory.Ground.Values.Single();
            Assert.That(body.Kind, Is.EqualTo(GroundKind.Body));
            Assert.That(a.Inventory.Equipment.All(i => i.IsEmpty) && a.Inventory.Backpack.All(i => i.IsEmpty));
            b.Inventory.Request(InventoryRequestKind.Open, body.Handle);
            match.Run(10);
            Assert.That(b.Inventory.OpenHandle, Is.EqualTo(body.Handle));
            var inside = b.Inventory.OpenItems.Where(i => !i.IsEmpty).ToArray();
            Assert.That(inside.Select(i => i.Item),
                Is.EquivalentTo(new[] { Item("weapon.pistol_light"), Item("weapon.melee_fireaxe"), Item("ammo.9mm") }));

            foreach (var item in inside)
            {
                b.Inventory.Request(InventoryRequestKind.Pickup, item.Handle);
                match.Run(15);
            }

            Assert.That(b.Inventory.Ground, Is.Empty);
            Assert.That(b.Inventory.OpenHandle, Is.Zero);
            Assert.That(b.Loadout.Get(2).Reserve, Is.EqualTo(2 * KitRounds));
            Assert.That(b.ContentsTold, Is.GreaterThan(0));
            Assert.That(other.ContentsTold, Is.Zero);
            match.AssertBooksBalance();
        }

        [Test]
        public void OnlyNearbyPlayers_AreToldAboutAnItem()
        {
            var match = new TestMatch();
            var a = match.Join();
            var far = match.Join(new Vector3(200f, 0f, 0f));
            match.Run(10);
            a.Inventory.Request(InventoryRequestKind.Drop, a.Inventory.Equipment[3].Handle);
            match.Run(30);
            Assert.That(a.Inventory.Ground.Count, Is.EqualTo(1));
            Assert.That(far.Inventory.Ground, Is.Empty);

            far.Feet = new Vector3(30f, 0f, 0f);
            match.Run(10);
            Assert.That(far.Inventory.Ground.Count, Is.EqualTo(1));
            far.Feet = new Vector3(200f, 0f, 0f);
            match.Run(10);
            Assert.That(far.Inventory.Ground, Is.Empty);
        }

        [Test]
        public void LeavingTheMatch_TakesTheItemsAlong_AndLeavesNothingBehind()
        {
            var match = new TestMatch();
            var p = match.Join();
            match.Run(10);
            match.Server.RemovePlayer(p);
            match.Players.Clear();
            match.Run(1);
            match.AssertBooksBalance();
            Assert.That(match.Server.Journal.Total, Is.GreaterThan(0));
            Assert.That(match.Server.World.Index, Is.Empty);
            Assert.That(match.Server.Ground.Things, Is.Empty);
        }

        // ------------------------------------------------------------------ a swap that waits for its tick

        private static int Carbine => Content.WeaponOf(Item("weapon.ar_carbine"));
        private static int BattleRifle => Content.WeaponOf(Item("weapon.ar_battle"));

        /// <summary>A has a battle rifle, B nothing in that slot, and both look into a body with a carbine.</summary>
        private static TestMatch BesideABody(out TestPlayer a, out TestPlayer b)
        {
            var match = new TestMatch();
            a = match.Join(default, BattleRifle);
            b = match.Join(new Vector3(1f, 0f, 0f));
            var dead = match.Join(new Vector3(0f, 0f, 1f), Carbine);
            match.Run(20);
            dead.IsAlive = false;
            match.Server.OnDied(dead);
            match.Run(20);
            a.Inventory.Request(InventoryRequestKind.Open, a.Inventory.Ground.Values.Single().Handle);
            b.Inventory.Request(InventoryRequestKind.Open, b.Inventory.Ground.Values.Single().Handle);
            match.Run(20);
            return match;
        }

        private static ItemView Inside(TestPlayer p, string id) => p.Inventory.OpenItems.First(i => !i.IsEmpty && i.Item == Item(id));

        private static void AssertBothSidesAgree(TestPlayer p)
        {
            Assert.That(p.OwnerState, Is.EqualTo(p.State));
            for (var slot = 0; slot < 4; slot++)
            {
                Assert.That(p.OwnerLoadout.WeaponIndexAt(slot), Is.EqualTo(p.Loadout.WeaponIndexAt(slot)));
                Assert.That(p.OwnerLoadout.Get(slot).Reserve, Is.EqualTo(p.Loadout.Get(slot).Reserve));
            }
        }

        [Test]
        public void ASwapForAWeaponSomebodyElseTook_NeverPutsItInTheHands()
        {
            var match = BesideABody(out var a, out var b);
            var answers = new List<InventoryReply>();
            a.Inventory.Answered += (request, reply, amount) => answers.Add(reply);
            a.Margin = 40;
            var carbine = Inside(a, "weapon.ar_carbine").Handle;
            Assert.That(a.Inventory.Request(InventoryRequestKind.Move, carbine, 0, InventoryPlace.Equipment, 0));
            match.Run(5);
            Assert.That(b.Inventory.Request(InventoryRequestKind.Pickup, carbine));
            for (var i = 0; i < 80; i++)
            {
                match.Run(1);
                Assert.That(a.Loadout.WeaponIndexAt(0), Is.EqualTo(BattleRifle), $"tick {i}");
            }

            Assert.That(answers, Is.EqualTo(new[] { (InventoryReply)InventoryError.ItemGone }));
            Assert.That(b.Inventory.Equipment[0].Handle, Is.EqualTo(carbine));
            Assert.That(b.Inventory.Equipment[0].LoadedRounds, Is.EqualTo(b.Loadout.Get(0).Magazine).And.GreaterThan(0));
            AssertBothSidesAgree(a);
            match.AssertBooksBalance();
        }

        [Test]
        public void ASwapForAWeaponThatWasFiredMeanwhile_HasTheRoundsItReallyHolds()
        {
            var match = BesideABody(out var a, out var b);
            a.Margin = 300;
            var carbine = Inside(a, "weapon.ar_carbine").Handle;
            a.Inventory.Request(InventoryRequestKind.Move, carbine, 0, InventoryPlace.Equipment, 0);
            match.Run(5);
            b.Inventory.Request(InventoryRequestKind.Pickup, carbine);
            match.Run(20);
            var full = b.Loadout.Get(0).Magazine;
            match.Run(60, p => p != b ? TestMatch.Hold(p) : new WeaponInput
            {
                RequestedSlot = 0, RequestedFireMode = FireMode.Auto, Trigger = true, TriggerSeq = p.OwnerState.SeenTriggerSeq,
            });
            b.Inventory.Request(InventoryRequestKind.Move, carbine, 0, InventoryPlace.Open, 0);
            match.Run(40);
            var left = Inside(b, "weapon.ar_carbine").LoadedRounds;
            Assert.That(left, Is.LessThan(full));
            Assert.That(a.Loadout.WeaponIndexAt(0), Is.EqualTo(BattleRifle), "still waiting");

            match.Run(260);
            Assert.That(a.Loadout.WeaponIndexAt(0), Is.EqualTo(Carbine));
            Assert.That(a.State.Slot, Is.Zero);
            Assert.That(a.State.Magazine, Is.EqualTo(left));
            Assert.That(a.Inventory.Equipment[0].LoadedRounds, Is.EqualTo(left));
            AssertBothSidesAgree(a);
            match.AssertBooksBalance();
        }

        [Test]
        public void ARequestThatWaits_IsRefusedOnceTheBodyIsOutOfReach()
        {
            var match = BesideABody(out var a, out _);
            var answers = new List<InventoryReply>();
            a.Inventory.Answered += (request, reply, amount) => answers.Add(reply);
            a.Margin = 40;
            a.Inventory.Request(InventoryRequestKind.Move, Inside(a, "weapon.ar_carbine").Handle, 0, InventoryPlace.Equipment, 0);
            match.Run(5);
            a.Feet = new Vector3(30f, 0f, 0f);
            match.Run(80);
            Assert.That(answers, Is.EqualTo(new[] { InventoryReply.NotOpen }));
            Assert.That(a.Loadout.WeaponIndexAt(0), Is.EqualTo(BattleRifle));
            AssertBothSidesAgree(a);
            match.AssertBooksBalance();
        }

        /// <summary>Moving a gun to its other slot, or dropping it and taking it back, is no faster way to fire it.</summary>
        [Test]
        public void ChangingItems_NeverShortensTheTimeBetweenTwoShots(
            [Values("weapon.sniper_bolt", "weapon.shotgun_pump", "weapon.ar_battle", "weapon.pistol_heavy")] string id, [Values] bool drop)
        {
            Assert.That(Content.TryGet(Content.WeaponOf(Item(id)), out var gun));
            gun.Magazine = (byte)gun.Settings.MagazineSize;
            var loadout = new WeaponLoadout();
            loadout.Set(0, gun);
            var state = LoadoutChangeCodec.SpawnState(0, loadout);
            state.Mode = FireMode.Semi;
            var rate = gun.Settings.RateFor(gun.Settings.ModeOrDefault(FireMode.Semi));
            var last = -1;
            for (var tick = 0; tick < 400; tick++)
            {
                var slot = loadout.Has(0) ? 0 : 1;
                var input = new WeaponInput
                {
                    RequestedSlot = (byte)slot, RequestedFireMode = FireMode.Semi, TriggerSeq = WeaponInput.NextSeq(state.SeenTriggerSeq),
                    Trigger = true,
                };
                var before = state;
                var step = WeaponSimulation.Step(ref state, input, loadout, default);
                loadout.Apply(step, before);
                if (!step.Fired)
                {
                    continue;
                }

                if (last >= 0)
                {
                    Assert.That(tick - last, Is.GreaterThanOrEqualTo(FireTiming.ShotTick(1, rate)));
                }

                last = tick;
                if (state.Magazine == 0)
                {
                    return;
                }

                var away = new LoadoutChange();
                away.Slots.Add(new LoadoutChange.SlotChange { Slot = (byte)slot, From = LoadoutChange.NotFromSlot });
                if (!drop)
                {
                    away.Slots.Add(new LoadoutChange.SlotChange { Slot = (byte)(1 - slot), From = (sbyte)slot });
                }

                gun.Magazine = state.Magazine;
                away.Apply(ref state, ref loadout);
                if (drop)
                {
                    var back = new LoadoutChange();
                    back.Slots.Add(new LoadoutChange.SlotChange { Slot = (byte)slot, From = LoadoutChange.NotFromSlot, Entry = gun });
                    back.Apply(ref state, ref loadout);
                }
            }

            Assert.That(last, Is.GreaterThan(0));
        }

        [Test]
        public void ARestedWeapon_IsDrawnInItsEquipTime()
        {
            Assert.That(Content.TryGet(Carbine, out var gun));
            var loadout = new WeaponLoadout();
            loadout.Set(0, gun);
            var state = LoadoutChangeCodec.SpawnState(0, loadout);
            Assert.That(WeaponSimulation.BusyTicks(state, loadout), Is.Zero);
            WeaponSimulation.TakeOut(ref state, 0, loadout, 0);
            Assert.That(state.PhaseTicks, Is.EqualTo(gun.Settings.EquipTicks));
        }

        [Test]
        public void AThingTakenAndDroppedAgainBetweenTwoFrames_IsDrawnWhereItLies()
        {
            var inventory = new ClientInventory();
            var views = new GameObject("views").AddComponent<GroundViews>();
            try
            {
                views.Begin(Content, inventory);
                var message = new InventoryMessage { HasWorld = true };
                message.Enters.Add(new GroundView { Handle = 7u, Kind = GroundKind.Item, Item = Item("ammo.9mm"), Quantity = 5 });
                inventory.Apply(message);
                views.Draw();
                message.Clear();
                message.HasWorld = true;
                message.Leaves.Add(7u);
                inventory.Apply(message);
                message.Clear();
                message.HasWorld = true;
                var there = new Vector3(3f, 0f, 2f);
                message.Enters.Add(new GroundView { Handle = 7u, Kind = GroundKind.Item, Item = Item("ammo.9mm"), Quantity = 5, Position = there });
                inventory.Apply(message);
                views.Draw();
                Assert.That(views.ViewOf(7u).transform.position, Is.EqualTo(there));
            }
            finally
            {
                Object.DestroyImmediate(views.ViewOf(7u));
                Object.DestroyImmediate(views.gameObject);
            }
        }

        // ------------------------------------------------------------------ V5 in miniature

        /// <summary>
        /// Four players shoot, reload, switch and loot at random, with a delay. The owners' weapon prediction must never be
        /// wrong because of an item, and every item must stay accounted for.
        /// </summary>
        [Test]
        public void LootingAndShooting_NeverMispredicts([Values(1, 2, 3, 4, 5, 6)] int seed, [Values(0, 2, 5)] int delay)
        {
            var match = RandomMatch(seed, delay, margin: 4);
            foreach (var p in match.Players)
            {
                Assert.That(p.Reconciles, Is.GreaterThan(1000));
                Assert.That(p.Changes, Is.GreaterThan(10));
                Assert.That(p.LateChanges, Is.Zero);
                Assert.That(p.Mismatches, Is.Zero, $"player {p.ClientId}: weapon state corrected");
                Assert.That(p.AmmoCorrections, Is.Zero, $"player {p.ClientId}: ammo corrected, of {p.AmmoMessages} messages");
            }
        }

        /// <summary>
        /// A change that arrives too late is replayed by the reconcile that comes with it, so the weapon comparison does not
        /// see it: that is why late changes are counted on their own. Afterwards both sides agree again.
        /// </summary>
        [Test]
        public void LateChanges_AreCorrected([Values(1, 2, 3)] int seed)
        {
            var match = RandomMatch(seed, 3, margin: -2);
            Assert.That(match.Players.Sum(p => p.LateChanges), Is.GreaterThan(0));
        }

        /// <summary>The proof that the zero above means something: without the announcement the owner is wrong.</summary>
        [Test]
        public void WithoutTheAnnouncement_TheOwnerMispredicts()
        {
            var match = new TestMatch();
            var p = match.Join();
            p.LosesChanges = true;
            match.Run(10);
            p.Inventory.Request(InventoryRequestKind.Drop, p.Inventory.Equipment[2].Handle);
            match.Run(30);
            Assert.That(p.Mismatches, Is.GreaterThan(0));
        }

        /// <summary>
        /// The same with swaps in and out of bodies while requests wait long: others are often faster, so the owners are
        /// corrected, but nobody ever holds what is not theirs and the books balance.
        /// </summary>
        [Test]
        public void SwappingWithBodies_KeepsTheBooks([Values(1, 2, 3, 4, 5, 6, 7, 8)] int seed) =>
            RandomMatch(seed, seed % 4, margin: 4 + 15 * (seed % 3), bodies: true);

        internal static TestMatch RandomMatch(int seed, int delay, int margin, bool bodies = false, bool parts = false)
        {
            var random = new System.Random(seed);
            var match = new TestMatch();
            var guns = new[] { "weapon.ar_carbine", "weapon.shotgun_pump", "weapon.ar_battle", "weapon.sniper_bolt" };
            for (var i = 0; i < 4; i++)
            {
                var p = match.Join(new Vector3(i % 2, 0f, i / 2), Content.WeaponOf(Item(guns[i])));
                p.Delay = delay;
                p.Margin = margin;
            }

            if (parts)
            {
                match.Run(10);
                foreach (var p in match.Players)
                {
                    Assert.That(match.Server.DropCrate(p, Content.Parts.Attachments.Select(a => (a.Id, 1)).ToArray()));
                }
            }

            var wanted = new Dictionary<TestPlayer, WeaponInput>();
            for (var tick = 0; tick < 2500; tick++)
            {
                match.Run(1, p =>
                {
                    wanted.TryGetValue(p, out var input);
                    if (random.Next(12) == 0)
                    {
                        input.Trigger = !input.Trigger;
                        input.TriggerSeq = input.Trigger ? WeaponInput.NextSeq(input.TriggerSeq) : input.TriggerSeq;
                    }

                    if (random.Next(40) == 0)
                    {
                        input.ReloadSeq = WeaponInput.NextSeq(input.ReloadSeq);
                    }

                    if (random.Next(50) == 0)
                    {
                        input.RequestedSlot = (byte)random.Next(4);
                        input.RequestedFireMode = (FireMode)random.Next(3);
                    }

                    return wanted[p] = input;
                });

                foreach (var p in match.Players)
                {
                    if (parts && random.Next(12) == 0)
                    {
                        RandomPart(p, random);
                    }
                    else if (random.Next(8) == 0)
                    {
                        RandomRequest(p, random, bodies);
                    }
                }

                if (tick % 50 == 0)
                {
                    match.AssertBooksBalance();
                }

                if (tick % (bodies ? 250 : 600) == (bodies ? 100 : 599))
                {
                    var victim = match.Players[random.Next(4)];
                    victim.IsAlive = false; // both sides at once: the flag's own delay is ADR 005's business
                    match.Server.OnDied(victim);
                    match.Server.RemovePlayer(victim);
                    victim.Spawn();
                    wanted.Remove(victim);
                }
            }

            match.Run(bodies || parts ? 200 : 60); // every announced change has happened and the hands are still
            match.AssertBooksBalance();
            foreach (var p in match.Players)
            {
                for (var slot = 0; slot < 4; slot++)
                {
                    Assert.That(p.OwnerLoadout.WeaponIndexAt(slot), Is.EqualTo(p.Loadout.WeaponIndexAt(slot)));
                    Assert.That(p.OwnerLoadout.Get(slot).Reserve, Is.EqualTo(p.Loadout.Get(slot).Reserve));
                    Assert.That(p.OwnerLoadout.Get(slot).Parts, Is.EqualTo(p.Loadout.Get(slot).Parts));
                }

                Assert.That(p.OwnerState, Is.EqualTo(p.State));
            }

            return match;
        }

        /// <summary>ADR 034: any part on any weapon, mostly one it goes on, or any part off.</summary>
        private static void RandomPart(TestPlayer p, System.Random random)
        {
            var mine = p.Inventory.Equipment.Concat(p.Inventory.Backpack).Where(i => !i.IsEmpty).ToArray();
            var guns = mine.Where(i => Content.WeaponOf(i.Item) >= 0).ToArray();
            if (guns.Length == 0)
            {
                return;
            }

            var gun = guns[random.Next(guns.Length)];
            var parts = mine.Where(i => Content.Catalog[i.Item].PartNumber > 0 &&
                                        (random.Next(10) == 0 || Content.Catalog.PartFits(gun.Item, i.Item))).ToArray();
            if (parts.Length > 0 && random.Next(3) > 0)
            {
                p.Inventory.RequestFit(parts[random.Next(parts.Length)].Handle, gun.Handle);
            }
            else
            {
                var places = Enumerable.Range(0, WeaponParts.Places).Where(n => gun.Parts[n] != 0 || random.Next(20) == 0).ToArray();
                if (places.Length > 0)
                {
                    p.Inventory.RequestUnfit(gun.Handle, places[random.Next(places.Length)]);
                }
            }
        }

        private static void RandomRequest(TestPlayer p, System.Random random, bool bodies)
        {
            if (bodies && p.Inventory.OpenHandle != 0u && random.Next(2) == 0)
            {
                var slot = random.Next(p.Inventory.OpenItems.Count);
                var there = p.Inventory.OpenItems.Where(i => !i.IsEmpty).ToArray();
                if (random.Next(2) == 0)
                {
                    p.Inventory.Request(InventoryRequestKind.Move, p.Inventory.Equipment[random.Next(4)].Handle, 0, InventoryPlace.Open,
                        random.Next(2) == 0 ? random.Next(4) : slot);
                }
                else if (there.Length > 0)
                {
                    p.Inventory.Request(InventoryRequestKind.Move, there[random.Next(there.Length)].Handle, 0, InventoryPlace.Equipment,
                        random.Next(4));
                }

                return;
            }

            var mine = p.Inventory.Equipment.Concat(p.Inventory.Backpack).Where(i => !i.IsEmpty).ToArray();
            var item = mine.Length > 0 ? mine[random.Next(mine.Length)] : default;
            switch (random.Next(7))
            {
                case 0:
                    p.Inventory.Request(InventoryRequestKind.Drop, item.Handle, random.Next(2) * random.Next(1, 20));
                    break;
                case 1:
                    p.Inventory.Request(InventoryRequestKind.Split, item.Handle, random.Next(1, 20));
                    break;
                case 2:
                    p.Inventory.Request(InventoryRequestKind.Move, item.Handle, 0, InventoryPlace.Equipment, random.Next(4));
                    break;
                case 3:
                    p.Inventory.Request(InventoryRequestKind.Move, item.Handle, 0, InventoryPlace.Backpack, random.Next(8));
                    break;
                default:
                    var things = p.Inventory.Ground.Values.ToArray();
                    if (things.Length > 0)
                    {
                        var thing = things[random.Next(things.Length)];
                        if (random.Next(3) > 0 && thing.Position.sqrMagnitude < 36f)
                        {
                            p.Feet = new Vector3(thing.Position.x, p.Feet.y, thing.Position.z); // a thrown weapon is a few steps away
                            p.Yaw = random.Next(360);
                        }

                        p.Inventory.Request(
                            thing.Kind == GroundKind.Item ? InventoryRequestKind.Pickup : InventoryRequestKind.Open, thing.Handle);
                    }

                    foreach (var inside in p.Inventory.OpenItems)
                    {
                        if (!inside.IsEmpty)
                        {
                            p.Inventory.Request(InventoryRequestKind.Pickup, inside.Handle);
                            break;
                        }
                    }

                    break;
            }
        }
    }
}
