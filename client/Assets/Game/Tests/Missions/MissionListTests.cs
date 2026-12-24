using System.Collections.Generic;
using System.Linq;
using Game.Missions;
using Game.Net;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using static Game.Tests.Missions.MissionWorld;
using Is = NUnit.Framework.Is;

namespace Game.Tests.Missions
{
    /// <summary>The list of missions (ADR 029): how risky each is, and the order players read them in.</summary>
    public sealed class MissionListTests
    {
        private MissionCatalog _catalog;
        private MapInfo _map;
        private ClientMissions _missions;
        private MissionList _list;

        [SetUp]
        public void SetUp()
        {
            _catalog = ScriptableObject.CreateInstance<MissionCatalog>();
            _catalog.Missions = Enumerable.Range(0, 5).Select(i =>
            {
                var mission = ScriptableObject.CreateInstance<MissionDefinition>();
                mission.Steps = new[] { new MissionStep { StationId = i + "a" }, new MissionStep { StationId = i + "b" } };
                return mission;
            }).ToArray();
            _map = new GameObject("Map of the test").AddComponent<MapInfo>();
            _map.Zones = new[] { Zone(0f, 5), Zone(1000f, 1), Zone(2000f, 1), Zone(3000f, 3), Zone(1090f, 4), Zone(5000f, 0, true) };

            // 0 in a zone of risk 5; 1 between risk 1 and 4 with its second step in the latter; 2 beside a zone of risk 1;
            // 3 in risk 3; 4 far from everything.
            var stations = new Dictionary<string, Vector3>
            {
                ["0a"] = At(10f), ["0b"] = At(-10f), ["1a"] = At(1000f), ["1b"] = At(1045f), ["2a"] = At(2080f), ["2b"] = At(2300f),
                ["3a"] = At(3000f), ["3b"] = At(3010f), ["4a"] = At(9000f), ["4b"] = At(9010f),
            };
            _missions = new ClientMissions();
            _missions.Begin(new MissionPlaces(_catalog, stations));
            _list = new MissionList();
            _list.Begin(_missions.Places, _map);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_map.gameObject);
            foreach (var mission in _catalog.Missions) Object.DestroyImmediate(mission);
            Object.DestroyImmediate(_catalog);
        }

        private static Vector3 At(float x) => new Vector3(x, 7f, 0f);

        private static MapZone Zone(float x, int tier, bool safe = false) => new MapZone { Id = "z" + x, Centre = At(x), Radius = 50f, Tier = tier, IsSafe = safe };

        private void Hear(params MissionState[] states)
        {
            var message = new MissionMessage();
            message.States.AddRange(states);
            _missions.Apply(message, 0f);
        }

        private int[] Order(float now = 0f, int zone = -1)
        {
            _list.Sort(_missions, now, zone);
            return Enumerable.Range(0, _list.Count).Select(i => _list[i]).ToArray();
        }

        [Test]
        public void TheRisk_IsTheOneOfTheMostDangerousPlace()
        {
            Assert.That(Enumerable.Range(0, 5).Select(_list.RiskOf), Is.EqualTo(new[] { 5, 4, 1, 3, 0 }));
            Assert.That(Enumerable.Range(0, 5).Select(_list.ZoneOf), Is.EqualTo(new[] { 0, 1, 2, 3, -1 }), "found where most of its places are");
            _map.Zones = new[] { Zone(0f, 5), Zone(20f, 3), Zone(0f, 5) };
            _map.Zones[1].Radius = 40f;
            _list.Begin(_missions.Places, _map);
            Assert.That((_list.ZoneOf(0), _list.RiskOf(0)), Is.EqualTo((1, 5)), "a small zone inside a large one");
            _list.Begin(_missions.Places, null);
            Assert.That(Enumerable.Range(0, 5).Select(_list.RiskOf), Is.All.Zero, "a map without zones");
            _list.Begin(null, _map);
            Assert.That(Order(), Is.Empty);
        }

        [Test]
        public void StartedFirst_ThenTheLowRisk_ThenWhatHasToWait()
        {
            Assert.That(Order(), Is.EqualTo(new[] { 2, 3, 1, 0, 4 }), "what nobody knows is last");
            Hear(new MissionState { Mission = 0, Step = 1 }, new MissionState { Mission = 2, WaitSeconds = 600 }, new MissionState { Mission = 3, WaitSeconds = 60 });
            Assert.That(Order(), Is.EqualTo(new[] { 0, 1, 4, 3, 2 }));
            Assert.That(Order(now: 61f), Is.EqualTo(new[] { 0, 3, 1, 4, 2 }), "one is open again");
            Assert.That(Order(zone: 3), Is.EqualTo(new[] { 3 }));
            Assert.That(Order(zone: 5), Is.Empty);
        }

        [Test]
        public void Sorting_MakesNoGarbage()
        {
            void Sort()
            {
                for (var i = 0; i < 50; i++)
                {
                    _list.Sort(_missions, i);
                }
            }

            Sort();
            Assert.That(Sort, ConstraintExtensions.AllocatingGCMemory(Is.Not));
        }

        // ------------------------------------------------------------------ the owner's missions, whatever their numbers

        /// <summary>The place in the list goes over the wire and an id is the mission's name for good.</summary>
        [Test]
        public void TheCatalog_IsOnlyEverAppendedTo()
        {
            var ids = MissionCatalog.Load().Missions.Select(m => m.Id);
            Assert.That(ids.Take(30), Is.EqualTo(new[]
            {
                "mission.t03", "mission.k16", "mission.05", "mission.04", "mission.02", "mission.w01", "mission.w02", "mission.w03", "mission.03",
                "mission.08", "mission.12", "mission.t02", "mission.11", "mission.13", "mission.15", "mission.20", "mission.01", "mission.09", "mission.10",
                "mission.17", "mission.19", "mission.22", "mission.06", "mission.14", "mission.18", "mission.23", "mission.25", "mission.t01", "mission.07",
                "mission.24",
            }));
        }

        /// <summary>What a player gets when it comes in, at its very largest: it must stay a small message.</summary>
        [Test]
        public void EverythingAboutAllMissions_IsASmallMessage()
        {
            var catalog = MissionCatalog.Load();
            var message = new MissionMessage { Reset = true };
            for (var i = 0; i < catalog.Missions.Length; i++)
            {
                message.States.Add(new MissionState
                {
                    Mission = (byte)i, Step = MissionDefinition.MaxSteps - 1, Runs = true, Progress = (int)MissionDefinition.MaxSeconds * 30,
                    WaitSeconds = MissionDefinition.MaxRepeatMinutes * 60,
                });
            }

            var writer = new ListWriter { Bytes = new List<byte>() };
            MissionCodec.Write(ref writer, message);
            Assert.That(writer.Bytes.Count, Is.LessThanOrEqualTo(2 + 8 * catalog.Missions.Length));
            Assert.That(writer.Bytes.Count, Is.LessThan(1000), "one packet");
            var reader = new ListReader { Bytes = writer.Bytes.ToArray() };
            var read = new MissionMessage();
            Assert.That(MissionCodec.Read(ref reader, read));
            Assert.That(read.States, Is.EqualTo(message.States));
        }

        /// <summary>The real missions by the real rules: a party of two, one of them only stands by; both get every crate, once, and wait.</summary>
        [Test]
        public void EveryMission_CanBeDoneByAParty_AndThenWaits()
        {
            using var world = new MissionWorld(MissionCatalog.Load());
            var does = world.Join();
            var stands = world.Join();
            world.Party.Add(does.Who);
            world.Party.Add(stands.Who);
            for (var mission = 0; mission < world.Places.Count; mission++)
            {
                for (var step = 0; step < world.Catalog.Missions[mission].Steps.Length; step++)
                {
                    stands.Feet = world.Places.Of(mission, step) + new Vector3(40f, 0f, 0f);
                    world.Do(does, mission, step);
                }

                var id = world.Catalog.Missions[mission].Id;
                Assert.That(world.Crates.Select(c => (c.Who, c.Mission)), Is.EquivalentTo(new[] { (does.Who, id), (stands.Who, id) }));
                world.Crates.Clear();
            }

            foreach (var walker in new[] { does, stands })
            {
                for (var mission = 0; mission < world.Places.Count; mission++)
                {
                    var minutes = world.Catalog.Missions[mission].RepeatMinutes;
                    Assert.That(walker.Client.WaitSeconds(mission, world.Seconds), minutes > 0 ? Is.InRange(1, minutes * 60) : Is.Zero);
                }
            }
        }
    }
}
