using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Game.DevTools.Editor;
using Game.Net;
using Game.Zombies;
using Game.Zombies.Editor;
using Game.Zombies.Server;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Tests.Zombies
{
    /// <summary>Painted zombie zones (ADR 032): who shares the total, who gets the next one, what the editor does, who may have them.</summary>
    public sealed class ZombieZoneTests
    {
        private readonly List<Object> _made = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var made in _made) Object.DestroyImmediate(made);
            _made.Clear();
        }

        private ZombieDefinition Type(string id)
        {
            var type = ScriptableObject.CreateInstance<ZombieDefinition>();
            type.Id = id;
            _made.Add(type);
            return type;
        }

        /// <summary>One row of zones, each ten cells of 8 m long with a place in every cell.</summary>
        private ZombieZoneLayout Layout(params (int Alive, float PerMinute)[] zones)
        {
            var layout = ScriptableObject.CreateInstance<ZombieZoneLayout>();
            _made.Add(layout);
            layout.MapId = "test";
            (layout.Width, layout.Height) = (zones.Length * 10, 1);
            layout.Cells = Enumerable.Range(0, layout.Width).Select(c => (byte)(c / 10 + 1)).ToArray();
            layout.Places = Enumerable.Range(0, layout.Width).Select(c => layout.CentreOf(c)).ToArray();
            layout.Zones = zones.Select((z, i) => new ZombieZoneLayout.Zone
            {
                Id = $"zone-{i}", Name = $"Zone {i}", Alive = z.Alive, RefillPerMinute = z.PerMinute,
                Kinds = new[] { new ZombieZoneLayout.Kind { ZombieId = "zombie.a", Weight = 1 } },
            }).ToArray();
            return layout;
        }

        private ZombieZones Server(ZombieZoneLayout layout, int total, Func<Vector3, bool> usable = null) =>
            ZombieZones.Create(layout, new[] { Type("zombie.a"), Type("zombie.b") }, total, 5u, usable ?? (_ => true), out _);

        /// <summary>Runs the refill as the server does, with every try a success unless <paramref name="blocked"/> says no.</summary>
        private static List<(uint Tick, int Zone)> Run(ZombieZones zones, uint from, int ticks, Func<int, bool> blocked = null)
        {
            var spawned = new List<(uint, int)>();
            for (var tick = from; tick < from + ticks; tick++)
            {
                zones.Pass();
                var zone = zones.Next(tick);
                if (zone < 0) continue;
                var fails = blocked != null && blocked(zone);
                zones.Tried(zone, !fails, fails, tick);
                if (fails) continue;
                zones.Alive[zone]++;
                spawned.Add((tick, zone));
            }

            return spawned;
        }

        // ------------------------------------------------------------------ sharing a total

        [Test]
        public void TheServersTotal_IsSharedAsTheZonesNumbersAre()
        {
            Assert.That(ZombieZones.Share(new[] { 50, 30, 20 }, 100), Is.EqualTo(new[] { 50, 30, 20 }));
            Assert.That(ZombieZones.Share(new[] { 50, 30, 20 }, 500), Is.EqualTo(new[] { 250, 150, 100 }));
            Assert.That(ZombieZones.Share(new[] { 1, 1, 1 }, 5), Is.EqualTo(new[] { 2, 2, 1 }));
            Assert.That(ZombieZones.Share(new[] { 10, 0, 3 }, 4), Is.EqualTo(new[] { 3, 0, 1 }));
            Assert.That(ZombieZones.Share(new[] { 0, 0 }, 10), Is.Null);
            Assert.That(ZombieZones.Share(new[] { 5 }, 0), Is.Null);
        }

        [Test]
        public void WhateverTheNumbers_TheTotalIsExact_AndNobodyIsMoreThanOneOff()
        {
            var random = new System.Random(3);
            for (var run = 0; run < 300; run++)
            {
                var numbers = Enumerable.Range(0, random.Next(1, 40)).Select(_ => random.Next(0, 60)).ToArray();
                numbers[0]++;
                var total = random.Next(1, 1001);
                var shares = ZombieZones.Share(numbers, total);
                Assert.That(shares.Sum(), Is.EqualTo(total));
                for (var i = 0; i < numbers.Length; i++)
                {
                    Assert.That(shares[i], Is.EqualTo(numbers[i] * (double)total / numbers.Sum()).Within(1.0001d));
                    if (numbers[i] == 0) Assert.That(shares[i], Is.EqualTo(0));
                }
            }
        }

        [Test]
        public void AZoneWithoutAUsablePlace_LeavesItsShareToTheOthers()
        {
            var layout = Layout((10, 1f), (10, 1f));
            var zones = ZombieZones.Create(layout, new[] { Type("zombie.a") }, 20, 1u, at => at.x < 80f, out var dropped);
            Assert.That(dropped, Is.EqualTo(10));
            Assert.That((zones.Target(0), zones.Target(1)), Is.EqualTo((20, 0)));
            Assert.That(zones.AttemptsIn(1), Is.EqualTo(0));
            Assert.That(ZombieZones.Create(layout, new[] { Type("zombie.a") }, 20, 1u, _ => false, out _), Is.Null, "then the map's own places are used");
        }

        // ------------------------------------------------------------------ who gets the next one

        [Test]
        public void EachZone_ComesBackAtItsOwnRate()
        {
            var fast = Server(Layout((2000, 600f)), 1000);
            Assert.That(Run(fast, 1u, 30 * 60).Count, Is.EqualTo(300).Within(2), "600 a minute, and half the zombies: no turn is lost to rounding");
            var zones = Server(Layout((100, 60f), (100, 6f), (100, 0f)), 300);
            var spawned = Run(zones, 1u, 30 * 60);
            Assert.That(spawned.Count(s => s.Zone == 0), Is.EqualTo(60).Within(1));
            Assert.That(spawned.Count(s => s.Zone == 1), Is.EqualTo(6).Within(1));
            Assert.That(spawned.Count(s => s.Zone == 2), Is.EqualTo(0), "0 per minute is never");
            Assert.That(spawned.Select(s => s.Tick).Distinct().Count(), Is.EqualTo(spawned.Count), "one per tick");
        }

        [Test]
        public void WithMoreZombiesOnTheServer_AClearedZoneIsFullAfterTheSameTime()
        {
            foreach (var total in new[] { 20, 100 })
            {
                var zones = Server(Layout((10, 5f), (10, 5f)), total);
                zones.Alive[1] = zones.Target(1);
                var spawned = Run(zones, 1u, 30 * 60 * 3);
                Assert.That(zones.Alive[0], Is.EqualTo(zones.Target(0)));
                Assert.That(spawned.Last().Tick / 1800f, Is.EqualTo(2f).Within(0.05f), $"minutes, {total} zombies");
            }
        }

        [Test]
        public void OfThoseWhoseTurnItIs_TheOneThatMissesMostIsFirst()
        {
            var zones = Server(Layout((10, 600f), (10, 600f), (10, 600f)), 30);
            (zones.Alive[0], zones.Alive[1], zones.Alive[2]) = (8, 3, 6);
            Run(zones, 1u, 1);
            for (var i = 0; i < 40; i++) zones.Pass(); // everybody's turn
            Assert.That(zones.Next(50u), Is.EqualTo(1));
            zones.Alive[1] = 9;
            Assert.That(zones.Next(50u), Is.EqualTo(2));
            (zones.Alive[0], zones.Alive[1], zones.Alive[2]) = (10, 10, 10);
            Assert.That(zones.Next(50u), Is.EqualTo(-1), "all full");
        }

        [Test]
        public void AFullZone_SavesUpNoTurns()
        {
            var zones = Server(Layout((10, 60f)), 10);
            zones.Alive[0] = 10;
            Run(zones, 1u, 3000);
            zones.Alive[0] = 0;
            Assert.That(Run(zones, 3001u, 29), Is.Empty, "a second from now, not at once");
            Assert.That(Run(zones, 3030u, 95).Count, Is.EqualTo(3).Within(1));
        }

        [Test]
        public void AZoneWithPlayersInTheWay_SaysWaiting_AndDoesNotHoldUpTheOthers()
        {
            var zones = Server(Layout((50, 60f), (20, 60f)), 70);
            var tries = 0;
            var spawned = Run(zones, 1u, 30 * 10, zone =>
            {
                tries += zone == 0 ? 1 : 0;
                return zone == 0;
            });
            Assert.That((zones.IsWaiting(0), zones.IsWaiting(1)), Is.EqualTo((true, false)));
            Assert.That(spawned.Count(s => s.Zone == 1), Is.EqualTo(10).Within(1), "the other keeps its rate");
            Assert.That(tries, Is.EqualTo(10).Within(1), "once a second");
            var json = new StringBuilder();
            zones.AppendJson(json);
            Assert.That(json.ToString(), Is.EqualTo($"{{\"zone-0\":[0,50,\"waiting\"],\"zone-1\":[{zones.Alive[1]},20]}}"));

            Assert.That(Run(zones, 400u, 31).Count(s => s.Zone == 0), Is.GreaterThanOrEqualTo(1), "they left");
            Assert.That(zones.IsWaiting(0), Is.False);
        }

        /// <summary>
        /// The server has six turns a second for all zones. Eight large zones full of players must not use them up: the small one
        /// beside them comes back at its own rate, and they do at once when the players leave.
        /// </summary>
        [Test]
        public void ManyBlockedZones_LeaveTheServersTurnsToAFreeOne()
        {
            var numbers = Enumerable.Repeat((60, 120f), 8).Append((10, 30f)).ToArray();
            var total = numbers.Sum(n => n.Item1);
            var zones = Server(Layout(numbers), total);
            var refill = new ZombieRefill();
            var blocked = true;
            int most = 0, tries = 0, free = 0;
            void Run(uint from, uint to)
            {
                for (var tick = from; tick < to; tick++)
                {
                    zones.Pass();
                    if (!refill.Due(zones.Alive.Sum(), total, ZombieLaunchOptions.DefaultRefillPerS)) continue;
                    var now = 0;
                    var got = zones.Turn(tick, (int zone, uint _, out bool players) =>
                    {
                        now++;
                        players = blocked && zone < 8;
                        return !players;
                    }, out var failures);
                    Assert.That(failures, Is.EqualTo(0), "waiting for players is no failure");
                    most = Mathf.Max(most, now);
                    tries += now;
                    free += got == 8 ? 1 : 0;
                }
            }

            Run(1u, 1u + 10 * 30);
            Assert.That(free, Is.EqualTo(5).Within(1), "30 a minute for 10 s");
            Run(301u, 301u + 20 * 30);
            Assert.That(zones.Alive[8], Is.EqualTo(10), "full after 20 s");
            Assert.That(Enumerable.Range(0, 8).All(zones.IsWaiting), Is.True);
            Assert.That(most, Is.LessThanOrEqualTo(ZombieZones.TriesPerTurn));
            Assert.That(tries / 30f, Is.LessThanOrEqualTo(12f), "tries a second");
            blocked = false;
            Run(901u, 901u + 5 * 30);
            Assert.That(zones.Alive.Take(8).Sum(), Is.EqualTo(30).Within(2), "all six turns a second");
            Assert.That(zones.Alive.Take(8), Has.All.GreaterThan(0));
        }

        // ------------------------------------------------------------------ which kind, where

        [Test]
        public void TheKinds_ComeByTheirWeights()
        {
            var layout = Layout((10, 1f), (10, 1f), (10, 1f));
            layout.Zones[0].Kinds = new[]
            {
                new ZombieZoneLayout.Kind { ZombieId = "zombie.a", Weight = 30 }, new ZombieZoneLayout.Kind { ZombieId = "zombie.b", Weight = 90 },
                new ZombieZoneLayout.Kind { ZombieId = "zombie.gone", Weight = 500 },
            };
            layout.Zones[1].Kinds = new[] { new ZombieZoneLayout.Kind { ZombieId = "zombie.b", Weight = 0 } };
            layout.Zones[2].Kinds = Array.Empty<ZombieZoneLayout.Kind>();
            var zones = Server(layout, 30);
            var second = Enumerable.Range(0, 8000).Count(_ => zones.PickKind(0) == 1);
            Assert.That(second / 8000f, Is.EqualTo(0.75f).Within(0.03f), "a kind that is not there takes no part");
            Assert.That((zones.PickKind(1), zones.PickKind(2)), Is.EqualTo((-1, -1)), "none named: the server goes by the tier");
        }

        [Test]
        public void AllPlacesAreUsed_BeforeOneIsUsedAgain()
        {
            var layout = Layout((10, 1f), (10, 1f));
            var zones = Server(layout, 20);
            var first = Enumerable.Range(0, 10).Select(_ => zones.NextPlace(1)).ToList();
            Assert.That(first, Is.EquivalentTo(layout.Places.Skip(10)));
            Assert.That(first, Is.Not.EqualTo(layout.Places.Skip(10).ToList()), "in another order");
            Assert.That(zones.NextPlace(1), Is.EqualTo(first[0]));
        }

        [Test]
        public void TheCrowd_CountsTheLivingOfEachZone()
        {
            var world = new ZombieTestWorld(8);
            try
            {
                var alive = new int[2];
                var ids = Enumerable.Range(0, 5).Select(i => world.Spawn(new Vector3(i * 10f, 0f, 20f))).ToArray();
                for (var i = 0; i < 4; i++) world.Server.SetZone(ids[i], i == 0 ? 0 : 1);
                world.Server.CountZones(alive);
                Assert.That(alive, Is.EqualTo(new[] { 1, 3 }), "the fifth belongs to none");
                world.Hit(ids[1], ZombiePart.Head, 1000);
                world.Step(2);
                world.Server.CountZones(alive);
                Assert.That(alive, Is.EqualTo(new[] { 1, 2 }), "a corpse is not alive");
                world.Step(30 * 30); // its place in the crowd is used again
                for (var i = 0; i < 4; i++) world.Spawn(new Vector3(i * 10f, 0f, -20f));
                world.Server.CountZones(alive);
                Assert.That(alive, Is.EqualTo(new[] { 1, 2 }), "a new one belongs to no zone until somebody says so");
            }
            finally
            {
                world.Dispose();
            }
        }

        [Test]
        public void ALurkingZombie_StandsStill_UntilItNoticesSomebody()
        {
            var world = new ZombieTestWorld();
            try
            {
                var lone = world.Spawn(new Vector3(0f, 0f, 30f));
                var other = world.Spawn(new Vector3(60f, 0f, 30f));
                world.Server.SetLurking(lone);
                var walked = 0f;
                for (var i = 0; i < 60; i++)
                {
                    world.Step(30);
                    walked = Mathf.Max(walked, (world.Zombie(other).To.Position - world.Zombie(other).Home).magnitude);
                    Assert.That((world.Zombie(lone).To.Position - world.Zombie(lone).Home).magnitude, Is.LessThan(0.01f));
                }

                Assert.That(walked, Is.GreaterThan(1f), "the other one wanders");
                world.Players.Add(new ZombiePrey { EntityId = 9, Feet = new Vector3(0f, 0f, 40f) });
                world.Step(60);
                Assert.That(world.Zombie(lone).Target, Is.EqualTo(9));
                world.Players.Clear();
                world.Step(30 * 60);
                Assert.That(world.Zombie(lone).Lurks, Is.False, "from then on it wanders like the others");
                Assert.That(world.Zombie(lone).Target, Is.EqualTo(-1));
            }
            finally
            {
                world.Dispose();
            }
        }

        [Test]
        public void ANewZombie_InTheSamePlaceInTheCrowd_DoesNotLurk()
        {
            var world = new ZombieTestWorld(1);
            try
            {
                var index = world.Spawn(new Vector3(0f, 0f, 30f));
                world.Server.SetLurking(index);
                world.Hit(index, ZombiePart.Head, 1000);
                world.Step(30 * 30);
                Assert.That(world.Spawn(new Vector3(0f, 0f, 30f)), Is.EqualTo(index));
                Assert.That(world.Zombie(index).Lurks, Is.False);
            }
            finally
            {
                world.Dispose();
            }
        }

        [Test]
        public void TheNearestZombie_IsALivingOne()
        {
            var world = new ZombieTestWorld();
            try
            {
                Assert.That(world.Server.NearestTo(Vector3.zero), Is.EqualTo(float.PositiveInfinity));
                var near = world.Spawn(new Vector3(0f, 0f, 20f));
                world.Server.SetLurking(near);
                world.Server.SetLurking(world.Spawn(new Vector3(0f, 0f, -50f)));
                Assert.That(world.Server.NearestTo(Vector3.zero), Is.EqualTo(20f).Within(0.1f));
                Assert.That(world.Server.AnyNear(Vector3.zero, 25f), Is.True);
                world.Hit(near, ZombiePart.Head, 1000);
                world.Step(2);
                Assert.That(world.Server.NearestTo(Vector3.zero), Is.EqualTo(50f).Within(0.1f));
                Assert.That(world.Server.AnyNear(Vector3.zero, 25f), Is.False);
            }
            finally
            {
                world.Dispose();
            }
        }

        [Test]
        public void AServersZones_KnowWhoIsAloneAndWhoLurks()
        {
            var layout = Layout((3, 1f), (3, 1f));
            (layout.Zones[1].ApartM, layout.Zones[1].Lurks) = (50f, true);
            var zones = Server(layout, 6);
            Assert.That((zones.ApartM(0), zones.Lurks(0)), Is.EqualTo((0f, false)));
            Assert.That((zones.ApartM(1), zones.Lurks(1)), Is.EqualTo((50f, true)));
            layout.Zones[1].ApartM = -1f;
            Assert.That(layout.Problems(_ => true), Has.Count.EqualTo(1));
        }

        /// <summary>What the owner asked for: crowds where it is dangerous, a lone one now and then in the country (ADR 047).</summary>
        [Test]
        public void OnTheIsland_DangerousPlacesAreCrowded_AndTheCountryIsNearlyEmpty()
        {
            var layout = ZombieZoneEdits.Load(LocalMapGenerator.AlderVale);
            var cells = ZombieZoneEdits.CellsPerZone(layout);
            float Density(string id)
            {
                var index = Array.FindIndex(layout.Zones, z => z.Id == id);
                return layout.Zones[index].Alive / (cells[index] * layout.CellM * layout.CellM / 10000f);
            }

            foreach (var dangerous in new[] { "alder-crossing", "pacific-mall", "alder-air-service", "evacuation", "west-harbour", "freight" })
            {
                Assert.That(Density(dangerous), Is.GreaterThan(1.5f * Density("mill-end")), dangerous);
                Assert.That(Density(dangerous), Is.GreaterThan(3f * Density("st-brigid")), dangerous);
            }

            foreach (var country in new[] { ZombieZoneDanger.WoodsId, ZombieZoneDanger.FieldsId, "north-wood", "east-wood", "western-pasture" })
            {
                Assert.That(Density(country), Is.LessThan(1f).And.GreaterThan(0f), country);
                Assert.That(layout.Zones.Single(z => z.Id == country).ApartM, Is.GreaterThan(0f), country);
            }

            Assert.That(layout.Zones.Single(z => z.Id == ZombieZoneDanger.WoodsId).Lurks, Is.True);
        }

        [Test]
        public void TheZones_CanBeSwitchedOffAtTheStart()
        {
            var warnings = new List<string>();
            var usual = ZombieLaunchOptions.Parse(new[] { "game" }, _ => null, warnings);
            Assert.That((usual.UseZones, usual.ZoneStatsS), Is.EqualTo((true, 60f)));
            var off = ZombieLaunchOptions.Parse(new[] { "-zombieZones", "0", "-zombieZoneStats", "5" }, _ => null, warnings);
            Assert.That((off.UseZones, off.ZoneStatsS), Is.EqualTo((false, 5f)));
            Assert.That(warnings, Is.Empty);
        }

        // ------------------------------------------------------------------ the layout and its editor

        [Test]
        public void ABrokenLayout_IsToldInWords()
        {
            var layout = Layout((10, 1f), (5, 1f));
            List<string> Problems() => layout.Problems(id => id == "zombie.a");
            Assert.That(Problems(), Is.Empty);

            layout.Zones[1].Id = "zone-0";
            Assert.That(Problems(), Has.Count.EqualTo(1).And.Some.Contains("used twice"));
            layout.Zones[1].Id = "Zone \"1\"";
            Assert.That(Problems(), Has.Count.EqualTo(1).And.Some.Contains("small letters"));
            layout.Zones[1].Id = "zone-1";
            layout.Zones[1].Kinds[0].ZombieId = "zombie.b";
            Assert.That(Problems(), Has.Count.EqualTo(1).And.Some.Contains("no kind of zombie"));
            layout.Zones[1].Kinds[0] = new ZombieZoneLayout.Kind { ZombieId = "zombie.a", Weight = 0 };
            Assert.That(Problems(), Has.Count.EqualTo(1).And.Some.Contains("weight 0"));
            layout.Zones[1].Kinds = Array.Empty<ZombieZoneLayout.Kind>();
            layout.Zones[1].RefillPerMinute = float.NaN;
            Assert.That(Problems(), Has.Count.EqualTo(1).And.Some.Contains("per minute"));
            layout.Zones[1].RefillPerMinute = 0f;
            layout.Places = layout.Places.Take(10).ToArray();
            Assert.That(Problems(), Has.Count.EqualTo(1).And.Some.Contains("no place"));
            layout.Zones[1].Alive = 0;
            Assert.That(Problems(), Is.Empty, "an empty zone needs no place");
            layout.Zones[0].Alive = 0;
            Assert.That(Problems(), Has.Count.EqualTo(1).And.Some.Contains("No zone"));
            layout.Zones[0].Alive = 5;
            layout.Cells[3] = 9;
            Assert.That(Problems(), Has.Count.EqualTo(1).And.Some.Contains("does not exist"));
            layout.Cells = new byte[7];
            Assert.That(Problems(), Has.Count.EqualTo(1).And.Some.Contains("damaged"));
        }

        [Test]
        public void ThePaintbrush_ChangesTheCellsUnderIt()
        {
            var layout = Layout((10, 1f), (5, 1f));
            ZombieZoneEdits.FitGrid(layout, new Bounds(new Vector3(10f, 0f, -20f), new Vector3(400f, 10f, 240f)));
            Assert.That(layout.Cells.Length, Is.EqualTo(layout.Width * layout.Height));
            Assert.That(layout.CellAt(210f, 100f), Is.GreaterThanOrEqualTo(0), "the far corner is in the grid");
            Assert.That(layout.CellAt(layout.Origin.x - 0.1f, 0f), Is.EqualTo(-1));
            foreach (var cell in new[] { 0, 17, layout.Cells.Length - 1 })
            {
                var middle = layout.CentreOf(cell);
                Assert.That(layout.CellAt(middle.x, middle.z), Is.EqualTo(cell));
            }

            var changed = new HashSet<int>();
            var at = new Vector3(3f, 7f, 5f);
            ZombieZoneEdits.Paint(layout, ZombieZoneEdits.CellsWithin(layout, at, 24f), 1, changed);
            Assert.That(changed.Count, Is.EqualTo(Mathf.PI * 9f).Within(5f));
            Assert.That(ZombieZoneEdits.CellsPerZone(layout), Is.EqualTo(new[] { 0, changed.Count }));
            Assert.That(layout.ZoneAt(at), Is.EqualTo(1));
            changed.Clear();
            ZombieZoneEdits.Paint(layout, ZombieZoneEdits.CellsWithin(layout, at, 24f), 1, changed);
            Assert.That(changed, Is.Empty, "the same again is no change");
            ZombieZoneEdits.Paint(layout, ZombieZoneEdits.CellsWithin(layout, at, 1f), -1, changed);
            Assert.That(changed, Is.EquivalentTo(new[] { layout.CellAt(at.x, at.z) }), "a small brush still has the cell under it");
            Assert.That(layout.ZoneAt(at), Is.EqualTo(-1));
            var corner = ZombieZoneEdits.CellsWithin(layout, new Vector3(-5000f, 0f, 0f), 24f);
            Assert.That(corner, Is.Empty);
        }

        /// <summary>The first point on the ground takes the Undo step, also when the button went down beside the map.</summary>
        [Test]
        public void AStrokeThatBeginsInTheSky_StartsWhereTheGroundDoes()
        {
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _made.Add(floor);
            floor.layer = GameLayers.Level;
            floor.transform.position = new Vector3(-700f, 0f, -700f);
            Physics.SyncTransforms();
            using var overlay = new ZombieZoneOverlay();
            var firsts = new List<bool>();
            overlay.Stroke = (_, first, _) => firsts.Add(first);
            var mouse = new Event();
            overlay.Drag(new Ray(new Vector3(-650f, 50f, -700f), Vector3.down), mouse);
            Assert.That(firsts, Is.Empty);
            var ground = new Ray(new Vector3(-700f, 50f, -700f), Vector3.down);
            for (var i = 0; i < 3; i++) overlay.Drag(ground, mouse);
            Assert.That(firsts, Is.EqualTo(new[] { true, false, false }));
        }

        [Test]
        public void DeletingAZone_LeavesTheOthersWhereTheyAre()
        {
            var layout = Layout((10, 1f), (5, 1f), (7, 1f));
            ZombieZoneEdits.RemoveZone(layout, 1);
            Assert.That(layout.Zones.Select(z => z.Id), Is.EqualTo(new[] { "zone-0", "zone-2" }));
            Assert.That(ZombieZoneEdits.CellsPerZone(layout), Is.EqualTo(new[] { 10, 10 }));
            Assert.That(ZombieZoneEdits.PlacesPerZone(layout), Is.EqualTo(new[] { 10, 10 }));
            Assert.That(layout.ZoneAt(new Vector3(170f, 0f, 4f)), Is.EqualTo(1));
            Assert.That(ZombieZoneEdits.FreeId(layout, "Zone 2"), Is.EqualTo("zone-2-2"));
            Assert.That(ZombieZoneEdits.FreeId(layout, "Mrs. Ödman's  yard!"), Is.EqualTo("mrs-dman-s-yard"));
            Assert.That(ZombieZoneEdits.FreeId(layout, "???"), Is.EqualTo("zone"));
        }

        [Test]
        public void TheHeatMap_CountsTheZombiesNearby()
        {
            var layout = Layout((10, 1f), (30, 1f));
            var heat = ZombieZoneEdits.Heat(layout, 40);
            // One zombie per place in the first zone, three in the second; 40 m is five cells to each side.
            Assert.That(heat[5], Is.EqualTo(5f + 5f + 3f).Within(0.01f));
            Assert.That(heat[14], Is.EqualTo(1f + 30f).Within(0.01f));
            Assert.That(ZombieZoneEdits.Heat(layout, 80)[5], Is.EqualTo(26f).Within(0.01f), "twice the zombies on the server");
            Assert.That(ZombieZoneEdits.Expected(layout, 80), Is.EqualTo(new[] { 20, 60 }));
        }

        // ------------------------------------------------------------------ who may have it

        [Test]
        public void AServersScene_GetsTheZones_AndAClientsNever()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
            var layout = ZombieZoneEdits.Load(LocalMapGenerator.AlderVale); // after it: a new scene unloads assets
            Assert.That(layout, Is.Not.Null);
            ZombieZoneContent[] Found() => scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<ZombieZoneContent>(true)).ToArray();
            Assert.That(ZombieZoneSceneProcessor.Apply(scene, true), Is.Null);
            Assert.That(Found(), Is.Empty, "no map");

            var map = new GameObject("Map").AddComponent<MapInfo>();
            map.MapId = "nowhere";
            Assert.That(ZombieZoneSceneProcessor.Apply(scene, true), Is.Null);
            Assert.That(Found(), Is.Empty, "a map without a layout plays as before");

            map.MapId = LocalMapGenerator.AlderVale;
            Assert.That(ZombieZoneSceneProcessor.Apply(scene, true), Is.Null);
            Assert.That(Found().Single().Layout, Is.SameAs(layout));
            Assert.That(ZombieZoneSceneProcessor.Apply(scene, true), Is.Null);
            Assert.That(Found(), Has.Length.EqualTo(1), "once");

            Assert.That(ZombieZoneSceneProcessor.Apply(scene, false), Is.Null);
            Assert.That(Found(), Is.Empty, "a client loses even one that was in the scene");
        }

        /// <summary>What goes into every build by itself, or because something that does names it, must not lead to a layout.</summary>
        [Test]
        public void NothingAClientHas_LeadsToALayout()
        {
            var layouts = AssetDatabase.FindAssets("t:" + nameof(ZombieZoneLayout)).Select(AssetDatabase.GUIDToAssetPath).ToList();
            Assert.That(layouts, Is.Not.Empty);
            Assert.That(layouts.Where(p => p.Contains("/Resources/") || !p.StartsWith(ZombieZoneLayout.Folder + "/")), Is.Empty);
            var shipped = AssetDatabase.GetAllAssetPaths()
                .Where(p => p.StartsWith("Assets/") && (p.Contains("/Resources/") || p.EndsWith(".unity") && p.StartsWith("Assets/Game/")))
                .Append(LocalMapGenerator.ScenePath(LocalMapGenerator.AlderVale)).Where(File.Exists).ToArray();
            Assert.That(shipped.Length, Is.GreaterThan(3));
            Assert.That(AssetDatabase.GetDependencies(shipped, true).Intersect(layouts), Is.Empty);
        }

        [Test]
        public void TheIslandsZones_AreInOrder()
        {
            var layout = ZombieZoneEdits.Load(LocalMapGenerator.AlderVale);
            Assert.That(layout.MapId, Is.EqualTo(LocalMapGenerator.AlderVale));
            Assert.That(ZombieZoneEdits.Problems(layout), Is.Empty);
            foreach (var total in new[] { 150, 500, ZombieLaunchOptions.MaxZombies })
            {
                Assert.That(ZombieZoneEdits.Expected(layout, total).Sum(), Is.EqualTo(total));
            }
        }
    }
}
