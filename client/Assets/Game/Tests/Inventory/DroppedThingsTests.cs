using System.Linq;
using Game.Inventory.Match;
using NUnit.Framework;
using UnityEngine;

namespace Game.Inventory.Tests
{
    /// <summary>How much may lie around, and whose things go first (ADR 007 I6).</summary>
    public sealed class DroppedThingsTests
    {
        // No weapon of the starter kit uses them, so a drop never waits for the weapon step.
        private static readonly int Round = TestMatch.Content.Catalog.IndexOf("ammo.45acp");
        private static readonly int Axe = TestMatch.Content.Catalog.IndexOf("weapon.melee_fireaxe");

        private static int Lying(TestMatch match, int item) =>
            match.Server.Ground.Things.Values.Count(t => t.Kind == GroundKind.Item && t.ItemType == item);

        private static TestPlayer JoinAndDropTheAxe(TestMatch match)
        {
            var player = match.Join();
            match.Run(10);
            Assert.That(player.Inventory.Request(InventoryRequestKind.Drop, player.Inventory.Equipment[(int)EquipSlot.Melee].Handle));
            match.Run(30);
            Assert.That(Lying(match, Axe), Is.EqualTo(1));
            return player;
        }

        private static void GiveRounds(TestMatch match, TestPlayer player, int count)
        {
            Assert.That(match.Server.DropCrate(player, new[] { ("ammo.45acp", count) }));
            match.Run(10);
            var crate = player.Inventory.Ground.Values.First(g => g.Kind == GroundKind.Crate && g.Quantity > 0);
            Assert.That(player.Inventory.Request(InventoryRequestKind.Open, crate.Handle));
            match.Run(10);
            foreach (var handle in player.Inventory.OpenItems.Where(i => !i.IsEmpty).Select(i => i.Handle).ToArray())
            {
                player.Inventory.Request(InventoryRequestKind.Pickup, handle);
                match.Run(10);
            }

            Assert.That(player.Inventory.Count(Round), Is.EqualTo(count));
        }

        /// <summary>As fast as the server lets a changed client do it, one round at a time.</summary>
        private static void DropSingles(TestMatch match, TestPlayer player, int count)
        {
            for (var i = 0; i < count; i++)
            {
                var stack = player.Inventory.Backpack.First(s => !s.IsEmpty && s.Item == Round);
                player.Send(new InventoryRequest { Id = (byte)i, Kind = InventoryRequestKind.Drop, Handle = stack.Handle, Amount = 1 });
                match.Run(5);
            }

            match.Run(5);
            Assert.That(player.Inventory.Count(Round), Is.Zero, "every one was dropped");
        }

        [Test]
        public void SingleRounds_PushOutTheOldestOfTheSamePlayer_NeverAnothersThings()
        {
            var match = new TestMatch();
            var a = JoinAndDropTheAxe(match);
            var b = match.Join(new Vector3(2f, 0f, 0f));
            match.Run(10);
            GiveRounds(match, b, 1);
            DropSingles(match, b, 1);
            var first = match.Server.Ground.Things.Values.Single(t => t.ItemType == Round).Handle;

            GiveRounds(match, b, InventoryServer.MaxDroppedEach + 5);
            DropSingles(match, b, InventoryServer.MaxDroppedEach + 5);
            Assert.That(Lying(match, Round), Is.EqualTo(InventoryServer.MaxDroppedEach));
            Assert.That(match.Server.Ground.Things.ContainsKey(first), Is.False, "its oldest went first");
            Assert.That(match.Server.DroppedBy(match.Server.CharacterIdOf(a)), Is.EqualTo(1));
            Assert.That(Lying(match, Axe), Is.EqualTo(1));
            match.AssertBooksBalance();
        }

        [Test]
        public void AboveTheLimitOfTheServer_ItCostsWhoeverHasTheMostThere()
        {
            var match = new TestMatch(s => s.DropLimit = 20);
            JoinAndDropTheAxe(match);
            var b = match.Join(new Vector3(2f, 0f, 0f));
            var c = match.Join(new Vector3(-2f, 0f, 0f));
            match.Run(10);
            GiveRounds(match, b, 14);
            GiveRounds(match, c, 14);
            DropSingles(match, b, 14);
            DropSingles(match, c, 14);

            var (ofB, ofC) = (match.Server.DroppedBy(match.Server.CharacterIdOf(b)), match.Server.DroppedBy(match.Server.CharacterIdOf(c)));
            Assert.That(Lying(match, Axe), Is.EqualTo(1), "the oldest of all, but its owner has only this one there");
            Assert.That(ofB + ofC, Is.EqualTo(19));
            Assert.That(Mathf.Abs(ofB - ofC), Is.EqualTo(1), "both have as much of the room");
            match.AssertBooksBalance();
        }

        [Test]
        public void LeavingAndComingBackAsSomebodyNew_GivesNoRoomOfTheOthers()
        {
            var match = new TestMatch(s => s.DropLimit = 20);
            JoinAndDropTheAxe(match);
            var b = match.Join(new Vector3(2f, 0f, 0f));
            match.Run(10);
            for (var life = 0; life < 3; life++)
            {
                GiveRounds(match, b, 12);
                DropSingles(match, b, 12);
                match.Server.RemovePlayer(b);
                b.Spawn();
                match.Run(10);
            }

            Assert.That(Lying(match, Axe), Is.EqualTo(1));
            Assert.That(Lying(match, Round), Is.EqualTo(19));
            match.AssertBooksBalance();
        }

        [Test]
        public void WhatSomebodyTook_IsNoLongerOneOfTheDroppers()
        {
            var match = new TestMatch();
            var a = JoinAndDropTheAxe(match);
            var b = match.Join();
            var (idA, idB) = (match.Server.CharacterIdOf(a), match.Server.CharacterIdOf(b));
            Assert.That(match.Server.DroppedBy(idA), Is.EqualTo(1));

            var axe = match.Server.Ground.Things.Values.Single();
            b.Feet = axe.Position;
            match.Run(10);
            Assert.That(b.Inventory.Request(InventoryRequestKind.Pickup, axe.Handle));
            match.Run(30);
            Assert.That(match.Server.DroppedBy(idA), Is.Zero);

            Assert.That(b.Inventory.Request(InventoryRequestKind.Drop, axe.Handle));
            match.Run(30);
            Assert.That((match.Server.DroppedBy(idA), match.Server.DroppedBy(idB)), Is.EqualTo((0, 1)));
            match.AssertBooksBalance();
        }
    }
}
