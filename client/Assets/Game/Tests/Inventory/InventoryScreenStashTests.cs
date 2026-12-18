using System.Linq;
using Game.Net;
using Game.UI;
using NUnit.Framework;
using UnityEngine;

namespace Game.Inventory.Tests
{
    /// <summary>The own stash on the inventory screen (ADR 020): pages, dragging, and what happens when it closes.</summary>
    public sealed partial class InventoryScreenTests
    {
        private static readonly Vector3 NextToTheChest = new Vector3(9f, 0f, 1f);

        private static ItemSpot Stash(int slot = -1) => new ItemSpot(ItemArea.Open, slot);

        private static Vector2 Button(InventoryScreen screen, string sign)
        {
            var rect = (RectTransform)screen.Slots[0].Root.root.GetComponentsInChildren<UnityEngine.UI.Text>(true).Single(t => t.text == sign).transform.parent;
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            return (corners[0] + corners[2]) * 0.5f;
        }

        private static bool Shows(InventoryScreen screen, string text) =>
            screen.Slots[0].Root.root.GetComponentsInChildren<UnityEngine.UI.Text>().Any(t => t.text.Contains(text));

        private InventoryScreen OpenStash(out TestMatch match, out TestPlayer p, out uint chest, ref float now)
        {
            match = new TestMatch();
            chest = match.Server.AddChest(new Vector3(9f, 0.8f, 0f));
            p = match.Join(NextToTheChest);
            match.Run(10);
            var screen = Screen(p.Inventory);
            screen.OpenContainer(chest, now);
            match.Run(10);
            Step(screen, p, now += 1f);
            Step(screen, p, now += 0.1f);
            Assert.That(Shows(screen, "YOUR STASH  0 / 200"));
            return screen;
        }

        [Test]
        public void ATrackpad_TurnsOnePage_AndTheButtonsTurnTheRest()
        {
            using var map = new SafeMap();
            var now = 0f;
            var screen = OpenStash(out var match, out var p, out _, ref now);
            Assert.That((screen.Page, screen.Pages), Is.EqualTo((0, 5)));
            var pack = FirstPacked(p.Inventory);
            var ammo = p.Inventory.Backpack[pack];
            Drag(screen, p, Centre(screen, Pack(pack)), Centre(screen, Stash(3)), false, ref now);
            match.Run(20);
            Assert.That(p.Inventory.OpenItems[3].Quantity, Is.EqualTo(ammo.Quantity));
            Step(screen, p, now += 0.1f);
            Assert.That(Shows(screen, "YOUR STASH  1 / 200"));

            // Picked up on the first page, the page turned with the wheel, put down on the second.
            Step(screen, p, now += 0.1f, Mouse(Centre(screen, Stash(3)), down: true, held: true));
            var middle = Centre(screen, Stash(9));
            Step(screen, p, now += 0.1f, Mouse(middle, held: true));
            var wheel = Mouse(middle, held: true);
            wheel.Wheel = 1;
            Step(screen, p, now += 0.5f, wheel);
            for (var i = 0; i < 6; i++)
            {
                Step(screen, p, now += 0.01f, wheel); // a trackpad is not done yet
            }

            Assert.That(screen.Page, Is.EqualTo(1));
            Step(screen, p, now += 0.01f, Mouse(middle, held: true));
            Step(screen, p, now += 0.01f, Mouse(Centre(screen, Stash(InventoryScreen.LeftCells + 9)), up: true));
            match.Run(10);
            Assert.That(p.Inventory.OpenItems[3].IsEmpty);
            Assert.That(p.Inventory.OpenItems[InventoryScreen.LeftCells + 9].Quantity, Is.EqualTo(ammo.Quantity));

            for (var page = 2; page <= 5; page++)
            {
                Click(screen, p, Button(screen, ">"), ref now);
                Step(screen, p, now += 0.1f);
                Assert.That(screen.Page, Is.EqualTo(Mathf.Min(page, 4)));
            }

            Assert.That(screen.Slots.Count(s => s.Spot.Area == ItemArea.Open && s.Root.gameObject.activeSelf), Is.EqualTo(200 - 4 * InventoryScreen.LeftCells));

            // On the last page the wheel does nothing: the click that comes with it counts.
            var weapon = Centre(screen, Worn(EquipSlot.Melee));
            Step(screen, p, now += 0.5f, new InventoryScreen.Input { HasMouse = true, At = weapon, Wheel = 1, Right = true });
            match.Run(40);
            Assert.That(p.Inventory.OpenItems.Count(i => !i.IsEmpty), Is.EqualTo(2));
            match.AssertBooksBalance();
        }

        /// <summary>P6 report: a long name ("Light pistol") wrapped onto the round count in the narrow stash cells.</summary>
        [Test]
        public void ALongName_NeverRunsOntoTheCount()
        {
            using var map = new SafeMap();
            var now = 0f;
            var screen = OpenStash(out var match, out var p, out _, ref now);
            Drag(screen, p, Centre(screen, Worn(EquipSlot.Sidearm)), Centre(screen, Stash(2)), false, ref now);
            match.Run(20);
            Step(screen, p, now += 0.1f);
            var cell = screen.Slots.Single(s => s.Spot.Equals(Stash(2)));
            Assert.That(cell.Count.text, Does.Contain("/"), "a weapon with its rounds");
            var name = cell.Name.rectTransform;
            Assert.That(name.offsetMin.y, Is.GreaterThanOrEqualTo(InventoryScreen.CountLine), "the name stays above the count");
            Assert.That(cell.Count.rectTransform.offsetMin.y + cell.Count.fontSize * 1.2f, Is.LessThanOrEqualTo(InventoryScreen.CountLine + 1f));
            Assert.That(cell.Name.verticalOverflow, Is.EqualTo(VerticalWrapMode.Truncate));
            Assert.That(cell.Name.resizeTextForBestFit, Is.True);

            Drag(screen, p, Centre(screen, Stash(2)), Centre(screen, Worn(EquipSlot.Sidearm)), false, ref now);
            match.Run(20);
            Step(screen, p, now += 0.1f);
            Assert.That(cell.Name.rectTransform.offsetMin.y, Is.EqualTo(4f), "an empty cell centres its words again");
        }

        /// <summary>The player walks on while it drags something into the stash: it must not end on the ground.</summary>
        [Test]
        public void WhenTheStashCloses_WhatWasOnItsWayThere_StaysWithThePlayer()
        {
            using var map = new SafeMap();
            var now = 0f;
            var screen = OpenStash(out var match, out var p, out _, ref now);
            var pack = FirstPacked(p.Inventory);
            var to = Centre(screen, Stash(3));
            Step(screen, p, now += 0.1f, Mouse(Centre(screen, Pack(pack)), down: true, held: true));
            Step(screen, p, now += 0.1f, Mouse(to, held: true));
            p.Feet = new Vector3(11f, 0f, 0f);
            match.Run(10);
            Assert.That(p.Inventory.IsStashOpen, Is.False);
            var requests = p.Inventory.Requests;
            Step(screen, p, now += 0.1f, Mouse(to, held: true));
            Step(screen, p, now += 0.1f, Mouse(to, up: true));
            Assert.That(p.Inventory.Requests, Is.EqualTo(requests));
            Assert.That(p.Inventory.Backpack[pack].IsEmpty, Is.False);
            Assert.That(screen.IsOpen, "a click meant for it would fire the weapon");
        }

        [Test]
        public void F_OpensTheStash_AndClosesIt_AndNeverTakesAll()
        {
            using var map = new SafeMap();
            var now = 0f;
            var screen = OpenStash(out var match, out var p, out var chest, ref now);
            Drag(screen, p, Centre(screen, Pack(FirstPacked(p.Inventory))), Centre(screen, Stash(3)), false, ref now);
            match.Run(20);
            Assert.That(p.Inventory.OpenItems[3].IsEmpty, Is.False);
            var f = new InventoryScreen.Input { TakeAll = true };
            Step(screen, p, now += 0.1f, f);
            Assert.That(screen.IsOpen, Is.False);
            match.Run(10);
            Assert.That(p.Inventory.IsStashOpen, Is.False);

            // F twice: the second one arrives with the answer.
            screen.OpenContainer(chest, now += 1f);
            match.Run(10);
            var requests = p.Inventory.Requests;
            Step(screen, p, now += 0.2f, f);
            for (var i = 0; i < 20; i++)
            {
                match.Run(5);
                Step(screen, p, now += 0.2f);
            }

            Assert.That(p.Inventory.Requests - requests, Is.LessThanOrEqualTo(1), "at most the request to close it");
            Assert.That(p.Inventory.Backpack.All(i => i.IsEmpty), "nothing came out");
            match.AssertBooksBalance();
        }
    }
}
