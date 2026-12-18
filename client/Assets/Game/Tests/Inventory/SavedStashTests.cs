using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Inventory.Server;
using Game.Net;
using Game.Persistence;
using Game.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Game.Inventory.Tests
{
    /// <summary>The stash of a saved character (ADR 020), and how the inventory screen shows it.</summary>
    public sealed partial class SavedCharacterTests
    {
        private SafeMap _safe;
        private GameObject _hud;
        private float _hudTime = 1f;

        [TearDown]
        public void EndTheSafeZone()
        {
            _safe?.Dispose();
            _safe = null;
            if (_hud != null)
            {
                Object.DestroyImmediate(_hud);
            }

            GameScreens.Clear();
            Player.PlayerInputSampler.CloseScreens();
        }

        private TestPlayer JoinAtTheChest(string character, out uint chest)
        {
            _safe ??= new SafeMap();
            chest = _match.Server.AddChest(new Vector3(0f, 0.8f, 1f));
            return Join(character);
        }

        private void OpenStash(TestPlayer player, uint chest)
        {
            Assert.That(player.Inventory.Request(InventoryRequestKind.Open, chest));
            Run(10);
        }

        /// <summary>What the API has in the stash: thing, slot, amount, rounds in it.</summary>
        private string[] Stored(string character) => _api.Carried(_api.AccountOf(character))
            .Select(i => Regex.Replace(i, @"^(\S+) +(\d+) x(\d+) .* (\d+)$", "$1 $2 x$3 $4")).ToArray();

        [Test]
        public void TheStash_IsSaved_AndSurvivesDeathAndANewServer()
        {
            var character = _api.NewCharacter();
            _api.GiveStash(character, "helmet.combat", 150);
            var player = JoinAtTheChest(character, out var chest);
            OpenStash(player, chest);
            Assert.That(player.Inventory.OpenItems[150].Item, Is.EqualTo(Index("helmet.combat")));
            var ammo = player.Inventory.Backpack.First(i => !i.IsEmpty);
            var pistol = player.Inventory.Equipment[(int)EquipSlot.Sidearm];
            Assert.That(player.Inventory.Request(InventoryRequestKind.Move, ammo.Handle, 5, InventoryPlace.Open, 42));
            Assert.That(player.Inventory.Request(InventoryRequestKind.Move, pistol.Handle, 0, InventoryPlace.Open, 43));
            Run(60);
            var stored = new[] { "ammo.9mm 42 x5 0", "helmet.combat 150 x1 0", $"weapon.pistol_light 43 x1 {PistolMagazine}" };
            Assert.That(Stored(character), Is.EqualTo(stored));
            Assert.That(_api.Carried(character), Has.Count.EqualTo(2));

            player.IsAlive = false;
            _match.Server.OnDied(player);
            Run(60);
            Assert.That(_api.Carried(character), Is.Empty);
            Remove(player);
            player = Spawn(player.ClientId);
            OpenStash(player, chest);
            Assert.That(player.Inventory.OpenItems.Count(i => !i.IsEmpty), Is.EqualTo(3), "the same stash in the next life");
            Leave(player);
            Assert.That(Stored(character), Is.EqualTo(stored));
            Assert.That(_match.Server.World.Containers.Any(c => c.Kind == ContainerKind.Stash), Is.False);

            _api.Restart();
            StartServer();
            player = JoinAtTheChest(character, out chest);
            OpenStash(player, chest);
            Assert.That(player.Inventory.Request(InventoryRequestKind.Pickup, player.Inventory.OpenItems[43].Handle));
            Run(60);
            Assert.That(_api.Carried(character).Count(i => i.StartsWith("weapon.pistol_light")), Is.EqualTo(2), "the new life's own, and this one");
            Assert.That(Stored(character), Is.EqualTo(stored.Take(2)));
            _match.AssertBooksBalance();
        }

        [Test]
        public void AnUnknownItemInTheStash_LocksItsSlot_AndKeepsNobodyOut()
        {
            var character = _api.NewCharacter();
            _api.GiveStash(character, "weapon.from_the_future", 1);
            LogAssert.ignoreFailingMessages = true; // it is told loudly
            var player = JoinAtTheChest(character, out var chest);
            OpenStash(player, chest);
            Assert.That(player.Inventory.LockOf(1), Is.EqualTo(StashLock.NeedsUpdate));
            Assert.That(player.Inventory.CanPutInto(1), Is.False);

            // Onto it by name, from a client that does not look; then two things without a slot, which go around it.
            player.Send(new InventoryRequest
            {
                Id = 90, Kind = InventoryRequestKind.Move, Handle = player.Inventory.Equipment[2].Handle, Place = InventoryPlace.Open, Slot = 1,
            });
            Run(60);
            Assert.That(player.Inventory.Equipment[2].IsEmpty, Is.False);
            foreach (var slot in new[] { 2, 3 })
            {
                Assert.That(player.Inventory.Request(InventoryRequestKind.Move, player.Inventory.Equipment[slot].Handle, 0, InventoryPlace.Open,
                    InventoryRequest.AnySlot));
                Run(60);
            }

            Assert.That(Enumerable.Range(0, 200).Where(i => !player.Inventory.OpenItems[i].IsEmpty), Is.EqualTo(new[] { 0, 2 }));
            var screen = StashScreen(player, chest);
            Assert.That(screen.Slots[1].Name.text, Is.EqualTo("Locked"));
            Assert.That(screen.Slots[0].IsEmpty || screen.Slots[2].IsEmpty, Is.False);
            screen.Close(false);
            Run(30);
            Leave(player);
            Assert.That(Stored(character), Has.Member("weapon.from_the_future 1 x1 0"));
            Assert.That(Stored(character), Has.Length.EqualTo(3));
            Assert.That(_match.Server.Saving, Is.EqualTo(SaveStatus.Ready));
            _match.AssertBooksBalance();
        }

        [Test]
        public void WhileNothingCanBeSaved_TheStashIsClosed()
        {
            var player = JoinAtTheChest(_api.NewCharacter(), out var chest);
            OpenStash(player, chest);
            Assert.That(player.Inventory.IsStashOpen);
            _api.IsDown = true;
            Shoot(player, 1);
            Run(40 * 30);
            Assert.That(_match.Server.Saving, Is.EqualTo(SaveStatus.Stalled));
            Assert.That(player.Inventory.OpenHandle, Is.Zero);
            var answers = new List<InventoryReply>();
            player.Inventory.Answered += (_, reply, _) => answers.Add(reply);
            OpenStash(player, chest);
            Assert.That(answers, Is.EqualTo(new[] { InventoryReply.StashClosed }));

            _api.IsDown = false;
            Run(30 * 30);
            OpenStash(player, chest);
            Assert.That(player.Inventory.IsStashOpen);
            _match.AssertBooksBalance();
        }

        /// <summary>The API falls silent between the request and the tick of the weapon change.</summary>
        [Test]
        public void ADepositThatWaits_DoesNotGoIn_WhenNothingIsSavedAnyMore()
        {
            var player = JoinAtTheChest(_api.NewCharacter(), out var chest);
            OpenStash(player, chest);
            var answers = new List<InventoryReply>();
            player.Inventory.Answered += (_, reply, _) => answers.Add(reply);
            player.Margin = 45 * 30;
            Assert.That(player.Inventory.Request(InventoryRequestKind.Move, player.Inventory.Equipment[2].Handle, 0, InventoryPlace.Open, 3));
            Run(10);
            _api.IsDown = true;
            Shoot(player, 1);
            Run(40 * 30);
            Assert.That(_match.Server.Saving, Is.EqualTo(SaveStatus.Stalled));
            Run(10 * 30);
            Assert.That(answers, Is.EqualTo(new[] { InventoryReply.StashClosed }));
            Assert.That(player.Inventory.Equipment[2].IsEmpty, Is.False);
            _match.AssertBooksBalance();
        }

        /// <summary>Another window takes the character over while its stash is open: the new one starts with a closed stash, the same one, and every thing is there once.</summary>
        [Test]
        public void ATakeOver_WithTheStashOpen_KeepsOneStash()
        {
            var character = _api.NewCharacter();
            var player = JoinAtTheChest(character, out var chest);
            OpenStash(player, chest);
            var ammo = player.Inventory.Backpack.First(i => !i.IsEmpty);
            Assert.That(player.Inventory.Request(InventoryRequestKind.Move, ammo.Handle, 5, InventoryPlace.Open, 2));
            Run(20);
            player.Margin = 400;
            Assert.That(player.Inventory.Request(InventoryRequestKind.Move, player.Inventory.Equipment[2].Handle, 0, InventoryPlace.Open, 3));
            Run(5);
            Assert.That(Ask(++_lastClient, character, page: 2), Is.EqualTo(JoinRefusal.None));
            var next = Spawn(_lastClient);
            Run(450);
            Assert.That(_match.Server.World.Containers.Count(c => c.Kind == ContainerKind.Stash), Is.EqualTo(1));
            Assert.That(next.Inventory.OpenHandle, Is.Zero);
            OpenStash(next, chest);
            Assert.That(Enumerable.Range(0, 200).Where(i => !next.Inventory.OpenItems[i].IsEmpty), Is.EqualTo(new[] { 2 }));
            Assert.That(next.Inventory.Equipment[2].IsEmpty, Is.False);
            _match.AssertBooksBalance();
        }

        [Test]
        public void ASmallerLimit_LetsThingsOnlyOut()
        {
            var character = _api.NewCharacter();
            _api.StashSlots = 4;
            _api.GiveStash(character, "helmet.combat", 9);
            var player = JoinAtTheChest(character, out var chest);
            OpenStash(player, chest);
            Assert.That(player.Inventory.OpenUsable, Is.EqualTo(4));
            Assert.That(player.Inventory.CanPutInto(3) && !player.Inventory.CanPutInto(4) && !player.Inventory.CanPutInto(9));
            var screen = StashScreen(player, chest);
            Assert.That(Enumerable.Range(0, InventoryScreen.LeftCells).Where(i => screen.Slots[i].Root.gameObject.activeSelf),
                Is.EqualTo(new[] { 0, 1, 2, 3, 9 }));
            foreach (var slot in new byte[] { 4, 9 }) // a changed client: into a free slot above the limit, and in exchange for what is there
            {
                player.Send(new InventoryRequest
                {
                    Id = (byte)(100 + slot), Kind = InventoryRequestKind.Move, Handle = player.Inventory.Equipment[2].Handle, Place = InventoryPlace.Open, Slot = slot,
                });
                Run(60);
                Assert.That(Stored(character), Is.EqualTo(new[] { "helmet.combat 9 x1 0" }));
                Assert.That(player.Inventory.Equipment[2].IsEmpty, Is.False);
            }

            Assert.That(player.Inventory.Request(InventoryRequestKind.Pickup, player.Inventory.OpenItems[9].Handle));
            Run(60); // it is sent once a second
            Assert.That(_api.Carried(character), Has.Some.StartsWith("helmet.combat"));
            screen.Close(false);
        }

        // ------------------------------------------------------------------ the screen

        private InventoryScreen StashScreen(TestPlayer player, uint chest)
        {
            _hud = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            ((RectTransform)_hud.transform).sizeDelta = new Vector2(1920f, 1080f);
            var screen = new InventoryScreen(player.Inventory, new ContainerLooter(player.Inventory), (RectTransform)_hud.transform,
                Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"), null);
            if (player.Inventory.OpenHandle != 0u)
            {
                player.Inventory.Request(InventoryRequestKind.Close, chest);
                Run(10);
            }

            screen.OpenContainer(chest, _hudTime);
            for (var i = 0; i < 4; i++)
            {
                Look(screen, player);
            }

            return screen;
        }

        private void Look(InventoryScreen screen, TestPlayer player, InventoryScreen.Input input = default)
        {
            Run(2);
            _hudTime += 0.1f;
            screen.Step(TestMatch.Content, input, true, player.Feet, player.Eye, HeldWeapon.None, string.Empty, _hudTime);
        }

        private static InventoryScreen.Input Mouse(Vector2 at, bool down = false, bool held = false, bool up = false, int wheel = 0) =>
            new InventoryScreen.Input { HasMouse = true, At = at, Down = down, Held = held, Up = up, Wheel = wheel };

        private static Vector2 Middle(InventoryScreen screen, int cell)
        {
            var corners = new Vector3[4];
            screen.Slots[cell].Root.GetWorldCorners(corners);
            return (corners[0] + corners[2]) * 0.5f;
        }

        [Test]
        public void TheScreen_ShowsTheStashInPages_AndADragGoesFromOneToAnother()
        {
            const int cells = InventoryScreen.LeftCells;
            var character = _api.NewCharacter();
            _api.GiveStash(character, "helmet.combat", 2);
            _api.GiveStash(character, "armor.vest_light", cells + 5);
            var player = JoinAtTheChest(character, out var chest);
            var screen = StashScreen(player, chest);
            Assert.That((screen.Page, screen.Pages), Is.EqualTo((0, 5)));
            Assert.That(screen.Slots[2].Item.Item, Is.EqualTo(Index("helmet.combat")));
            Assert.That(screen.Slots.Take(cells).Count(s => !s.IsEmpty), Is.EqualTo(1));

            // Take hold of the helmet, turn the page with the wheel, let go there.
            Look(screen, player, Mouse(Middle(screen, 2), down: true, held: true));
            Look(screen, player, Mouse(Middle(screen, 9), held: true));
            Look(screen, player, Mouse(Middle(screen, 9), held: true, wheel: 1));
            Assert.That(screen.Page, Is.EqualTo(1));
            Look(screen, player, Mouse(Middle(screen, 9), held: true));
            Assert.That(screen.Slots[5].Item.Item, Is.EqualTo(Index("armor.vest_light")));
            Look(screen, player, Mouse(Middle(screen, 9), up: true));
            Run(10);
            Look(screen, player);
            Assert.That(player.Inventory.OpenItems[cells + 9].Item, Is.EqualTo(Index("helmet.combat")));
            Assert.That(player.Inventory.OpenItems[2].IsEmpty);
            Assert.That(screen.Slots[9].Item.Item, Is.EqualTo(Index("helmet.combat")));

            // A button held on a thing, the page turned without a drag: what is under the pointer now must not be taken for it.
            var requests = player.Inventory.Requests;
            Look(screen, player, Mouse(Middle(screen, 5), down: true, held: true));
            Look(screen, player, Mouse(Middle(screen, 5), held: true, wheel: -1));
            Look(screen, player, Mouse(Middle(screen, 5), up: true));
            Assert.That(player.Inventory.Requests, Is.EqualTo(requests));

            // The last page ends where the stash ends, and there is nothing behind it.
            for (var i = 0; i < 9; i++)
            {
                Look(screen, player, Mouse(Vector2.zero, wheel: 1));
            }

            Look(screen, player);
            Assert.That(screen.Page, Is.EqualTo(4));
            Assert.That(screen.Slots.Take(cells).Count(s => s.Root.gameObject.activeSelf), Is.EqualTo(200 - 4 * cells));

            // "Take all" is not for the stash: F closes the screen.
            Look(screen, player, new InventoryScreen.Input { TakeAll = true });
            Run(60);
            Assert.That(screen.IsOpen, Is.False);
            Assert.That(Stored(character), Has.Length.EqualTo(2));
            _match.AssertBooksBalance();
        }
    }
}
