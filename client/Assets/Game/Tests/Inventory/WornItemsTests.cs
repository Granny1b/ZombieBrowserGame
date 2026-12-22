using System;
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
    }
}
