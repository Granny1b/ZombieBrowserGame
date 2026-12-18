using System;
using System.Collections.Generic;
using System.Linq;
using Game.Inventory.Server;
using Game.Net;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Inventory.Tests
{
    /// <summary>A map with one safe zone around the origin for as long as it lives.</summary>
    internal sealed class SafeMap : IDisposable
    {
        private readonly MapInfo _map = new GameObject("Map").AddComponent<MapInfo>();

        public SafeMap(float radius = 10f)
        {
            _map.Zones = new[] { new MapZone { Id = "safe.test", Radius = radius, IsSafe = true } };
            MapInfo.Active = _map;
        }

        public void Dispose()
        {
            MapInfo.Active = null;
            Object.DestroyImmediate(_map.gameObject);
        }
    }

    /// <summary>The stash in the world (ADR 020 Z4, V4): the chest, whose things it shows, and where it can be used.</summary>
    public sealed class StashMatchTests
    {
        private static readonly Vector3 Chest = new Vector3(9f, 0.8f, 0f);
        private static readonly Vector3 Inside = new Vector3(9f, 0f, 1f);
        private static readonly Vector3 Outside = new Vector3(11f, 0f, 0f); // in reach of the chest all the same

        private readonly Dictionary<TestPlayer, List<InventoryReply>> _answers = new Dictionary<TestPlayer, List<InventoryReply>>();
        private SafeMap _map;
        private TestMatch _match;
        private uint _chest;

        private static ItemContent Content => TestMatch.Content;

        private static int Item(string id) => Content.Catalog.IndexOf(id);

        [SetUp]
        public void SetUp()
        {
            _map = new SafeMap();
            _match = new TestMatch();
            _chest = _match.Server.AddChest(Chest);
            _answers.Clear();
        }

        [TearDown]
        public void TearDown() => _map?.Dispose();

        private TestPlayer Join(Vector3 feet, int weapon = -1)
        {
            var player = _match.Join(feet, weapon);
            var answers = _answers[player] = new List<InventoryReply>();
            player.Inventory.Answered += (_, reply, _) => answers.Add(reply);
            _match.Run(10);
            return player;
        }

        private void Open(TestPlayer player)
        {
            Assert.That(player.Inventory.Request(InventoryRequestKind.Open, _chest));
            _match.Run(10);
        }

        private TestPlayer JoinAndOpen()
        {
            var player = Join(Inside);
            Open(player);
            Assert.That(player.Inventory.IsStashOpen);
            return player;
        }

        private static ItemView Pistol(TestPlayer p) => p.Inventory.Equipment[(int)EquipSlot.Sidearm];

        private static ItemView Ammo(TestPlayer p) => p.Inventory.Backpack.First(i => !i.IsEmpty && i.Item == Item("ammo.9mm"));

        private static void PutIn(TestPlayer p, in ItemView item, int slot = InventoryRequest.AnySlot) =>
            Assert.That(p.Inventory.Request(InventoryRequestKind.Move, item.Handle, 0, InventoryPlace.Open, slot));

        private CharacterStash StashOf(TestPlayer p) => _match.Server.World.FindCharacter(_match.Server.CharacterIdOf(p)).Stash;

        private static void AssertBothSidesAgree(TestPlayer p)
        {
            Assert.That(p.OwnerState, Is.EqualTo(p.State));
            for (var slot = 0; slot < 4; slot++)
            {
                Assert.That(p.OwnerLoadout.WeaponIndexAt(slot), Is.EqualTo(p.Loadout.WeaponIndexAt(slot)));
                Assert.That(p.OwnerLoadout.Get(slot).Reserve, Is.EqualTo(p.Loadout.Get(slot).Reserve));
            }
        }

        [Test]
        public void EverybodySeesTheChest_AndItsOwnThingsInIt()
        {
            var a = JoinAndOpen();
            var b = JoinAndOpen();
            Assert.That(a.Inventory.Ground[_chest].Kind, Is.EqualTo(GroundKind.Stash));
            Assert.That((a.Inventory.OpenItems.Count, a.Inventory.OpenUsable), Is.EqualTo((200, 200)));
            var ammo = Ammo(a);
            PutIn(a, ammo, 5);
            _match.Run(20);
            Assert.That(a.Inventory.OpenItems[5].Quantity, Is.EqualTo(ammo.Quantity));
            Assert.That(a.Inventory.Backpack.All(i => i.IsEmpty));
            Assert.That(a.Loadout.Get(2).Reserve, Is.Zero, "rounds in the stash are not at hand");
            AssertBothSidesAgree(a);
            Assert.That(b.Inventory.OpenItems.All(i => i.IsEmpty));
            Assert.That(b.ContentsTold, Is.Zero, "nothing about it was even sent");

            // B knows the number all the same: a changed client can send anything.
            var stolen = a.Inventory.OpenItems[5].Handle;
            foreach (var request in new[]
                     {
                         new InventoryRequest { Id = 101, Kind = InventoryRequestKind.Pickup, Handle = stolen },
                         new InventoryRequest { Id = 102, Kind = InventoryRequestKind.Move, Handle = stolen, Place = InventoryPlace.Backpack, Slot = 1 },
                         new InventoryRequest { Id = 103, Kind = InventoryRequestKind.Move, Handle = stolen, Place = InventoryPlace.Open, Slot = 1 },
                         new InventoryRequest { Id = 104, Kind = InventoryRequestKind.Drop, Handle = stolen },
                         new InventoryRequest { Id = 105, Kind = InventoryRequestKind.Split, Handle = stolen, Amount = 1 },
                         new InventoryRequest { Id = 106, Kind = InventoryRequestKind.Use, Handle = stolen },
                     })
            {
                b.Send(request);
                _match.Run(15);
            }

            Assert.That(StashOf(a).Items[5].Quantity, Is.EqualTo(ammo.Quantity));
            Assert.That(StashOf(b).Items.IsEmpty);
            Assert.That(b.Inventory.Count(Item("ammo.9mm")), Is.EqualTo(ammo.Quantity), "only its own");

            // Its owner takes a part of it.
            Assert.That(a.Inventory.Request(InventoryRequestKind.Pickup, stolen, 4));
            _match.Run(20);
            Assert.That(Ammo(a).Quantity, Is.EqualTo(4));
            Assert.That(a.Inventory.OpenItems[5].Quantity, Is.EqualTo(ammo.Quantity - 4));
            AssertBothSidesAgree(a);
            _match.AssertBooksBalance();
        }

        [Test]
        public void AWeapon_GoesInAndOut_WithItsRounds()
        {
            var p = JoinAndOpen();
            var pistol = Pistol(p);
            PutIn(p, pistol, 199);
            _match.Run(60);
            Assert.That(Pistol(p).IsEmpty);
            Assert.That(p.Inventory.OpenItems[199].LoadedRounds, Is.EqualTo(pistol.LoadedRounds));
            Assert.That(p.Loadout.Get((int)EquipSlot.Sidearm).HasWeapon, Is.False);
            AssertBothSidesAgree(p);

            Assert.That(p.Inventory.Request(InventoryRequestKind.Pickup, p.Inventory.OpenItems[199].Handle));
            _match.Run(60);
            Assert.That(Pistol(p).Item, Is.EqualTo(pistol.Item), "worn at once, as from a body");
            Assert.That(Pistol(p).LoadedRounds, Is.EqualTo(pistol.LoadedRounds));
            Assert.That(StashOf(p).Items.IsEmpty);
            AssertBothSidesAgree(p);
            _match.AssertBooksBalance();
        }

        [Test]
        public void OnlyInTheZone_AndInReach()
        {
            var p = Join(Outside);
            Open(p);
            Assert.That(p.Inventory.OpenHandle, Is.Zero);
            p.Feet = Vector3.zero;
            Open(p);
            p.Feet = Inside;
            Open(p);
            Assert.That(_answers[p], Is.EqualTo(new[] { InventoryReply.NotInSafeZone, InventoryReply.TooFar, InventoryReply.Done }));
            Assert.That(p.Inventory.IsStashOpen);

            p.Feet = Outside;
            _match.Run(10);
            Assert.That(p.Inventory.OpenHandle, Is.Zero, "closed at the edge");
            p.Send(new InventoryRequest { Id = 99, Kind = InventoryRequestKind.Move, Handle = Ammo(p).Handle, Place = InventoryPlace.Open, Slot = 0 });
            _match.Run(10);
            Assert.That(p.Heard[99], Is.EqualTo(InventoryReply.NotOpen));
            Assert.That(StashOf(p).Items.IsEmpty);
            _match.AssertBooksBalance();
        }

        /// <summary>The weapon in the hands leaves them a moment later. What was right when it was asked must still be right then.</summary>
        [TestCase("edge", InventoryReply.NotInSafeZone)]
        [TestCase("reach", InventoryReply.TooFar)]
        public void ADepositThatWaits_IsCheckedAgain(string what, InventoryReply expected)
        {
            var p = JoinAndOpen();
            var pistol = Pistol(p);
            p.Margin = 40;
            var first = _answers[p].Count;
            PutIn(p, pistol, 3);
            _match.Run(5);
            p.Feet = what == "edge" ? Outside : Vector3.zero;
            _match.Run(90);
            Assert.That(_answers[p].Skip(first), Has.Member(expected));
            Assert.That(StashOf(p).Items.IsEmpty);
            Assert.That(Pistol(p).Handle, Is.EqualTo(pistol.Handle));
            Assert.That(p.Loadout.Get((int)EquipSlot.Sidearm).HasWeapon);
            AssertBothSidesAgree(p);
            _match.AssertBooksBalance();
        }

        /// <summary>Out of the zone and back with the stash open again before the tick: it is another opening, not the one it was asked in.</summary>
        [Test]
        public void ADepositThatWaits_DoesNotGoIntoTheNextOpening()
        {
            var p = JoinAndOpen();
            p.Margin = 40;
            var first = _answers[p].Count;
            PutIn(p, Pistol(p), 3);
            _match.Run(5);
            p.Feet = Outside;
            _match.Run(5);
            p.Feet = Inside;
            p.Send(new InventoryRequest { Id = 88, Kind = InventoryRequestKind.Open, Handle = _chest });
            _match.Run(90);
            Assert.That(_answers[p].Skip(first), Is.EqualTo(new[] { InventoryReply.NotOpen }));
            Assert.That(p.Heard[88], Is.EqualTo(InventoryReply.Done));
            Assert.That(p.Inventory.IsStashOpen);
            Assert.That(StashOf(p).Items.IsEmpty);
            Assert.That(Pistol(p).IsEmpty, Is.False);
            AssertBothSidesAgree(p);
            _match.AssertBooksBalance();
        }

        [Test]
        public void OpeningTheOpenStash_SendsNothingAgain()
        {
            var p = JoinAndOpen();
            PutIn(p, Ammo(p), 3);
            _match.Run(20);
            var told = p.ContentsTold;
            Assert.That(told, Is.GreaterThan(0));
            p.Send(new InventoryRequest { Id = 88, Kind = InventoryRequestKind.Open, Handle = _chest });
            _match.Run(20);
            Assert.That(p.Heard[88], Is.EqualTo(InventoryReply.Done));
            Assert.That(p.ContentsTold, Is.EqualTo(told));
            Assert.That(p.Inventory.IsStashOpen && p.Inventory.OpenItems[3].Quantity > 0);
        }

        /// <summary>One after the other: whoever closes the stash after a deposit has made the deposit.</summary>
        [Test]
        public void ClosingWaits_ForTheDepositBeforeIt()
        {
            var p = JoinAndOpen();
            var pistol = Pistol(p);
            p.Margin = 40;
            PutIn(p, pistol, 3);
            _match.Run(2);
            Assert.That(p.Inventory.Request(InventoryRequestKind.Close, _chest));
            _match.Run(10);
            Assert.That(p.Inventory.IsStashOpen);
            _match.Run(90);
            Assert.That(p.Inventory.IsStashOpen, Is.False);
            Assert.That(StashOf(p).Items[3].Item, Is.EqualTo(pistol.Item));
            Assert.That(Pistol(p).IsEmpty);
            AssertBothSidesAgree(p);
            _match.AssertBooksBalance();
        }

        /// <summary>The connection drops with the weapon on its way into the stash: the body left behind still has it, once.</summary>
        [Test]
        public void WhoDropsOut_WithADepositUnderWay_KeepsTheWeapon()
        {
            var p = JoinAndOpen();
            p.Margin = 40;
            PutIn(p, Pistol(p), 3);
            _match.Run(5);
            _match.Server.ForgetClient(p.ClientId);
            _match.Run(90); // even if its body went on stepping
            Assert.That(StashOf(p).Items.IsEmpty);
            p.IsAlive = false;
            _match.Server.OnDied(p);
            var body = _match.Server.World.Containers.Single(c => c.Kind == ContainerKind.Body);
            Assert.That(Enumerable.Range(0, body.SlotCount).Count(i => !body[i].IsEmpty && body[i].Item == Item("weapon.pistol_light")), Is.EqualTo(1));
            _match.AssertBooksBalance();
        }

        /// <summary>Until its tick the weapon fires on and reloads. What it fired is not in the stash, and no round is there twice.</summary>
        [Test]
        public void FiringAndReloading_WhileTheWeaponOrItsRoundsGoIn_CountsEveryRoundOnce([Values] bool weapon, [Values] bool reload)
        {
            var p = JoinAndOpen();
            var rounds = Rounds();
            Fire(p, 2);
            p.Margin = 110; // long enough for a whole reload
            PutIn(p, weapon ? Pistol(p) : Ammo(p), 3);
            _match.Run(3);
            Fire(p, 2);
            if (reload)
            {
                var pressed = (byte)(p.OwnerState.SeenReloadSeq + 1 & 3);
                var magazine = p.State.Magazine;
                _match.Run(20, q => { var now = TestMatch.Hold(q); now.ReloadSeq = pressed; return now; });
                _match.Run(40);
                Assert.That(p.State.Magazine, Is.EqualTo(magazine + 4), "reloaded from the spare rounds");
            }

            Assert.That(StashOf(p).Items.IsEmpty, "its tick has not come yet");
            _match.Run(200);
            Assert.That(StashOf(p).Items[3].IsEmpty, Is.False);
            Assert.That(Rounds(), Is.EqualTo(rounds - 4));
            AssertBothSidesAgree(p);
            _match.AssertBooksBalance();
        }

        private void Fire(TestPlayer p, int shots)
        {
            for (var i = 0; i < shots; i++)
            {
                var pressed = (byte)(p.OwnerState.SeenTriggerSeq + 1 & 3);
                _match.Run(12, q => { var now = TestMatch.Hold(q); now.TriggerSeq = pressed; return now; });
            }
        }

        private int Rounds(params ItemContainer[] without) =>
            _match.Server.World.Containers.Except(without).SelectMany(c => Enumerable.Range(0, c.SlotCount).Select(i => c[i])).Where(i => !i.IsEmpty)
                .Sum(i => i.LoadedRounds + (Content.Catalog[i.Item].Category == ItemCategory.Ammo ? i.Quantity : 0));

        [Test]
        public void DeathWithADepositUnderWay_DropsTheWeapon_AndStoresNothing()
        {
            var p = JoinAndOpen();
            PutIn(p, Ammo(p), 0);
            _match.Run(20);
            p.Margin = 40;
            PutIn(p, Pistol(p), 3);
            _match.Run(5);
            p.IsAlive = false;
            _match.Server.OnDied(p);
            _match.Run(80);
            Assert.That(Enumerable.Range(0, 200).Where(i => !StashOf(p).Items[i].IsEmpty), Is.EqualTo(new[] { 0 }));
            var body = _match.Server.World.Containers.Single(c => c.Kind == ContainerKind.Body);
            Assert.That(Enumerable.Range(0, body.SlotCount).Select(i => body[i]).Where(i => !i.IsEmpty).Select(i => i.Item),
                Is.EquivalentTo(new[] { Item("weapon.pistol_light"), Item("weapon.melee_fireaxe") }), "without what is in the stash");
            Assert.That(p.Inventory.OpenHandle, Is.Zero);
            _match.AssertBooksBalance();
        }

        [Test]
        public void WhoLeaves_TakesItsStashAlong_WhereNothingIsSaved([Values] bool dead)
        {
            var p = JoinAndOpen();
            var handle = Ammo(p).Handle;
            PutIn(p, Ammo(p));
            _match.Run(20);
            if (dead)
            {
                p.IsAlive = false;
                _match.Server.OnDied(p);
                _match.Run(5);
            }

            _match.Server.RemovePlayer(p);
            _match.Players.Remove(p);
            Assert.That(_match.Server.World.Characters, Is.Empty);
            Assert.That(_match.Server.World.Containers.Any(c => c.Kind == ContainerKind.Stash), Is.False);

            var next = JoinAndOpen();
            var had = next.Inventory.Count(Item("ammo.9mm"));
            next.Send(new InventoryRequest { Id = 70, Kind = InventoryRequestKind.Pickup, Handle = handle });
            _match.Run(20);
            Assert.That(next.Heard[70], Is.EqualTo((InventoryReply)InventoryError.ItemGone));
            Assert.That(next.Inventory.Count(Item("ammo.9mm")), Is.EqualTo(had));
            Assert.That(StashOf(next).Items.IsEmpty);
            _match.AssertBooksBalance();
        }

        /// <summary>Three players with wild requests around one chest, in and out of the zone: nothing is ever doubled or lost.</summary>
        [Test]
        public void WildRequests_LoseAndDoubleNothing([Values(1, 2, 3, 4)] int seed)
        {
            var random = new System.Random(seed);
            var places = new[] { Inside, Inside, Inside, Outside, new Vector3(8f, 0f, -1f), Vector3.zero };
            var players = new[]
            {
                Join(Inside, Content.WeaponOf(Item("weapon.ar_carbine"))), Join(Inside, Content.WeaponOf(Item("weapon.shotgun_pump"))), Join(Inside),
            };
            var thief = JoinAndOpen(); // asks for nothing but what lies in the stashes of the others
            var (its, attempts) = (Belongings(thief), 0);
            var others = new[] { InventoryRequestKind.Pickup, InventoryRequestKind.Pickup, InventoryRequestKind.Drop, InventoryRequestKind.Split, InventoryRequestKind.Close };
            var targets = new[] { InventoryPlace.Open, InventoryPlace.Open, InventoryPlace.Backpack, InventoryPlace.Equipment };
            var start = Units();
            var handles = new List<uint>();
            var (id, stored) = ((byte)0, 0);
            for (var step = 0; step < 900; step++)
            {
                foreach (var p in players)
                {
                    if (random.Next(12) == 0)
                    {
                        p.Feet = places[random.Next(places.Length)];
                    }

                    var of = random.Next(10) == 0 ? players[random.Next(3)] : p; // what is not its own is tried as well
                    handles.Clear();
                    handles.AddRange(of.Inventory.Equipment.Concat(of.Inventory.Backpack).Concat(of.Inventory.OpenItems)
                        .Where(i => !i.IsEmpty).Select(i => i.Handle));
                    handles.AddRange(p.Inventory.Ground.Keys);
                    var open = !p.Inventory.IsStashOpen && random.Next(3) == 0;
                    p.Send(new InventoryRequest
                    {
                        Id = ++id,
                        Handle = open ? _chest : handles[random.Next(handles.Count)],
                        Kind = open ? InventoryRequestKind.Open : random.Next(2) == 0 ? InventoryRequestKind.Move : others[random.Next(others.Length)],
                        Amount = random.Next(3) == 0 ? random.Next(1, 20) : 0,
                        Place = targets[random.Next(targets.Length)],
                        Slot = random.Next(4) == 0 ? InventoryRequest.AnySlot : (byte)random.Next(8),
                    });
                }

                var stashed = players.Where(p => p.Inventory.IsStashOpen).SelectMany(p => p.Inventory.OpenItems).Where(i => !i.IsEmpty).ToList();
                if (stashed.Count > 0)
                {
                    attempts++;
                    var all = new[] { InventoryRequestKind.Move, InventoryRequestKind.Move, InventoryRequestKind.Pickup, InventoryRequestKind.Drop, InventoryRequestKind.Split, InventoryRequestKind.Use };
                    thief.Send(new InventoryRequest
                    {
                        Id = id, Handle = stashed[random.Next(stashed.Count)].Handle, Kind = all[random.Next(all.Length)], Amount = random.Next(3),
                        Place = targets[random.Next(targets.Length)], Slot = random.Next(4) == 0 ? InventoryRequest.AnySlot : (byte)random.Next(8),
                    });
                }

                _match.Run(4);
                _match.AssertBooksBalance();
                Assert.That(Units(), Is.EqualTo(start), $"step {step}");
                Assert.That(Belongings(thief), Is.EqualTo(its), $"step {step}: taken from a stash of somebody else");
                stored += players.Count(p => !StashOf(p).Items.IsEmpty);
            }

            foreach (var p in players)
            {
                p.Feet = Inside;
            }

            _match.Run(90);
            foreach (var p in players)
            {
                AssertBothSidesAgree(p);
                Open(p);
                for (var slot = 0; slot < 200; slot++)
                {
                    var (seen, real) = (p.Inventory.OpenItems[slot], StashOf(p).Items[slot]);
                    Assert.That(seen.IsEmpty, Is.EqualTo(real.IsEmpty), $"slot {slot}");
                    Assert.That(seen.IsEmpty || seen.Item == real.Item && seen.Quantity == real.Quantity, $"slot {slot}");
                }
            }

            Assert.That(stored, Is.GreaterThan(200), "the stash was used");
            Assert.That(attempts, Is.GreaterThan(200), "there was something to steal");
        }

        /// <summary>Every thing on a player and in its stash, by its own id.</summary>
        private string Belongings(TestPlayer p)
        {
            var character = _match.Server.World.FindCharacter(_match.Server.CharacterIdOf(p));
            return string.Join(", ", new[] { character.Equipment, character.Backpack, character.Stash.Items }
                .SelectMany(c => Enumerable.Range(0, c.SlotCount).Select(i => c[i])).Where(i => !i.IsEmpty).Select(i => $"{i.Id} x{i.Quantity}"));
        }

        /// <summary>The same with weapons that fire and reload, deaths, and players who drop out and come back.</summary>
        [Test]
        public void AWildFight_LosesAndDoublesNothing([Values(1, 2, 3, 4)] int seed)
        {
            var random = new System.Random(seed);
            var places = new[] { Inside, Inside, Inside, Outside, new Vector3(8f, 0f, -1f) };
            var players = new List<TestPlayer>
            {
                Join(Inside, Content.WeaponOf(Item("weapon.ar_carbine"))), Join(Inside, Content.WeaponOf(Item("weapon.shotgun_pump"))), Join(Inside),
            };
            var kinds = new[] { InventoryRequestKind.Move, InventoryRequestKind.Move, InventoryRequestKind.Move, InventoryRequestKind.Pickup, InventoryRequestKind.Drop };
            var targets = new[] { InventoryPlace.Open, InventoryPlace.Open, InventoryPlace.Backpack, InventoryPlace.Equipment };
            var (things, rounds, deaths, drops, fired) = (Things(), Rounds(), 0, 0, 0);
            var id = (byte)0;
            var stored = 0;
            var abandoned = new List<(TestPlayer Player, int Until)>();
            for (var step = 0; step < 700; step++)
            {
                // Whose client is gone stands there for a while. Then it goes, with its own things and nothing else.
                foreach (var gone in abandoned.Where(a => a.Until <= step).ToList())
                {
                    abandoned.Remove(gone);
                    Remove(gone.Player);
                    (things, rounds) = (Things(), Rounds());
                }

                for (var n = 0; n < players.Count; n++)
                {
                    var p = players[n];
                    var event_ = random.Next(120);
                    if (event_ < 2)
                    {
                        // Dead, or its client gone: nothing may change by that alone.
                        if (event_ == 0)
                        {
                            p.IsAlive = false;
                            _match.Server.OnDied(p);
                            Assert.That(Things(), Is.EqualTo(things), $"step {step}");
                            Remove(p);
                            deaths++;
                        }
                        else
                        {
                            _match.Server.ForgetClient(p.ClientId);
                            _match.Players.Remove(p); // nobody steps it any more
                            abandoned.Add((p, step + 1 + random.Next(30)));
                            drops++;
                        }

                        players[n] = Join(Inside, random.Next(2) == 0 ? Content.WeaponOf(Item("weapon.ar_carbine")) : -1);
                        (things, rounds) = (Things(), Rounds());
                        continue;
                    }

                    if (random.Next(12) == 0)
                    {
                        p.Feet = places[random.Next(places.Length)];
                    }

                    if (!p.Inventory.IsStashOpen)
                    {
                        p.Send(new InventoryRequest { Id = ++id, Kind = InventoryRequestKind.Open, Handle = _chest });
                        continue;
                    }

                    var mine = p.Inventory.Equipment.Concat(p.Inventory.Backpack).Concat(p.Inventory.OpenItems).Where(i => !i.IsEmpty).Select(i => i.Handle)
                        .Concat(p.Inventory.Ground.Keys).ToList();
                    p.Send(new InventoryRequest
                    {
                        Id = ++id, Kind = kinds[random.Next(kinds.Length)], Handle = mine[random.Next(mine.Count)],
                        Amount = random.Next(3) == 0 ? random.Next(1, 20) : 0, Place = targets[random.Next(targets.Length)],
                        Slot = random.Next(4) == 0 ? InventoryRequest.AnySlot : (byte)random.Next(8),
                    });
                }

                var press = players.ToDictionary(p => p, _ => random.Next(6));
                _match.Run(5, p =>
                {
                    var now = TestMatch.Hold(p);
                    now.TriggerSeq = press[p] <= 2 ? (byte)(now.TriggerSeq + 1 & 3) : now.TriggerSeq;
                    now.ReloadSeq = press[p] == 3 ? (byte)(now.ReloadSeq + 1 & 3) : now.ReloadSeq;
                    now.RequestedSlot = press[p] == 4 ? (byte)((now.RequestedSlot + 1) % 4) : now.RequestedSlot;
                    return now;
                });
                _match.AssertBooksBalance();
                Assert.That(Things(), Is.EqualTo(things), $"step {step}");
                var left = Rounds();
                Assert.That(left, Is.LessThanOrEqualTo(rounds), $"step {step}: rounds out of nothing");
                fired += rounds - left;
                rounds = left;
                stored += players.Count(p => !StashOf(p).Items.IsEmpty);
            }

            _match.Run(120);
            foreach (var p in players)
            {
                AssertBothSidesAgree(p);
            }

            Assert.That((deaths > 3, drops > 3, fired > 20, stored > 200), Is.EqualTo((true, true, true, true)),
                $"{deaths} deaths, {drops} drops, {fired} rounds fired, {stored} times something in a stash");
        }

        /// <summary>It goes, and exactly what it had with it.</summary>
        private void Remove(TestPlayer p)
        {
            var character = _match.Server.World.FindCharacter(_match.Server.CharacterIdOf(p));
            var its = new[] { character.Equipment, character.Backpack, character.Stash.Items };
            var (things, rounds) = (Things(its), Rounds(its));
            _match.Server.RemovePlayer(p);
            _match.Players.Remove(p);
            Assert.That((Things(), Rounds()), Is.EqualTo((things, rounds)), "only its own things go with it");
        }

        /// <summary>Everything but rounds, which are fired.</summary>
        private string Things(params ItemContainer[] without) => string.Join(", ", _match.Server.World.Containers.Except(without).SelectMany(c => Enumerable.Range(0, c.SlotCount).Select(i => c[i]))
            .Where(i => !i.IsEmpty && Content.Catalog[i.Item].Category != ItemCategory.Ammo).GroupBy(i => i.Item).OrderBy(g => g.Key)
            .Select(g => $"{g.Key}: {g.Sum(i => i.Quantity)}"));

        private string Units()
        {
            var units = new SortedDictionary<int, int>();
            foreach (var container in _match.Server.World.Containers)
            {
                for (var slot = 0; slot < container.SlotCount; slot++)
                {
                    var item = container[slot];
                    if (!item.IsEmpty)
                    {
                        units.TryGetValue(item.Item, out var n);
                        units[item.Item] = n + item.Quantity;
                    }
                }
            }

            return string.Join(", ", units.Select(u => $"{u.Key}: {u.Value}"));
        }

        [Test]
        public void AChestOutsideEverySafeZone_OpensForNobody()
        {
            _map.Dispose();
            _map = null;
            var p = Join(Inside);
            Open(p);
            Assert.That(_answers[p], Is.EqualTo(new[] { InventoryReply.NotInSafeZone }));
        }

        [Test]
        public void ABot_LeavesTheChestAlone()
        {
            var p = Join(Inside);
            var bot = new BotLooter(p.Inventory, Content, 1);
            for (var i = 0; i < 1800; i++) // a minute: it does something every 2 to 6 s
            {
                bot.Plan(default, p.Feet, p.Eye, p.OwnerState.Slot, i / 30f);
                _match.Run(1);
            }

            Assert.That(p.Inventory.Requests, Is.GreaterThan(2), "it does other things");
            Assert.That(p.Inventory.IsStashOpen, Is.False);
            Assert.That(StashOf(p).Items.IsEmpty);
        }
    }
}
