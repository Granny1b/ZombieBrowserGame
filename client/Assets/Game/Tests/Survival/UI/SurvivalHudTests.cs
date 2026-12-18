using System.Collections.Generic;
using Game.Inventory;
using Game.Net;
using Game.UI;
using NUnit.Framework;
using UnityEngine;
using ConstraintExtensions = UnityEngine.TestTools.Constraints.ConstraintExtensions;
using Object = UnityEngine.Object;

namespace Game.Survival.UI.Tests
{
    /// <summary>
    /// The survival HUD (ADR 023 S7, D13): which item a quick key takes, the counts, the use bar's clock and words, the plain
    /// bars, and no allocation per frame. The items are made here: the committed assets are the owner's.
    /// </summary>
    public sealed class SurvivalHudTests
    {
        private const int Bandage = 0, Beans = 1, Medkit = 2, Water = 3, Rag = 4, Junk = 5;

        private sealed class Link : IInventoryLink
        {
            public readonly List<InventoryRequest> Sent = new List<InventoryRequest>();

            public void Send(in InventoryRequest request) => Sent.Add(request);
        }

        private GameObject _hud;
        private RectTransform _over;
        private ClientInventory _inventory;
        private Link _link;
        private SurvivalHud _part;
        private ItemCatalog _catalog;
        private QuickKind[] _kinds;

        private static HudFrame Frame(float now, bool keys = true, bool alive = true) => new HudFrame(null, null, alive, keys, now);

        private static ItemCatalog Catalog() => new ItemCatalog(new[]
        {
            new ItemSettings
            {
                Id = "med.bandage", Category = ItemCategory.Medical, MaxStack = 5, Usable = true, UseTicks = 90, HealCentiHp = 500,
                StopsBleeding = true,
            },
            new ItemSettings { Id = "food.beans", Category = ItemCategory.Food, MaxStack = 4, Usable = true, UseTicks = 60, FoodPermille = 350 },
            new ItemSettings
            {
                Id = "med.medkit", Category = ItemCategory.Medical, MaxStack = 3, Usable = true, UseTicks = 180, HealCentiHp = 4000,
                StopsBleeding = true,
            },
            new ItemSettings { Id = "drink.water", Category = ItemCategory.Drink, MaxStack = 4, Usable = true, UseTicks = 60, WaterPermille = 400 },
            new ItemSettings { Id = "misc.rag", Category = ItemCategory.Misc, MaxStack = 60 },
            new ItemSettings { Id = "misc.junk", Category = ItemCategory.Food, MaxStack = 1, Usable = true }, // no effect
        });

        [SetUp]
        public void SetUp()
        {
            ClientSurvival.Clear();
            _catalog = Catalog();
            _kinds = QuickUse.KindsOf(_catalog);
            _hud = new GameObject("HUD", typeof(RectTransform), typeof(Canvas));
            _link = new Link();
            _inventory = new ClientInventory { Link = _link };
            _part = new SurvivalHud(_inventory) { FixedContent = true };
            _part.Build(new HudContext
            {
                Under = Layer("Under"), Over = _over = Layer("Over"), Font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"),
                Icon = _ => null,
            });
            _part.Adopt(_kinds, null);

            RectTransform Layer(string name)
            {
                var layer = HudBuilder.Rect(name, _hud.transform, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
                HudBuilder.Stretch(layer, 0f);
                return layer;
            }
        }

        [TearDown]
        public void TearDown()
        {
            _part.Dispose();
            Object.DestroyImmediate(_hud);
            ClientSurvival.Clear();
        }

        private void Pack(params (int Slot, uint Handle, int Item, int Quantity)[] stacks)
        {
            var message = new InventoryMessage();
            foreach (var (slot, handle, item, quantity) in stacks)
            {
                message.Own.Add(new InventoryMessage.OwnSlot
                {
                    Place = InventoryPlace.Backpack, Slot = (byte)slot,
                    Item = new ItemView { Handle = handle, Item = item, Quantity = quantity },
                });
            }

            _inventory.Apply(message);
        }

        // ------------------------------------------------------------------ the keys

        [Test]
        public void EachKey_HasItsKindOfItem()
        {
            Assert.That(_kinds, Is.EqualTo(new[]
            {
                QuickKind.Bandage, QuickKind.Food, QuickKind.Medkit, QuickKind.Drink, QuickKind.None, QuickKind.None,
            }));
        }

        [Test]
        public void AKey_TakesTheFirstStackInTheBackpack()
        {
            Pack((0, 10u, Rag, 30), (2, 11u, Bandage, 1), (4, 12u, Bandage, 4), (5, 13u, Water, 2));
            Assert.That(QuickUse.FirstStack(_inventory.Backpack, _kinds, QuickKind.Bandage), Is.EqualTo(2));
            Assert.That(QuickUse.FirstStack(_inventory.Backpack, _kinds, QuickKind.Drink), Is.EqualTo(5));
            Assert.That(QuickUse.FirstStack(_inventory.Backpack, _kinds, QuickKind.Food), Is.EqualTo(-1));

            Assert.That(_part.Press(QuickKind.Bandage, 1f));
            Assert.That(_link.Sent.Count, Is.EqualTo(1));
            Assert.That((_link.Sent[0].Kind, _link.Sent[0].Handle, _link.Sent[0].Amount),
                Is.EqualTo((InventoryRequestKind.Use, 11u, 1)));
            Assert.That(_part.Press(QuickKind.Bandage, 1f), Is.False, "the first is still on its way");
            Assert.That(_link.Sent.Count, Is.EqualTo(1));
        }

        [Test]
        public void AKeyWithNothingInTheBackpack_SaysSo()
        {
            Pack((0, 10u, Junk, 1));
            _part.Update(Frame(1f));
            Assert.That(_part.Press(QuickKind.Food, 1f), Is.False);
            Assert.That(_link.Sent, Is.Empty, "something without an effect is never used by a key");
            Assert.That(_part.NoticeText, Is.EqualTo("No food in the backpack"));
            _part.Update(Frame(5f));
            Assert.That(_part.NoticeText, Is.Empty, "for a moment");
        }

        [Test]
        public void TheKeys_ShowHowManyAreInTheBackpack()
        {
            Pack((0, 10u, Bandage, 3), (1, 11u, Bandage, 2), (2, 12u, Beans, 1), (3, 13u, Rag, 60));
            _part.Update(Frame(1f));
            Assert.That(_part.KeysShown);
            Assert.That(_part.CountText(QuickKind.Bandage), Is.EqualTo("5"));
            Assert.That(_part.CountText(QuickKind.Medkit), Is.EqualTo("0"));
            Assert.That(_part.CountText(QuickKind.Food), Is.EqualTo("1"));

            Pack((0, 10u, Bandage, 1));
            _part.Update(Frame(1.1f));
            Assert.That(_part.CountText(QuickKind.Bandage), Is.EqualTo("3"));

            _part.Update(Frame(1.2f, alive: false));
            Assert.That(_part.KeysShown, Is.False, "nothing while dead");
        }

        // ------------------------------------------------------------------ the needs

        [Test]
        public void ThePlainLook_ShowsFoodWaterAndBleeding_OnceTheServerSaidSomething()
        {
            _part.Update(Frame(1f));
            Assert.That(_part.NeedsShown, Is.False);

            var status = SurvivalStatus.Healthy;
            status.Food = 400;
            status.Flags = SurvivalFlags.Bleeding;
            ClientSurvival.Set(status);
            _part.Update(Frame(1.1f));
            Assert.That(_part.NeedsShown);
            Assert.That(_part.FoodShown, Is.EqualTo(0.4f).Within(1e-4f));
            Assert.That(_part.BleedingShown);

            _part.Update(Frame(1.2f, alive: false));
            Assert.That(_part.NeedsShown, Is.False, "nothing while dead");
        }

        // ------------------------------------------------------------------ the use bar

        [Test]
        public void TheUseBar_RunsFromTheServersStart_AndSaysWhatHappens()
        {
            Assume.That(NetServices.Clock, Is.Null, "a test left a network clock behind");
            var status = SurvivalStatus.Healthy;
            status.UseItem = Bandage;
            status.UseStartTick = 1000u;
            status.UseTicks = 90;
            ClientSurvival.Set(status);
            _part.Update(Frame(10f));
            Assert.That(_part.UseText, Is.EqualTo("Bandaging..."));
            Assert.That(_part.UseShown, Is.EqualTo(0f).Within(1e-4f), "without a clock it starts at nothing");
            _part.Update(Frame(11.5f));
            Assert.That(_part.UseShown, Is.EqualTo(0.5f).Within(1e-3f), "45 of 90 ticks");

            ClientSurvival.Set(SurvivalStatus.Healthy);
            _part.Update(Frame(11.6f));
            Assert.That(_part.UseText, Is.Empty);
        }

        [Test]
        public void TheUseBar_IsSeen_WithAndWithoutTheInventoryOpen()
        {
            var lowest = float.NaN; // closed
            _part.InventoryLowest = () => lowest;
            var status = SurvivalStatus.Healthy;
            status.UseItem = Medkit;
            status.UseStartTick = 1000u;
            status.UseTicks = 180;
            ClientSurvival.Set(status);
            _part.Update(Frame(10f));
            Assert.That(_part.UseBar.IsChildOf(_over), "on the layer over the inventory screen");
            Assert.That(_part.UseBar.anchoredPosition.y, Is.EqualTo(SurvivalHud.UseBarY), "under the mission bar");

            const float wordsAbove = 6f + 4f + 28f; // half the bar, the gap, the words
            var now = 10f;
            // The usual size, and the board as large as a low 16:9 window makes it (1920 / 1542 units).
            foreach (var screen in new[] { InventoryScreen.LowestY, 20f - (20f - InventoryScreen.LowestY) * 1.245f })
            {
                lowest = screen;
                _part.Update(Frame(now += 0.1f));
                var y = _part.UseBar.anchoredPosition.y;
                Assert.That(y + wordsAbove, Is.LessThanOrEqualTo(screen), "below the board and its notice");
                Assert.That(y - 6f, Is.GreaterThanOrEqualTo(-540f), "still on the screen");
                Assert.That(_part.UseText, Is.Not.Empty);
            }

            lowest = -900f;
            _part.Update(Frame(now += 0.1f));
            Assert.That(_part.UseBar.anchoredPosition.y - 6f, Is.GreaterThanOrEqualTo(-540f), "never off the screen");

            lowest = float.NaN;
            _part.Update(Frame(now + 0.1f));
            Assert.That(_part.UseBar.anchoredPosition.y, Is.EqualTo(SurvivalHud.UseBarY), "back when it closes");
        }

        [Test]
        public void TheUseTimer_StartsFromTheClock_AndTellsAnEndFromACancel()
        {
            var timer = new UseTimer();
            var status = SurvivalStatus.Healthy;
            status.UseItem = Medkit;
            status.UseStartTick = 500u;
            status.UseTicks = 180;
            Assert.That(timer.Follow(status, true, 560u, 2f), Is.EqualTo(UseChange.Started));
            Assert.That(timer.Progress(2f), Is.EqualTo(60f / 180f).Within(1e-4f), "a third was gone when it was heard");
            Assert.That(timer.Follow(status, true, 600u, 3f), Is.EqualTo(UseChange.None), "the same use");
            Assert.That(timer.Progress(100f), Is.EqualTo(1f));
            Assert.That(timer.Follow(SurvivalStatus.Healthy, true, 0u, 6f), Is.EqualTo(UseChange.Finished));

            Assert.That(timer.Follow(status, true, 400u, 10f), Is.EqualTo(UseChange.Started));
            Assert.That(timer.Progress(10f), Is.EqualTo(0f), "a clock behind the start counts nothing");
            Assert.That(timer.Follow(SurvivalStatus.Healthy, true, 0u, 11f), Is.EqualTo(UseChange.Cancelled), "30 of 180 ticks");
            Assert.That(timer.IsRunning, Is.False);
        }

        [Test]
        public void TheWords_SayWhatIsDone()
        {
            Assert.That(SurvivalWords.UseLine("Bandage", QuickKind.Bandage), Is.EqualTo("Bandage   Bandaging..."));
            Assert.That(SurvivalWords.Doing(QuickKind.Drink), Is.EqualTo("Drinking..."));
            Assert.That(SurvivalSounds.Of(QuickKind.Food), Is.EqualTo("sfx.player.eat"));
            Assert.That(SurvivalSounds.Of(QuickKind.None), Is.Null);
            Assert.That(SurvivalSounds.All, Is.EqualTo(new[] { "sfx.player.bandage", "sfx.player.medkit", "sfx.player.eat", "sfx.player.drink" }));
        }

        // ------------------------------------------------------------------ garbage

        [Test]
        public void AFrame_AllocatesNothing()
        {
            Pack((0, 10u, Bandage, 3), (1, 11u, Beans, 2), (2, 12u, Water, 1));
            var status = SurvivalStatus.Healthy;
            status.UseItem = Beans;
            status.UseStartTick = 10u;
            status.UseTicks = 60;
            status.Flags = SurvivalFlags.Bleeding | SurvivalFlags.Thirsty;
            ClientSurvival.Set(status);
            var now = 1f;
            void Frames()
            {
                for (var i = 0; i < 60; i++)
                {
                    now += 0.016f;
                    status.Food = (ushort)(1000 - i * 10);
                    status.Water = (ushort)(i * 10);
                    status.Flags = i % 2 == 0 ? SurvivalFlags.Bleeding : SurvivalFlags.Bleeding | SurvivalFlags.Starving;
                    ClientSurvival.Set(status);
                    _part.Update(Frame(now));
                }
            }

            Frames(); // Unity's own UI rebuild queues grow once
            Assert.That(Frames, ConstraintExtensions.AllocatingGCMemory(Is.Not));
        }
    }
}
