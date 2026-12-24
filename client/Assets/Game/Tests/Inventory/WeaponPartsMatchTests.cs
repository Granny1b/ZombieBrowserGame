using System;
using System.Collections.Generic;
using System.Linq;
using Game.Net.Combat;
using NUnit.Framework;
using UnityEngine;

namespace Game.Inventory.Tests
{
    /// <summary>
    /// ADR 034 in a running match, with a delay: parts are fitted and taken off by request, the owner's weapon step has them at
    /// the same tick as the server's, others are told, and no round or part is lost or made.
    /// </summary>
    public sealed class WeaponPartsMatchTests
    {
        private const string Large = "attachment.magazine_large", Silencer = "attachment.silencer", RedDot = "attachment.sight_red_dot";
        private const int Magazine = 3, Muzzle = 1, Optic = 0;

        private readonly List<InventoryReply> _answers = new List<InventoryReply>();
        private TestMatch _match;
        private TestPlayer _p;

        private static ItemContent Content => TestMatch.Content;

        private static int Item(string id) => Content.Catalog.IndexOf(id);

        private static int Carbine => Content.WeaponOf(Item("weapon.ar_carbine"));

        private static int Size => Content.Catalog[Item("weapon.ar_carbine")].MagazineSize;

        private static int More => Content.Catalog[Item(Large)].PartRounds;

        private ItemView Gun => _p.Inventory.Equipment[0];

        private int Spare => _p.Inventory.Count(Content.ItemOfAmmo(_p.Loadout.Get(0).AmmoKey));

        [SetUp]
        public void SetUp()
        {
            _answers.Clear();
            _match = new TestMatch();
            _p = _match.Join(default, Carbine);
            _p.Inventory.Answered += (_, reply, __) => _answers.Add(reply);
            _match.Run(30);
            Assert.That(_p.State.Slot, Is.Zero, "the carbine is in the hands");
            Assert.That(_p.State.Phase, Is.EqualTo(WeaponPhase.Ready));
        }

        private ItemView Packed(string id) => _p.Inventory.Backpack.FirstOrDefault(i => !i.IsEmpty && i.Item == Item(id));

        /// <summary>For an admin who looks (ADR 045): what is on the gun, and the rounds that are in it right now.</summary>
        [Test]
        public void ALook_ShowsThePartsAndTheRoundsLeft()
        {
            Take(Silencer);
            Assert.That(Fit(Silencer), Is.EqualTo(InventoryReply.Done));
            _match.Run(40, p => new WeaponInput
            {
                RequestedSlot = 0, RequestedFireMode = FireMode.Auto, Trigger = true, TriggerSeq = p.OwnerState.SeenTriggerSeq,
            });
            Assert.That(_p.Shots, Is.GreaterThan(0), "or this shows nothing");

            var seen = new List<CarriedItem>();
            Assert.That(_match.Server.TryLook(_p, seen));
            var gun = seen.Single(i => i.Place == InventoryPlace.Equipment && i.Slot == 0);
            Assert.That((gun.Item, gun.Rounds), Is.EqualTo((Item("weapon.ar_carbine"), (int)_p.State.Magazine)));
            Assert.That(gun.Parts, Is.EqualTo(Gun.Parts));
            Assert.That(gun.Parts.IsEmpty, Is.False);
            Assert.That(gun.Condition, Is.EqualTo(Gun.Durability));
            _match.Run(30);
            _match.AssertBooksBalance();
        }

        private void Take(params string[] ids)
        {
            Assert.That(_match.Server.DropCrate(_p, ids.Select(id => (id, 1)).ToArray()));
            _match.Run(24);
            var crate = _p.Inventory.Ground.Values.Last(g => g.Kind == GroundKind.Crate);
            _p.Feet = crate.Position;
            _p.Inventory.Request(InventoryRequestKind.Open, crate.Handle);
            _match.Run(24);
            foreach (var inside in _p.Inventory.OpenItems.Where(i => !i.IsEmpty).ToArray())
            {
                Assert.That(_p.Inventory.Request(InventoryRequestKind.Pickup, inside.Handle));
                _match.Run(24);
            }

            _answers.Clear();
        }

        private InventoryReply Fit(string id, uint gun = 0u, int ticks = 60)
        {
            Assert.That(_p.Inventory.RequestFit(Packed(id).Handle, gun != 0u ? gun : Gun.Handle));
            _match.Run(ticks);
            return _answers.Last();
        }

        private InventoryReply Unfit(int place, int ticks = 60)
        {
            Assert.That(_p.Inventory.RequestUnfit(Gun.Handle, place));
            _match.Run(ticks);
            return _answers.Last();
        }

        private void Fire(int shots)
        {
            var seq = _p.OwnerState.SeenTriggerSeq;
            for (var i = 0; i < shots; i++)
            {
                seq = WeaponInput.NextSeq(seq);
                var press = seq;
                _match.Run(12, p =>
                {
                    var input = TestMatch.Hold(p);
                    (input.TriggerSeq, input.RequestedFireMode) = (press, FireMode.Semi);
                    return input;
                });
            }
        }

        private void Reload(int ticks = 200)
        {
            var press = WeaponInput.NextSeq(_p.OwnerState.SeenReloadSeq);
            _match.Run(ticks, p =>
            {
                var input = TestMatch.Hold(p);
                input.ReloadSeq = press;
                return input;
            });
        }

        [TearDown]
        public void EverythingStillAgrees()
        {
            _match.Run(60);
            _match.AssertBooksBalance();
            foreach (var p in _match.Players)
            {
                Assert.That(p.Mismatches, Is.Zero, "weapon prediction");
                Assert.That(p.AmmoCorrections, Is.Zero, "rounds corrected");
                Assert.That(p.LateChanges, Is.Zero, "a change came too late");
                for (var slot = 0; slot < 4; slot++)
                {
                    Assert.That(p.OwnerLoadout.Get(slot).Parts, Is.EqualTo(p.Loadout.Get(slot).Parts));
                    Assert.That(p.OwnerLoadout.Get(slot).Reserve, Is.EqualTo(p.Loadout.Get(slot).Reserve));
                }
            }
        }

        [Test]
        public void AFittedPart_IsOnTheWeaponOnBothSides_AndEverybodySeesIt()
        {
            Take(Silencer);
            var plain = _p.Loadout.Get(0).Settings;
            Assert.That(_p.CarriedParts, Is.All.Zero);
            Assert.That(Fit(Silencer), Is.EqualTo(InventoryReply.Done));

            var number = Content.Catalog[Item(Silencer)].PartNumber;
            Assert.That(Gun.Parts[Muzzle], Is.EqualTo(number));
            Assert.That(Packed(Silencer).IsEmpty, "it is on the weapon now");
            var fitted = _p.Loadout.Get(0).Settings;
            Assert.That(fitted.Silenced && !plain.Silenced);
            Assert.That(fitted.NoiseRadiusCm, Is.LessThan(plain.NoiseRadiusCm));
            Assert.That(_p.OwnerLoadout.Get(0).Settings.NoiseRadiusCm, Is.EqualTo(fitted.NoiseRadiusCm));
            Assert.That(_p.CarriedParts[0], Is.EqualTo((ulong)number << 8 * Muzzle));

            Assert.That(Unfit(Muzzle), Is.EqualTo(InventoryReply.Done));
            Assert.That(_p.Loadout.Get(0).Settings.NoiseRadiusCm, Is.EqualTo(plain.NoiseRadiusCm));
            Assert.That(Packed(Silencer).IsEmpty, Is.False);
            Assert.That(_p.CarriedParts, Is.All.Zero);
        }

        [Test]
        public void ThePartOfAnotherKindOfWeapon_AndAMissingPart_AreRefused()
        {
            Take("attachment.stock_metal");
            Assert.That(Fit("attachment.stock_metal"), Is.EqualTo((InventoryReply)InventoryError.DoesNotFit));
            Assert.That(Unfit(Magazine), Is.EqualTo((InventoryReply)InventoryError.NothingToDo));
            Assert.That(Packed("attachment.stock_metal").IsEmpty, Is.False);
        }

        [Test]
        public void ALargeMagazine_HoldsMore_AndItsSurplusComesBackWhenItIsTakenOff()
        {
            Take(Large);
            var all = _p.State.Magazine + Spare;
            Assert.That(Fit(Large), Is.EqualTo(InventoryReply.Done));
            Assert.That(_p.State.Magazine, Is.EqualTo(Size), "it comes with no rounds");
            Reload();
            Assert.That(_p.State.Magazine, Is.EqualTo(Mathf.Min(all, Size + More)));
            Assert.That(_p.State.Magazine + Spare, Is.EqualTo(all));

            Assert.That(Unfit(Magazine), Is.EqualTo(InventoryReply.Done));
            Assert.That(_p.State.Magazine, Is.EqualTo(Mathf.Min(all, Size)));
            Assert.That(_p.State.Magazine + Spare, Is.EqualTo(all), "no round is lost or made");
            Assert.That(_p.Loadout.Get(0).Reserve, Is.EqualTo(Spare));
        }

        /// <summary>The weapon still fires between the request and the tick it happens at.</summary>
        [Test]
        public void ShotsFiredWhileItIsComingOff_AreNotGivenBack([Values(0, 2, 5)] int delay)
        {
            _p.Delay = delay;
            Take(Large);
            Fit(Large);
            Reload();
            var all = _p.State.Magazine + Spare;
            var before = _p.State.Magazine;
            Assert.That(before, Is.GreaterThan(Size));
            Assert.That(_p.Inventory.RequestUnfit(Gun.Handle, Magazine));
            var fired = 0;
            var seq = _p.OwnerState.SeenTriggerSeq;
            _match.Run(60, p =>
            {
                var input = TestMatch.Hold(p);
                input.RequestedFireMode = FireMode.Auto;
                input.Trigger = _p.Inventory.Pending > 0;
                input.TriggerSeq = input.Trigger ? WeaponInput.NextSeq(seq) : p.OwnerState.SeenTriggerSeq;
                return input;
            });
            fired = all - _p.State.Magazine - Spare;
            Assert.That(_answers.Last(), Is.EqualTo(InventoryReply.Done));
            Assert.That(_p.State.Magazine, Is.EqualTo(Mathf.Min(Size, before - fired)));
            Assert.That(fired, delay > 0 ? Is.InRange(1, 30) : Is.InRange(0, 30));
        }

        [Test]
        public void WhileItReloads_NothingIsFitted()
        {
            Take(RedDot);
            Fire(3);
            var press = WeaponInput.NextSeq(_p.OwnerState.SeenReloadSeq);
            WeaponInput Pressed(TestPlayer p)
            {
                var input = TestMatch.Hold(p);
                input.ReloadSeq = press;
                return input;
            }

            _match.Run(8, Pressed);
            Assert.That(_p.State.Phase, Is.EqualTo(WeaponPhase.Reloading));
            Assert.That(_p.Inventory.RequestFit(Packed(RedDot).Handle, Gun.Handle));
            _match.Run(12, Pressed);
            Assert.That(_answers.Last(), Is.EqualTo(InventoryReply.WeaponBusy));
            Assert.That(Gun.Parts.IsEmpty);
            _match.Run(200, Pressed);
            Assert.That(_p.State.Magazine, Is.EqualTo(Size));
        }

        /// <summary>A reload that starts before the part's tick ends there and moves no rounds.</summary>
        [Test]
        public void AReloadThatStartsMeanwhile_IsBrokenOff()
        {
            _p.Delay = 4;
            Take(RedDot);
            Fire(3);
            _match.Run(20);
            var left = _p.State.Magazine;
            Assert.That(_p.Inventory.RequestFit(Packed(RedDot).Handle, Gun.Handle));
            _match.Run(4);
            Reload(80);
            Assert.That(_answers.Last(), Is.EqualTo(InventoryReply.Done));
            Assert.That(_p.State.Magazine, Is.EqualTo(left));
        }

        [Test]
        public void AWeaponInTheBackpack_IsFittedAtOnce_AndBringsItsPartsToTheHands()
        {
            Take(Large, RedDot);
            var gun = Gun.Handle;
            Assert.That(_p.Inventory.Request(InventoryRequestKind.Move, gun, 0, InventoryPlace.Backpack, InventoryRequest.AnySlot));
            _match.Run(60);
            Assert.That(Gun.IsEmpty);
            Assert.That(Fit(Large, gun), Is.EqualTo(InventoryReply.Done));
            Assert.That(Fit(RedDot, gun), Is.EqualTo(InventoryReply.Done));
            Assert.That(_p.Loadout.Has(0), Is.False);
            Assert.That(_p.Inventory.Request(InventoryRequestKind.Move, gun, 0, InventoryPlace.Equipment, 0));
            _match.Run(60);
            Assert.That(_p.Loadout.Get(0).Settings.MagazineSize, Is.EqualTo(Size + More));
            Assert.That(_p.Loadout.Get(0).Parts, Is.EqualTo(Gun.Parts.Packed));
            Assert.That(Gun.Parts[Optic], Is.EqualTo(Content.Catalog[Item(RedDot)].PartNumber));
        }

        [Test]
        public void ADeadPlayersWeapon_KeepsItsParts_ForWhoeverTakesIt()
        {
            Take(Silencer);
            Fit(Silencer);
            var parts = Gun.Parts;
            var other = _match.Join(_p.Feet);
            _match.Run(10);
            _p.IsAlive = false;
            _match.Server.OnDied(_p);
            _match.Server.RemovePlayer(_p);
            _match.Players.Remove(_p);
            _match.Run(10);
            var body = other.Inventory.Ground.Values.First(g => g.Kind == GroundKind.Body);
            other.Feet = body.Position;
            other.Inventory.Request(InventoryRequestKind.Open, body.Handle);
            _match.Run(10);
            var gun = other.Inventory.OpenItems.First(i => !i.IsEmpty && i.Item == Item("weapon.ar_carbine"));
            Assert.That(gun.Parts, Is.EqualTo(parts), "one sees them in the bag");
            other.Inventory.Request(InventoryRequestKind.Move, gun.Handle, 0, InventoryPlace.Equipment, 0);
            _match.Run(60);
            Assert.That(other.Loadout.Get(0).Parts, Is.EqualTo(parts.Packed));
            Assert.That(other.CarriedParts[0], Is.EqualTo(parts.Packed));
        }

        /// <summary>Somebody who shoots, reloads, loots, dies, and fits and takes off parts all the time.</summary>
        [Test]
        public void FittingAtRandom_NeverMispredicts_AndKeepsTheBooks([Values(1, 2, 3, 4, 5, 6)] int seed, [Values(0, 2, 5)] int delay)
        {
            var match = InventoryMatchTests.RandomMatch(seed, delay, margin: 4, parts: true);
            foreach (var p in match.Players)
            {
                Assert.That(p.LateChanges, Is.Zero);
                Assert.That(p.Mismatches, Is.Zero, $"player {p.ClientId}: weapon state corrected");
                Assert.That(p.AmmoCorrections, Is.Zero, $"player {p.ClientId}: ammo corrected, of {p.AmmoMessages} messages");
            }

            var fits = match.Server.Journal.Changes.Count(c => c.Reason == Server.ItemChangeReason.Fit);
            Assert.That(fits, Is.GreaterThan(10));
        }

        /// <summary>
        /// The same with every change arriving too late, as on a line that loses packets: both sides end in the same state (the
        /// match checks that), and every shot of the server's weapon step took exactly one round from an item.
        /// </summary>
        [Test]
        public void PartsThatComeTooLate_EndInTheServersState_AndEveryShotCostsOneRound([Values(1, 2, 3, 4, 5, 6)] int seed)
        {
            var match = InventoryMatchTests.RandomMatch(seed, 3, margin: -2, parts: true);
            Assert.That(match.Players.Sum(p => p.LateParts), Is.GreaterThan(0));
            foreach (var p in match.Players)
            {
                match.Server.RemovePlayer(p); // what was fired since the last reload is written down
            }

            var rounds = match.Server.Journal.Changes.Where(c => c.Reason == Server.ItemChangeReason.Fired)
                .Sum(c => c.Before.LoadedRounds - c.After.LoadedRounds);
            Assert.That(rounds, Is.GreaterThan(100));
            Assert.That(rounds, Is.EqualTo(match.Players.Sum(p => p.Shots)));
        }

        [Test]
        public void SwappingWithBodiesAndParts_KeepsTheBooks([Values(1, 2, 3, 4, 5, 6)] int seed) =>
            InventoryMatchTests.RandomMatch(seed, seed % 4, margin: 4 + 15 * (seed % 3), bodies: true, parts: true);

        // ------------------------------------------------------------------ bytes

        [Test]
        public void ALoadoutChange_WithParts_ComesBackTheSame()
        {
            var parts = ((ulong)Content.Catalog[Item(Silencer)].PartNumber << 8) | ((ulong)Content.Catalog[Item(Large)].PartNumber << 24);
            Assert.That(Content.TryGet(Carbine, parts, out var gun));
            gun.Magazine = 7;
            var change = new LoadoutChange { Tick = 77 };
            change.Slots.Add(new LoadoutChange.SlotChange { Slot = 0, From = LoadoutChange.NotFromSlot, Entry = gun });
            change.Slots.Add(new LoadoutChange.SlotChange { Slot = 1, From = 1, Entry = gun });
            var bytes = LoadoutChangeCodec.Write(change);
            Assert.That(LoadoutChangeCodec.TryRead(bytes, Content, out var read));
            Assert.That(read.Slots[0].Entry.Parts, Is.EqualTo(parts));
            Assert.That(read.Slots[0].Entry.Magazine, Is.EqualTo(7));
            Assert.That(read.Slots[1].From, Is.EqualTo(1));
            Assert.That(read.Slots[1].Entry.Settings.MagazineSize, Is.EqualTo(Size + More));
            for (var length = 0; length < bytes.Length; length++)
            {
                Assert.That(LoadoutChangeCodec.TryRead(bytes.Take(length).ToArray(), Content, out _), Is.False);
            }
        }

        [Test]
        public void APartThatDoesNotGoThere_IsNoWeapon()
        {
            var wrong = (ulong)Content.Catalog[Item(Silencer)].PartNumber; // a silencer on the sight's place
            Assert.That(Content.TryGet(Carbine, wrong, out _), Is.False);
            Assert.That(Content.TryGet(Carbine, 200UL, out _), Is.False);
        }

        [Test]
        public void BothPackings_Agree()
        {
            var random = new System.Random(5);
            for (var i = 0; i < 200; i++)
            {
                var parts = default(WeaponParts);
                for (var place = 0; place < WeaponParts.Places; place++)
                {
                    parts = parts.With(place, random.Next(3) * random.Next(86));
                }

                var bytes = new List<byte>();
                FittedParts.Write(bytes, parts.Packed);
                var at = 0;
                Assert.That(FittedParts.TryRead(bytes.ToArray(), ref at, out var read));
                Assert.That(at, Is.EqualTo(bytes.Count));
                Assert.That(read, Is.EqualTo(parts.Packed));
                Assert.That(Enumerable.Range(0, WeaponParts.Places).Select(n => FittedParts.At(read, n)),
                    Is.EqualTo(Enumerable.Range(0, WeaponParts.Places).Select(n => parts[n])));
            }

            Assert.That(FittedParts.Places, Is.EqualTo(WeaponParts.Places));
        }

        [Test]
        public void WhatOthersAreTold_IsNothingWithoutParts_AndComesBackTheSame()
        {
            var buffer = new List<byte>();
            Assert.That(WeaponsParts.Write(1, new ulong[4], buffer), Is.Null);
            var parts = new[] { 0x0102UL, 0UL, 0x0500000000UL, 0UL };
            var bytes = WeaponsParts.Write(2, parts, buffer).ToArray();
            var read = new ulong[4];
            Assert.That(WeaponsParts.TryRead(bytes, read), Is.EqualTo(2));
            Assert.That(read, Is.EqualTo(parts));
            Assert.That(WeaponsParts.TryRead(bytes.Take(bytes.Length - 1).ToArray(), read), Is.EqualTo(-1));
            Assert.That(WeaponsParts.TryRead(null, read), Is.EqualTo(-1));
            Assert.That(read, Is.All.Zero);
        }
    }
}
