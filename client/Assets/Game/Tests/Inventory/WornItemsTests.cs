using System;
using Game.Net;
using Game.Player;
using NUnit.Framework;

namespace Game.Inventory.Tests
{
    /// <summary>The four bytes that tell everybody what somebody wears (ADR 028).</summary>
    public sealed class WornItemsTests
    {
        private static ItemCatalog Items => TestMatch.Content.Catalog;

        private static ItemInstance One(string id, int durability = 0)
        {
            var index = Items.IndexOf(id);
            Assert.That(index, Is.GreaterThanOrEqualTo(0), id);
            return new ItemInstance(Guid.NewGuid(), index, 1, durability);
        }

        [Test]
        public void EverythingWorn_ComesOutAsItWentIn()
        {
            var packed = WornItems.Pack(One("helmet.combat", 5), One("armor.vest_light", 1), One("backpack.medium"), Items);

            Assert.That(WornItems.TryUnpack(packed, Items, out var look));
            Assert.That(look, Is.EqualTo(new WornLook { Helmet = "helmet.combat", Vest = "armor.vest_light", Pack = "backpack.medium" }));
        }

        [Test]
        public void WornOut_IsSaidOfEachPieceByItself()
        {
            var helmet = WornItems.Pack(One("helmet.combat"), One("armor.vest_light", 1), default, Items);
            var vest = WornItems.Pack(One("helmet.combat", 1), One("armor.vest_light"), default, Items);

            WornItems.TryUnpack(helmet, Items, out var a);
            WornItems.TryUnpack(vest, Items, out var b);
            Assert.That((a.HelmetBroken, a.VestBroken), Is.EqualTo((true, false)));
            Assert.That((b.HelmetBroken, b.VestBroken), Is.EqualTo((false, true)));
        }

        [Test]
        public void NothingWorn_IsNotTheSameAsNotKnown()
        {
            var nothing = WornItems.Pack(default, default, default, Items);

            Assert.That(nothing, Is.Not.EqualTo(WornItems.Unknown));
            Assert.That(WornItems.TryUnpack(nothing, Items, out var look));
            Assert.That(look, Is.EqualTo(default(WornLook)));
            Assert.That(WornItems.TryUnpack(WornItems.Unknown, Items, out _), Is.False);
        }

        [Test]
        public void ALittleWear_SendsNothing()
        {
            // A SyncVar only sends a new value: a hit that leaves the vest whole must give the same one.
            var before = WornItems.Pack(default, One("armor.vest_light", 300), default, Items);
            Assert.That(WornItems.Pack(default, One("armor.vest_light", 299), default, Items), Is.EqualTo(before));
        }

        [Test]
        public void AnItemThisClientDoesNotKnow_ShowsNothing()
        {
            Assert.That(WornItems.TryUnpack(254u | 254u << 8 | 254u << 16, Items, out var look));
            Assert.That(look, Is.EqualTo(default(WornLook)));
        }

        private static WornLook Seen(TestPlayer player)
        {
            Assert.That(WornItems.TryUnpack(player.Worn, Items, out var look), "the server has said it");
            return look;
        }

        private static TestPlayer Dressed(TestMatch match, params string[] ids)
        {
            var p = match.Join();
            match.Run(10);
            Assert.That(Seen(p), Is.EqualTo(default(WornLook)), "a new player wears nothing");
            var character = match.Server.World.FindCharacter(match.Server.CharacterIdOf(p));
            foreach (var id in ids)
            {
                var item = Items.IndexOf(id);
                Assert.That(match.Server.World.GiveKit(character.Id, new[] { new ItemSpec(item, 1, 0, Items[item].MaxDurability) }).Ok, id);
            }

            // Given behind the server's back; the next thing that happens in the equipment tells it.
            match.Server.WearArmor(p, HitboxRegion.Torso, 100);
            match.Run(10);
            return p;
        }

        [Test]
        public void TheLastHitOnAVest_TellsEverybody_TheOnesBeforeSendNothing()
        {
            var match = new TestMatch();
            var p = Dressed(match, "armor.vest_light");
            var whole = p.Worn;
            Assert.That(Seen(p), Is.EqualTo(new WornLook { Vest = "armor.vest_light" }));

            match.Server.WearArmor(p, HitboxRegion.Torso, 500);
            Assert.That(p.Worn, Is.EqualTo(whole), "the same number is not sent again");
            match.Server.WearArmor(p, HitboxRegion.Torso, 100000);
            Assert.That(Seen(p), Is.EqualTo(new WornLook { Vest = "armor.vest_light", VestBroken = true }));
            match.AssertBooksBalance();
        }

        [Test]
        public void TakenOff_PutOn_AndDropped_IsSeenEachTime()
        {
            var match = new TestMatch();
            var p = Dressed(match, "armor.vest_light");
            var vest = p.Inventory.Equipment[(int)EquipSlot.Armor].Handle;

            Assert.That(p.Inventory.Request(InventoryRequestKind.Move, vest, 0, InventoryPlace.Backpack, 5));
            match.Run(30);
            Assert.That(p.Inventory.Equipment[(int)EquipSlot.Armor].IsEmpty, "taken off");
            Assert.That(Seen(p).Vest, Is.Null);

            Assert.That(p.Inventory.Request(InventoryRequestKind.Move, vest, 0, InventoryPlace.Equipment, (int)EquipSlot.Armor));
            match.Run(30);
            Assert.That(Seen(p).Vest, Is.EqualTo("armor.vest_light"));

            Assert.That(p.Inventory.Request(InventoryRequestKind.Drop, vest));
            match.Run(30);
            Assert.That(Seen(p).Vest, Is.Null);
        }

        [Test]
        public void TheDeadWearNothing_TheirThingsLieBesideThem()
        {
            var match = new TestMatch();
            var p = Dressed(match, "armor.vest_light", "helmet.combat", "backpack.small");
            Assert.That(Seen(p), Is.EqualTo(new WornLook { Vest = "armor.vest_light", Helmet = "helmet.combat", Pack = "backpack.small" }));
            p.IsAlive = false;
            p.HealthCentiHp = 0;
            match.Server.OnDied(p);
            match.Run(30);
            Assert.That(Seen(p), Is.EqualTo(default(WornLook)));
        }
    }

    public sealed partial class SavedCharacterTests
    {
        [Test]
        public void WhoComesBackDressed_IsSeenDressed()
        {
            var character = _api.NewCharacter();
            Leave(Join(character));
            _api.Give(character, "armor.vest_light", "equipment", (int)EquipSlot.Armor);
            var player = Join(character);
            Assert.That(WornItems.TryUnpack(player.Worn, TestMatch.Content.Catalog, out var look));
            Assert.That(look.Vest, Is.EqualTo("armor.vest_light"));
        }
    }
}
