using System;
using System.Collections.Generic;
using System.Linq;
using Game.Inventory.Match;
using Game.Net.Combat;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Inventory.Tests
{
    /// <summary>
    /// ADR 023 S4 on the match server: an item with a use time is started by the use handler and used up only through
    /// <see cref="IItemUses.ConsumeForUse"/>; without a handler, or without a use time, it goes at once as before. The
    /// bandage gets its use values here: the committed assets are the owner's.
    /// </summary>
    public sealed class TimedUseTests
    {
        private sealed class FakeHandler : IItemUseHandler
        {
            public InventoryReply Answer = InventoryReply.UseStarted;
            public readonly List<ItemUseStart> Started = new List<ItemUseStart>();

            public InventoryReply Begin(in ItemUseStart use)
            {
                Started.Add(use);
                return Answer;
            }
        }

        private readonly List<Object> _made = new List<Object>();
        private readonly InventoryMessage _message = new InventoryMessage();
        private ItemContent _content;
        private InventoryServer _server;
        private TestPlayer _player;
        private int _now;
        private byte _requestId;

        private int Bandage => _content.Catalog.IndexOf("med.bandage");
        private int Beans => _content.Catalog.IndexOf("food.beans");

        [SetUp]
        public void SetUp()
        {
            // NUnit keeps one fixture object for all its tests: the clock and the request ids start again here.
            _now = 0;
            _requestId = 200; // far from the ids the client's own requests take
            var committed = TestMatch.Content; // loads the committed content once, as every match test does
            var catalog = Object.Instantiate(ItemCatalogDefinition.Load());
            _made.Add(catalog);
            catalog.Items = catalog.Items.Select(item =>
            {
                if (item == null || item.Id != "med.bandage" && item.Id != "food.beans")
                {
                    return item;
                }

                var copy = Object.Instantiate(item);
                _made.Add(copy);
                var bandage = item.Id == "med.bandage";
                copy.UseSeconds = bandage ? 3f : 0f; // beans stay an instant use
                copy.HealHp = bandage ? 5 : 0;
                copy.StopsBleeding = bandage;
                copy.FoodPercent = 0;
                copy.WaterPercent = 0;
                return copy;
            }).ToArray();
            _content = new ItemContent(catalog, committed.Weapons);
            _server = new InventoryServer();
            _server.Begin(_content, new InventoryLaunchOptions { NoLoot = true });
            _player = new TestPlayer(_server, 1);
            Run(10);
            Assert.That(_server.DropCrate(_player, new[] { ("med.bandage", 3), ("food.beans", 2) }));
            Run(5);
            _player.Inventory.Request(InventoryRequestKind.Open, _player.Inventory.Ground.Values.Single().Handle);
            Run(10);
            while (_player.Inventory.OpenItems.Any(i => !i.IsEmpty) && _now < 300)
            {
                _player.Inventory.Request(InventoryRequestKind.Pickup, _player.Inventory.OpenItems.First(i => !i.IsEmpty).Handle);
                Run(15);
            }

            Assert.That((Count(Bandage), Count(Beans)), Is.EqualTo((3, 2)));
        }

        [TearDown]
        public void TearDown()
        {
            ItemUses.Handler = null;
            BotLooter.Needs = null;
            BotLooter.WeaponBusy = false;
            ClientCombatEvents.RaiseLocalHealth(-1);
            foreach (var made in _made)
            {
                Object.DestroyImmediate(made);
            }

            _made.Clear();
        }

        private void Run(int ticks)
        {
            for (var i = 0; i < ticks; i++)
            {
                _now++;
                _player.Step(_now, TestMatch.Hold(_player));
                _server.Tick((uint)_now);
                _player.SendNews(_message);
                _server.EndTick();
            }
        }

        private int Count(int item) => _player.Inventory.Count(item);

        private sealed class FakeNeeds : IBotNeeds
        {
            public bool IsKnown => true;
            public bool IsBleeding { get; set; }
            public bool IsUsing { get; set; }
            public int FoodPermille => 1000;
            public int WaterPermille => 1000;
        }

        /// <summary>A bleeding bot with bandages, as the bot's client sees it; one tick per <see cref="Plan"/>.</summary>
        private BotLooter BleedingBot(out FakeNeeds needs)
        {
            needs = new FakeNeeds { IsBleeding = true };
            BotLooter.Needs = needs;
            ClientCombatEvents.RaiseLocalHealth(9000);
            return new BotLooter(_player.Inventory, _content, 1) { DoesChores = false }; // its treating alone
        }

        private void Plan(BotLooter bot, int ticks = 1)
        {
            for (var i = 0; i < ticks; i++)
            {
                bot.Plan(default, _player.Feet, _player.Eye, _player.OwnerState.Slot, _now / 30f);
                Run(1);
            }
        }

        private ItemView Find(int item) => _player.Inventory.Backpack.First(i => !i.IsEmpty && i.Item == item);

        private InventoryReply Use(uint handle)
        {
            var id = ++_requestId;
            _player.Send(new InventoryRequest { Id = id, Kind = InventoryRequestKind.Use, Handle = handle, Amount = 1 });
            Run(10);
            Assert.That(_player.Heard.TryGetValue(id, out var reply), $"request {id} was answered");
            return reply;
        }

        [Test]
        public void WithoutAHandler_AnItemIsUsedUpAtOnce_AsBefore()
        {
            Assert.That(Use(Find(Bandage).Handle), Is.EqualTo(InventoryReply.Done));
            Run(10);
            Assert.That(Count(Bandage), Is.EqualTo(2));
            Assert.That(_server.Audit(), Is.Empty);
        }

        [Test]
        public void AHandler_StartsTheUse_AndNothingIsUsedUp_UntilItIsConsumed()
        {
            var handler = new FakeHandler();
            _server.UseHandler = handler;
            var bandage = Find(Bandage);
            Assert.That(Use(bandage.Handle), Is.EqualTo(InventoryReply.UseStarted));
            Run(10);
            Assert.That(Count(Bandage), Is.EqualTo(3), "used up only at the end");

            var use = handler.Started.Single();
            Assert.That((use.ClientId, use.Handle, use.CatalogIndex, use.Settings.UseTicks), Is.EqualTo((1, bandage.Handle, Bandage, 90)));
            Assert.That(use.Player, Is.SameAs(_player));
            Assert.That(use.Character, Is.EqualTo(_server.CharacterIdOf(_player)));
            Assert.That(use.Inventory, Is.SameAs(_server));
            Assert.That(use.Tick, Is.GreaterThan(0u));

            var journal = _server.Journal.Total;
            Assert.That(use.Inventory.ConsumeForUse(use.ClientId, use.Item, use.CatalogIndex));
            Run(10);
            Assert.That(Count(Bandage), Is.EqualTo(2));
            Assert.That(_server.Journal.Total, Is.GreaterThan(journal), "journaled like any use");
            Assert.That(_server.Audit(), Is.Empty);
        }

        [Test]
        public void AUse_StartsInTheTickItIsHandledFor_NotTheOneBefore()
        {
            var handler = new FakeHandler();
            _server.UseHandler = handler;
            var sent = _now;
            Use(Find(Bandage).Handle);

            // It arrives before the server's tick sent + Delay runs, and the survival feature runs after this server in
            // that tick: the use starts in it, so the weapon step of that tick is the one that may have come first.
            Assert.That(handler.Started.Single().Tick, Is.EqualTo((uint)(sent + _player.Delay)));
        }

        [Test]
        public void ABot_HoldsItsFire_FromBeforeItAsks_UntilTheStatusShowsTheUseAndItEnds()
        {
            var handler = new FakeHandler();
            _server.UseHandler = handler;
            var bot = BleedingBot(out var needs);

            Plan(bot);
            Assert.That(BotLooter.HoldsFire, Is.True, "the trigger goes before the request");
            Assert.That(handler.Started, Is.Empty);

            Plan(bot, 20); // asked, started, answered: the status has not shown it yet
            Assert.That(handler.Started.Single().CatalogIndex, Is.EqualTo(Bandage));
            Assert.That(BotLooter.HoldsFire, Is.True, "an answer of UseStarted is no reason to fire");

            needs.IsUsing = true; // the status shows the use
            Plan(bot);
            Assert.That(BotLooter.HoldsFire, Is.True);
            needs.IsUsing = false; // ...and its end
            needs.IsBleeding = false;
            Plan(bot);
            Assert.That(BotLooter.HoldsFire, Is.False);
        }

        [Test]
        public void ABot_WaitsForARunningReloadOrSwitch_BeforeItAsks_AndGivesUpAfterAWhile()
        {
            var handler = new FakeHandler();
            _server.UseHandler = handler;
            var bot = BleedingBot(out _);

            BotLooter.WeaponBusy = true; // a reload runs: a use asked for now would be cancelled at once
            Plan(bot, 40);
            Assert.That(handler.Started, Is.Empty, "no request while the weapon is busy");
            Assert.That(BotLooter.HoldsFire, Is.True, "still holding the trigger, so the reload ends");

            BotLooter.WeaponBusy = false;
            Plan(bot, 20);
            Assert.That(handler.Started, Has.Count.EqualTo(1), "asked once the reload is done");

            var busy = BleedingBot(out _);
            handler.Started.Clear();
            BotLooter.WeaponBusy = true;
            Plan(busy, 30 * 6 + 20);
            Assert.That(handler.Started, Is.Empty);
            Assert.That(BotLooter.HoldsFire, Is.False, "a weapon that stays busy: the bot fights on");
        }

        [Test]
        public void ABot_FiresAgain_WhenTheUseIsRefused()
        {
            var handler = new FakeHandler { Answer = InventoryReply.NothingToGain };
            _server.UseHandler = handler;
            var bot = BleedingBot(out _);
            var refused = BotLooter.UsesRefused;

            Plan(bot, 20);
            Assert.That(handler.Started, Has.Count.EqualTo(1));
            Assert.That(BotLooter.HoldsFire, Is.False);
            Assert.That(BotLooter.UsesRefused, Is.EqualTo(refused + 1));
        }

        [Test]
        public void ABot_FiresAgain_WhenNoStatusShowsTheUse()
        {
            var handler = new FakeHandler();
            _server.UseHandler = handler;
            var bot = BleedingBot(out _);
            var unanswered = BotLooter.UsesUnanswered;

            var held = 0;
            Plan(bot);
            while (BotLooter.HoldsFire && held < 150)
            {
                Plan(bot);
                held++;
            }

            Assert.That(held, Is.InRange(60, 80), "about the hold before asking and two seconds after");
            Assert.That(BotLooter.UsesUnanswered, Is.EqualTo(unanswered + 1));
        }

        [Test]
        public void TheTestSurvivalKit_GivesEveryNewLifeSomeOfEachSurvivalItem_InItsKit()
        {
            var content = TestMatch.Content; // the committed items, with their use times
            var server = new InventoryServer();
            server.Begin(content, new InventoryLaunchOptions { NoLoot = true });
            var message = new InventoryMessage();
            var survival = new[] { "med.bandage", "med.medkit", "food.beans", "drink.water" }
                .Select(id => content.Catalog.IndexOf(id)).ToArray();
            Assert.That(survival, Has.All.GreaterThanOrEqualTo(0));

            var now = 0;
            int[] Counts(TestPlayer player)
            {
                for (var i = 0; i < 10; i++)
                {
                    now++;
                    player.Step(now, TestMatch.Hold(player));
                    server.Tick((uint)now);
                    player.SendNews(message);
                    server.EndTick();
                }

                return survival.Select(item => player.Inventory.Count(item)).ToArray();
            }

            try
            {
                Assert.That(Counts(new TestPlayer(server, 5)), Has.All.EqualTo(0), "off: the starter kit only");

                SurvivalHooks.TestKitEach = 2;
                var journal = server.Journal.Total;
                var player = new TestPlayer(server, 6);
                Assert.That(Counts(player), Has.All.EqualTo(2));
                Assert.That(server.Journal.Total, Is.GreaterThan(journal), "journaled with the kit");
                Assert.That(server.Audit(), Is.Empty);
                Assert.That(player.Inventory.Equipment.Count(e => !e.IsEmpty), Is.GreaterThan(0), "the weapons still come first");
            }
            finally
            {
                SurvivalHooks.TestKitEach = 0;
                server.End();
            }
        }

        [Test]
        public void TheStaticHandler_IsUsed_WhenTheServerHasNone()
        {
            var handler = new FakeHandler { Answer = InventoryReply.NothingToGain };
            ItemUses.Handler = handler;
            Assert.That(Use(Find(Bandage).Handle), Is.EqualTo(InventoryReply.NothingToGain));
            Assert.That(handler.Started, Has.Count.EqualTo(1));

            handler.Answer = InventoryReply.Busy;
            Assert.That(Use(Find(Bandage).Handle), Is.EqualTo(InventoryReply.Busy));
            Run(10);
            Assert.That(Count(Bandage), Is.EqualTo(3), "a refusal keeps it");
        }

        [Test]
        public void AnItemWithoutAUseTime_StillGoesAtOnce_PastTheHandler()
        {
            var handler = new FakeHandler();
            _server.UseHandler = handler;
            Assert.That(Use(Find(Beans).Handle), Is.EqualTo(InventoryReply.Done));
            Run(10);
            Assert.That(Count(Beans), Is.EqualTo(1));
            Assert.That(handler.Started, Is.Empty);
        }

        [Test]
        public void ConsumeForUse_Refuses_WhatIsNoLongerCarried()
        {
            var handler = new FakeHandler();
            _server.UseHandler = handler;
            Use(Find(Bandage).Handle);
            var use = handler.Started.Single();

            Assert.That(_server.ConsumeForUse(99, use.Item, use.CatalogIndex), Is.False, "another client");
            Assert.That(_server.ConsumeForUse(use.ClientId, use.Item, Beans), Is.False, "another kind");
            Assert.That(_server.ConsumeForUse(use.ClientId, Guid.NewGuid(), use.CatalogIndex), Is.False, "no such item");

            // Dropped meanwhile: it lies on the ground, nobody's.
            _player.Inventory.Request(InventoryRequestKind.Drop, use.Handle);
            Run(15);
            Assert.That(Count(Bandage), Is.Zero);
            Assert.That(_server.ConsumeForUse(use.ClientId, use.Item, use.CatalogIndex), Is.False);
            Assert.That(_server.Audit(), Is.Empty);
        }

        [Test]
        public void ConsumeForUse_Refuses_TheDead()
        {
            var handler = new FakeHandler();
            _server.UseHandler = handler;
            Use(Find(Bandage).Handle);
            var use = handler.Started.Single();
            _player.IsAlive = false;
            _server.OnDied(_player);
            Assert.That(_server.ConsumeForUse(use.ClientId, use.Item, use.CatalogIndex), Is.False);
        }

        [Test]
        public void ACratesItem_IsNotYours_AndTheHandlerIsNotAsked()
        {
            var handler = new FakeHandler();
            _server.UseHandler = handler;
            Assert.That(_server.DropCrate(_player, new[] { ("med.bandage", 1) }));
            Run(5);
            var crate = _player.Inventory.Ground.Values.Single(g => g.Kind == GroundKind.Crate);
            _player.Inventory.Request(InventoryRequestKind.Open, crate.Handle);
            Run(10);
            var inCrate = _player.Inventory.OpenItems.First(i => !i.IsEmpty);
            Assert.That(Use(inCrate.Handle), Is.EqualTo((InventoryReply)InventoryError.NotYours));
            Assert.That(handler.Started, Is.Empty);
        }
    }
}
