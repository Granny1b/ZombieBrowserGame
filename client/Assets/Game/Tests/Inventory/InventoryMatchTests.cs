using System.Collections.Generic;
using System.Linq;
using Game.Inventory.Match;
using Game.Net.Combat;
using NUnit.Framework;
using UnityEngine;

namespace Game.Inventory.Tests
{
    /// <summary>ADR 007 round 2 without the network library: requests, what clients are told, and the weapons from items.</summary>
    public sealed class InventoryMatchTests
    {
        private static ItemContent Content => TestMatch.Content;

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
            Assert.That(p.Inventory.Count(Item("ammo.9mm")), Is.EqualTo(15));
            Assert.That(p.State.Slot, Is.EqualTo((int)EquipSlot.Sidearm));
            Assert.That(p.State.Magazine, Is.EqualTo(15));
            Assert.That(p.Loadout.Get(2).Reserve, Is.EqualTo(15));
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

            // B has no free sidearm slot: the pistol goes to the backpack with the rounds that were in it.
            Assert.That(b.Inventory.Request(InventoryRequestKind.Pickup, OnGround(b, "weapon.pistol_light").Handle));
            match.Run(30);
            Assert.That(b.Inventory.Backpack.Single(i => !i.IsEmpty && i.Item == Item("weapon.pistol_light")).LoadedRounds, Is.EqualTo(15));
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
        public void ABody_HoldsEverything_IsSecretUntilOpened_AndDisappearsWhenEmpty()
        {
            var match = new TestMatch();
            var a = match.Join();
            var b = match.Join(new Vector3(1.5f, 0f, 0f));
            match.Run(10);
            a.IsAlive = false;
            match.Server.OnDied(a);
            match.Run(10);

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
            Assert.That(b.Loadout.Get(2).Reserve, Is.EqualTo(30));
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

        private static TestMatch RandomMatch(int seed, int delay, int margin)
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
                    if (random.Next(8) == 0)
                    {
                        RandomRequest(p, random);
                    }
                }

                if (tick % 50 == 0)
                {
                    match.AssertBooksBalance();
                }

                if (tick % 600 == 599)
                {
                    var victim = match.Players[random.Next(4)];
                    victim.IsAlive = false; // both sides at once: the flag's own delay is ADR 005's business
                    match.Server.OnDied(victim);
                    match.Server.RemovePlayer(victim);
                    victim.Spawn();
                    wanted.Remove(victim);
                }
            }

            match.Run(60);
            match.AssertBooksBalance();
            foreach (var p in match.Players)
            {
                for (var slot = 0; slot < 4; slot++)
                {
                    Assert.That(p.OwnerLoadout.WeaponIndexAt(slot), Is.EqualTo(p.Loadout.WeaponIndexAt(slot)));
                    Assert.That(p.OwnerLoadout.Get(slot).Reserve, Is.EqualTo(p.Loadout.Get(slot).Reserve));
                }

                Assert.That(p.OwnerState, Is.EqualTo(p.State));
            }

            return match;
        }

        private static void RandomRequest(TestPlayer p, System.Random random)
        {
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
