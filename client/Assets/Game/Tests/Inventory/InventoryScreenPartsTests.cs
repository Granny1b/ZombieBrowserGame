using System.Linq;
using Game.Contracts.Items;
using Game.Net.Combat;
using Game.UI;
using Game.Weapons;
using NUnit.Framework;
using UnityEngine;

namespace Game.Inventory.Tests
{
    /// <summary>The places for parts under the chosen weapon (ADR 034), against a real match server.</summary>
    public sealed partial class InventoryScreenTests
    {
        private const string Silencer = "attachment.silencer", RedDot = "attachment.sight_red_dot", LargeMagazine = "attachment.magazine_large",
            Stock = "attachment.stock_metal";

        private TestPlayer WithCarbineAnd(TestMatch match, params string[] parts)
        {
            var p = match.Join(default, Content.WeaponOf(Item("weapon.ar_carbine")));
            match.Run(30);
            Assert.That(match.Server.DropCrate(p, parts.Select(id => (id, 1)).ToArray()));
            match.Run(24);
            var crate = p.Inventory.Ground.Values.Last(g => g.Kind == GroundKind.Crate);
            p.Feet = crate.Position;
            p.Inventory.Request(InventoryRequestKind.Open, crate.Handle);
            match.Run(24);
            foreach (var inside in p.Inventory.OpenItems.Where(i => !i.IsEmpty).ToArray())
            {
                Assert.That(p.Inventory.Request(InventoryRequestKind.Pickup, inside.Handle));
                match.Run(24);
            }

            match.Run(20);
            return p;
        }

        private static ItemSpot PackSpotOf(TestPlayer p, string id) =>
            Pack(Enumerable.Range(0, p.Inventory.Backpack.Count).First(i => !p.Inventory.Backpack[i].IsEmpty && p.Inventory.Backpack[i].Item == Item(id)));

        private static ItemSpot PartSpot(int place) => new ItemSpot(ItemArea.Parts, place);

        private static InventoryScreen.Slot Place(InventoryScreen screen, int place) =>
            screen.Slots.Single(s => s.Spot.Area == ItemArea.Parts && s.Spot.Slot == place);

        private static HeldWeapon Hands(TestPlayer p) =>
            new HeldWeapon(p.State.Slot, p.Loadout.WeaponIndexAt(p.State.Slot), p.State.Magazine);

        private void StepWith(InventoryScreen screen, TestPlayer p, float now, InventoryScreen.Input input = default) =>
            screen.Step(Content, input, true, p.Feet, p.Eye, Hands(p), string.Empty, now);

        private static ItemView Carbine(TestPlayer p) => p.Inventory.Equipment[0];

        [Test]
        public void APartDraggedOnAWeapon_GoesOnIt_AndShowsInItsPlace()
        {
            var match = new TestMatch();
            var p = WithCarbineAnd(match, Silencer, LargeMagazine);
            var screen = Screen(p.Inventory);
            screen.Open(0f);
            StepWith(screen, p, 1f);
            Assert.That(Place(screen, 4).Root.gameObject.activeSelf, Is.False, "nothing goes on its stock");
            Assert.That(Place(screen, 1).Root.gameObject.activeSelf);
            Assert.That(Place(screen, 1).Count.text, Is.EqualTo("+1"), "one in the backpack");

            var from = Centre(screen, PackSpotOf(p, Silencer));
            StepWith(screen, p, 2f, Mouse(from, down: true, held: true));
            StepWith(screen, p, 2.1f, Mouse(Centre(screen, Worn(EquipSlot.Primary)), held: true));
            StepWith(screen, p, 2.2f, Mouse(Centre(screen, Worn(EquipSlot.Primary)), up: true));
            match.Run(40);
            StepWith(screen, p, 3f);
            Assert.That(Content.Catalog.PartItem(Carbine(p).Parts[1]), Is.EqualTo(Item(Silencer)));
            Assert.That(Place(screen, 1).Item.Item, Is.EqualTo(Item(Silencer)));
            Assert.That(Place(screen, 1).Count.text, Is.Empty);
            Assert.That(Place(screen, 1).Label.enabled, Is.False, "no place name over the part");

            // On its own place it goes on as well, on another one not.
            from = Centre(screen, PackSpotOf(p, LargeMagazine));
            StepWith(screen, p, 4f, Mouse(from, down: true, held: true));
            StepWith(screen, p, 4.1f, Mouse(Centre(screen, PartSpot(0)), held: true));
            StepWith(screen, p, 4.2f, Mouse(Centre(screen, PartSpot(0)), up: true));
            Assert.That(p.Inventory.Pending, Is.Zero);
            StepWith(screen, p, 5f, Mouse(from, down: true, held: true));
            StepWith(screen, p, 5.1f, Mouse(Centre(screen, PartSpot(3)), held: true));
            StepWith(screen, p, 5.2f, Mouse(Centre(screen, PartSpot(3)), up: true));
            match.Run(40);
            Assert.That(Content.Catalog.PartItem(Carbine(p).Parts[3]), Is.EqualTo(Item(LargeMagazine)));
            StepWith(screen, p, 6f);
            var size = Content.Catalog.MagazineSize(Carbine(p).Item, Carbine(p).Parts);
            Assert.That(size, Is.GreaterThan(Content.Catalog[Carbine(p).Item].MagazineSize));
            Assert.That(screen.Slots.Single(s => s.Spot.Area == ItemArea.Equipment && s.Spot.Slot == 0).Count.text, Does.EndWith("/" + size));
            match.AssertBooksBalance();
            screen.Close(false);
        }

        [Test]
        public void AfterACrateThatStillStandsThere_ARightClickFitsAPartAgain()
        {
            var match = new TestMatch();
            var p = WithCarbineAnd(match, Silencer);
            Assert.That(match.Server.DropCrate(p, new[] { ("ammo.9mm", 5) }));
            match.Run(24);
            var crate = p.Inventory.Ground.Values.Last(g => g.Kind == GroundKind.Crate && g.Quantity > 0);
            p.Feet = crate.Position;
            var screen = Screen(p.Inventory);
            screen.OpenContainer(crate.Handle, 0f);
            match.Run(24);
            StepWith(screen, p, 1f);
            Assert.That(p.Inventory.OpenHandle, Is.EqualTo(crate.Handle));
            screen.Close(false);
            StepWith(screen, p, 1.1f);
            match.Run(24);
            StepWith(screen, p, 2f);
            Assert.That(p.Inventory.OpenHandle, Is.Zero);
            Assert.That(p.Inventory.Ground.ContainsKey(crate.Handle), "it still stands there");

            screen.Open(3f);
            StepWith(screen, p, 3.1f);
            var at = Centre(screen, PackSpotOf(p, Silencer));
            StepWith(screen, p, 4f, Mouse(at));
            StepWith(screen, p, 4.1f, Mouse(at, right: true));
            match.Run(40);
            Assert.That(Content.Catalog.PartItem(Carbine(p).Parts[1]), Is.EqualTo(Item(Silencer)));
            screen.Close(false);
        }

        [TestCase(0f, 0f, 1.5f, true, "in front, on the ground, while looking straight ahead")]
        [TestCase(0f, 0f, 0.4f, true, "at the feet")]
        [TestCase(0.8f, 0f, 1.2f, true, "a little to the side")]
        [TestCase(-1f, 0f, -0.6f, false, "behind")]
        [TestCase(1.2f, 0f, 0.1f, false, "beside")]
        public void WhatThePlayerLooksAt_IsInFront(float x, float y, float z, bool expected, string why) =>
            Assert.That(LootPrompt.IsLookedAt(new Vector3(0f, 1.6f, 0f), Vector3.forward, new Vector3(x, y, z)), Is.EqualTo(expected), why);

        [Test]
        public void AClickOnAnEmptyPlace_PutsThePartOn_ARightClickTakesItOff()
        {
            var match = new TestMatch();
            var p = WithCarbineAnd(match, Silencer);
            var screen = Screen(p.Inventory);
            screen.Open(0f);
            StepWith(screen, p, 1f);
            var at = Centre(screen, PartSpot(1));
            StepWith(screen, p, 2f, Mouse(at, down: true, held: true));
            StepWith(screen, p, 2.1f, Mouse(at, up: true));
            match.Run(40);
            Assert.That(Carbine(p).Parts[1], Is.Not.Zero);

            StepWith(screen, p, 3f, Mouse(at));
            StepWith(screen, p, 3.1f, Mouse(at, right: true));
            match.Run(40);
            Assert.That(Carbine(p).Parts.IsEmpty);
            Assert.That(p.Inventory.Count(Item(Silencer)), Is.EqualTo(1));
            match.AssertBooksBalance();
            screen.Close(false);
        }

        [Test]
        public void ARightClickOnAPart_PutsItOnTheChosenWeapon_ElseOnOneItFits()
        {
            var match = new TestMatch();
            var p = WithCarbineAnd(match, Silencer, RedDot, Stock);
            var screen = Screen(p.Inventory);
            screen.Open(0f);
            StepWith(screen, p, 1f);

            // The pistol is chosen with a click: now its places are shown, and the part goes there.
            var pistol = Centre(screen, Worn(EquipSlot.Sidearm));
            StepWith(screen, p, 2f, Mouse(pistol, down: true, held: true));
            StepWith(screen, p, 2.1f, Mouse(pistol, up: true));
            StepWith(screen, p, 2.2f);
            Assert.That(Place(screen, 3).Root.gameObject.activeSelf, Is.False, "no larger magazine for a pistol");
            StepWith(screen, p, 3f, Mouse(Centre(screen, PackSpotOf(p, Silencer)), right: true));
            match.Run(40);
            Assert.That(p.Inventory.Equipment[(int)EquipSlot.Sidearm].Parts[1], Is.Not.Zero);
            Assert.That(Carbine(p).Parts.IsEmpty);

            // For no weapon the player has: refused at once, in words.
            StepWith(screen, p, 4f, Mouse(Centre(screen, PackSpotOf(p, Stock)), right: true));
            Assert.That(p.Inventory.Pending, Is.Zero);
            StepWith(screen, p, 4.1f);
            Assert.That(screen.Slots[0].Root.root.GetComponentsInChildren<UnityEngine.UI.Text>().Any(t => t.text == "It does not fit on this weapon"));
            StepWith(screen, p, 9f);
            Assert.That(screen.Slots[0].Root.root.GetComponentsInChildren<UnityEngine.UI.Text>().Any(t => t.text == "It does not fit on this weapon"), Is.False);
            screen.Close(false);
        }

        [Test]
        public void TheSnipersOwnScope_IsNamed_AndAFoundOneIsNotUsedUpForIt()
        {
            const string scope = "attachment.scope_long";
            var match = new TestMatch();
            var p = WithCarbineAnd(match, scope, RedDot, "weapon.sniper_bolt");
            Assert.That(p.Inventory.Equipment[(int)EquipSlot.Secondary].Item, Is.EqualTo(Item("weapon.sniper_bolt")), "a found gun goes into a free slot");
            var screen = Screen(p.Inventory);
            screen.Open(0f);
            var sniper = Centre(screen, Worn(EquipSlot.Secondary));
            StepWith(screen, p, 1f, Mouse(sniper, down: true, held: true));
            StepWith(screen, p, 1.1f, Mouse(sniper, up: true));
            StepWith(screen, p, 1.2f, Mouse(Centre(screen, PartSpot(0))));
            Assert.That(Place(screen, 0).Label.text, Is.EqualTo("Own sight"));
            Assert.That(Place(screen, 0).Count.text, Is.EqualTo("+1"), "the red dot, not the scope it has");
            Assert.That(screen.Slots[0].Root.root.GetComponentsInChildren<UnityEngine.UI.Text>()
                .Any(t => t.text.Contains("Its own: " + Content.NameOf(Item(scope)))));

            StepWith(screen, p, 2f, Mouse(Centre(screen, PackSpotOf(p, scope)), right: true));
            Assert.That(p.Inventory.Pending, Is.Zero);
            StepWith(screen, p, 2.1f);
            Assert.That(screen.Slots[0].Root.root.GetComponentsInChildren<UnityEngine.UI.Text>().Any(t => t.text == "This weapon has one already"));

            // A client that asks all the same.
            var answers = new System.Collections.Generic.List<InventoryReply>();
            p.Inventory.Answered += (_, reply, __) => answers.Add(reply);
            Assert.That(p.Inventory.RequestFit(p.Inventory.Backpack.First(i => i.Item == Item(scope)).Handle, p.Inventory.Equipment[1].Handle));
            match.Run(40);
            Assert.That(answers, Is.EqualTo(new[] { (InventoryReply)InventoryError.NothingToDo }));
            Assert.That(p.Inventory.Count(Item(scope)), Is.EqualTo(1));
            match.AssertBooksBalance();
            screen.Close(false);
        }

        [Test]
        public void TheTexts_NameThePartsAndWhatTheyDo()
        {
            Assert.That(InventoryActions.KnowsParts(Content, null) && InventoryActions.KnowsParts(Content, string.Empty));
            Assert.That(InventoryActions.KnowsParts(Content, $"{Silencer},{RedDot}"));
            Assert.That(InventoryActions.KnowsParts(Content, $"{Silencer},attachment.not_yet_known"), Is.False);
            Assert.That(InventoryActions.KnowsParts(Content, "weapon.ar_carbine"), Is.False, "not a part");
            var silencer = Content.PartOf(Content.Catalog[Item(Silencer)].PartNumber);
            Assert.That(InventoryActions.PartEffect(Content, silencer), Does.StartWith("Heard ").And.Contain("less far").And.Contain("no flash"));
            foreach (var part in Content.Parts.Attachments)
            {
                Assert.That(InventoryActions.PartEffect(Content, part), Is.Not.Empty, part.Id);
                Assert.That(InventoryActions.FitsOn(Content, Item(part.Id)),
                    part.Id == "attachment.scope_long" ? Does.EndWith("has one already") : Does.StartWith("Fits "), part.Id);
            }

            var carbine = Item("weapon.ar_carbine");
            var plain = InventoryActions.GunLine(Content, carbine, 12, null);
            Assert.That(plain, Is.EqualTo($"{Content.NameOf(carbine)}, 12 / {Content.Catalog[carbine].MagazineSize} rounds"));
            Assert.That(InventoryActions.GunLine(Content, carbine, 12, null, false), Is.EqualTo($"{Content.NameOf(carbine)}, 12 rounds"));
            Assert.That(InventoryActions.GunLine(Content, carbine, 1, Silencer, false), Does.Contain(", 1 round, with "));
            var fitted = InventoryActions.GunLine(Content, carbine, 12, $"{Silencer},{LargeMagazine},attachment.not_yet_known");
            Assert.That(fitted, Does.Contain($"/ {Content.Catalog[carbine].MagazineSize + Content.Catalog[Item(LargeMagazine)].PartRounds} rounds, with "));
            Assert.That(fitted, Does.Contain(Content.NameOf(Item(Silencer))).And.Contain(Content.NameOf(Item(LargeMagazine))));
        }

        /// <summary>A share of nothing is nothing, and most guns have no spread (ADR 009). The numbers can change while the game runs.</summary>
        [Test]
        public void APart_PromisesLessSpread_OnlyOnGunsThatHaveSome()
        {
            var weapons = PublishedCatalog.Copy(Content.Weapons);
            var part = ScriptableObject.CreateInstance<AttachmentDefinition>();
            try
            {
                var guns = weapons.Weapons.Where(w => !w.IsMelee).ToArray();
                Assert.That(guns.Length, Is.GreaterThan(3));
                for (var i = 0; i < guns.Length; i++)
                {
                    guns[i].Class = i == 0 ? WeaponClass.Shotgun : i < 3 ? WeaponClass.AssaultRifle : WeaponClass.Pistol;
                    guns[i].AttachmentSlots |= AttachmentSlotFlags.Optic;
                    guns[i].SpreadHipMillideg = guns[i].SpreadAdsMillideg = guns[i].SpreadMovingMillidegPerMps = 0;
                    guns[i].BloomPerShotMillideg = guns[i].BloomMaxMillideg = 0;
                }

                part.Slot = AttachmentSlotFlags.Optic;
                part.Effects = new AttachmentEffects { Spread = -100, Bloom = -200, Handling = -50 };
                var content = new ItemContent(ItemCatalogDefinition.Load(), weapons, Content.Parts);
                string Effect() => InventoryActions.PartEffect(content, part);
                Assert.That(Effect(), Is.EqualTo("5 % faster to draw"), "no gun has any");

                guns[0].SpreadAdsMillideg = 3000;
                Assert.That(Effect(), Is.EqualTo("Spread on shotguns -10 %, 5 % faster to draw"));
                guns[1].SpreadMovingMillidegPerMps = 10;
                Assert.That(Effect(), Does.StartWith($"Spread on shotguns and {WeaponWords.Name(guns[1])} -10 %"), "one rifle of two");
                part.Classes = new[] { WeaponClass.Shotgun };
                Assert.That(Effect(), Does.StartWith("Spread -10 %"), "every gun it fits");
                part.Classes = new[] { WeaponClass.Pistol };
                Assert.That(Effect(), Is.EqualTo("5 % faster to draw"), "it does not fit the guns that have some");

                part.Classes = new WeaponClass[0];
                part.Effects.Spread = 0;
                guns[1].BloomPerShotMillideg = guns[2].BloomPerShotMillideg = 100;
                Assert.That(Effect(), Is.EqualTo("5 % faster to draw"), "it may not grow");
                guns[1].BloomMaxMillideg = guns[2].BloomMaxMillideg = 500;
                Assert.That(Effect(), Does.StartWith("Spread per shot on rifles -20 %"));
            }
            finally
            {
                Object.DestroyImmediate(part);
                PublishedCatalog.Drop(weapons);
            }
        }

        /// <summary>The page before the match: a part this version does not know must keep the character out, and say so.</summary>
        [Test]
        public void TheMenu_NamesTheParts_AndNoticesAnUnknownOne()
        {
            var gun = new ItemDto { itemId = "i", definitionId = "weapon.ar_carbine", quantity = 1, loadedRounds = 0 };
            var before = WeaponCatalog.Active;
            WeaponCatalog.SetActive(Content.Weapons); // the menu asks the content of this process
            try
            {
                Assert.That(AccountMenu.Knows(gun));
                gun.attachments = Silencer;
                Assert.That(AccountMenu.Knows(gun));
                gun.attachments = Silencer + ",attachment.not_yet_known";
                Assert.That(AccountMenu.Knows(gun), Is.False);
            }
            finally
            {
                WeaponCatalog.SetActive(before);
            }

            gun.attachments = Silencer;
            Assert.That(AccountMenu.About(Content, Item(gun.definitionId), gun), Does.EndWith("with " + Content.NameOf(Item(Silencer))));
            foreach (var reply in new[] { InventoryReply.WeaponBusy, InventoryReply.PartsOff, (InventoryReply)InventoryError.DoesNotFit })
            {
                Assert.That(LootPrompt.NoticeFor(reply), Is.Not.EqualTo(LootPrompt.NoticeFor((InventoryReply)255)), reply.ToString());
            }
        }
    }
}
