using System;
using System.Collections.Generic;
using Game.Missions;
using Game.Missions.Server;
using Game.Net;
using UnityEngine;

namespace Game.Tests.Missions
{
    internal struct ListWriter : IStateByteWriter
    {
        public List<byte> Bytes;
        public void WriteByte(byte value) => Bytes.Add(value);
    }

    internal struct ListReader : IStateByteReader
    {
        public byte[] Bytes;
        public int At;
        public int Remaining => Bytes.Length - At;
        public byte ReadByte() => Bytes[At++];
    }

    /// <summary>A player with its own client, whose messages go through the real bytes both ways.</summary>
    internal sealed class Walker : IMissionLink
    {
        private readonly MissionWorld _world;

        public Walker(MissionWorld world)
        {
            _world = world;
            Client.Link = this;
            Client.Begin(world.Places);
        }

        public Guid Who = Guid.NewGuid();
        public readonly ClientMissions Client = new ClientMissions();
        public Vector3 Feet;
        public bool IsAlive = true;

        /// <summary>It has a body in the world (not between two lives).</summary>
        public bool IsHere = true;

        public int EntityId => _world.Walkers.IndexOf(this) + 1;

        public void Send(in MissionRequest request)
        {
            var writer = new ListWriter { Bytes = new List<byte>() };
            MissionCodec.WriteRequest(ref writer, request);
            var reader = new ListReader { Bytes = writer.Bytes.ToArray() };
            if (!MissionCodec.ReadRequest(ref reader, out var read)) throw new InvalidOperationException("the codec");
            _world.Server.Receive(Who, read);
        }

        /// <summary>What a changed client could send, whatever its own state is.</summary>
        public void Claim(int mission, bool holds = true) => Send(new MissionRequest { Holds = holds, Mission = (byte)mission });

        public void GoTo(int mission, int step) => Feet = _world.Places.Of(mission, step);
    }

    /// <summary>Two missions on flat ground, and everything the rules ask the rest of the server for.</summary>
    internal sealed class MissionWorld : IMissionWorld, IDisposable
    {
        public const int Bell = 0, Fort = 1, Elsewhere = 2;

        public readonly MissionServer Server = new MissionServer();
        public readonly MissionCatalog Catalog;
        public readonly MissionPlaces Places;
        public readonly List<Walker> Walkers = new List<Walker>();
        public readonly List<(Guid Who, string Mission, Vector3 Feet)> Crates = new List<(Guid, string, Vector3)>();
        public readonly List<(int Entity, Vector3 Place, float Metres)> Noises = new List<(int, Vector3, float)>();
        public Func<Vector3, Vector3, bool> Sight = (_, __) => true;
        public bool CratesWork = true;

        /// <summary>Who can get a crate; null = everybody.</summary>
        public Func<Guid, bool> CrateFor;

        /// <summary>The characters of one party.</summary>
        public readonly HashSet<Guid> Party = new HashSet<Guid>();

        private readonly MissionMessage _message = new MissionMessage();
        private readonly bool _isLent;

        public MissionWorld(float waitSeconds = -1f)
        {
            Catalog = ScriptableObject.CreateInstance<MissionCatalog>();
            Catalog.Missions = new[]
            {
                Mission("mission.bell", 1, Step("B1", 1f), Step("B2", 1f), Step("B3", 5f, 90f)),
                Mission("mission.fort", 1, Step("F1", 6f, 80f), Step("F2", 2f), Stay("F3", 12f, 6f), Stay("F4", 5f, 4f)),
                Mission("mission.elsewhere", 1, Step("X1", 1f)),
            };
            Places = new MissionPlaces(Catalog, new Dictionary<string, Vector3>
            {
                ["B1"] = new Vector3(0f, 0f, 0f), ["B2"] = new Vector3(100f, 0f, 0f), ["B3"] = new Vector3(50f, 0f, 0f),
                ["F1"] = new Vector3(0f, 0f, 500f), ["F2"] = new Vector3(60f, 0f, 500f), ["F3"] = new Vector3(120f, 0f, 500f),
                ["F4"] = new Vector3(120f, 0f, 560f),
            });
            Server.Begin(Places, this, waitSeconds);
        }

        /// <summary>Somebody else's missions, each place 1000 m from the next one. They stay when this goes.</summary>
        public MissionWorld(MissionCatalog catalog)
        {
            Catalog = catalog;
            _isLent = true;
            var stations = new Dictionary<string, Vector3>();
            foreach (var mission in catalog.Missions)
            {
                foreach (var step in mission.Steps)
                {
                    stations.Add(step.StationId, new Vector3(1000f * (stations.Count + 1), 0f, 0f));
                }
            }

            Places = new MissionPlaces(catalog, stations);
            Server.Begin(Places, this);
        }

        public uint Now { get; private set; }

        public float Seconds => Now / (float)NetworkTimings.ServerTickRate;

        private static MissionDefinition Mission(string id, int minutes, params MissionStep[] steps)
        {
            var mission = ScriptableObject.CreateInstance<MissionDefinition>();
            (mission.Id, mission.Title, mission.Place, mission.RepeatMinutes, mission.Steps) = (id, id, "Somewhere", minutes, steps);
            mission.Rewards = new[] { new MissionReward { ItemId = "ammo.9mm", Amount = 30 } };
            return mission;
        }

        private static MissionStep Step(string station, float seconds, float noise = 0f) => new MissionStep
        {
            StationId = station, Text = station, Kind = MissionStepKind.Hold, Seconds = seconds, RadiusM = 2f, NoiseM = noise,
        };

        private static MissionStep Stay(string station, float seconds, float radius) => new MissionStep
        {
            StationId = station, Text = station, Kind = MissionStepKind.Stay, Seconds = seconds, RadiusM = radius,
        };

        public Walker Join()
        {
            var walker = new Walker(this) { Feet = new Vector3(-50f, 0f, -50f) };
            Walkers.Add(walker);
            Server.Join(walker.Who);
            return walker;
        }

        public void Run(float seconds, Action each = null)
        {
            for (var i = 0; i < Mathf.RoundToInt(seconds * NetworkTimings.ServerTickRate); i++)
            {
                each?.Invoke();
                Tick();
            }
        }

        public void Tick()
        {
            Now++;
            var players = new List<MissionPlayer>();
            foreach (var walker in Walkers)
            {
                if (walker.IsHere)
                {
                    players.Add(new MissionPlayer
                    {
                        Who = walker.Who, EntityId = walker.EntityId, IsAlive = walker.IsAlive, Feet = walker.Feet,
                        Eye = walker.Feet + Vector3.up * 1.6f, Body = walker,
                    });
                }
            }

            Server.Tick(Now, players);
            foreach (var walker in Walkers)
            {
                if (Server.Compose(walker.Who, _message))
                {
                    var writer = new ListWriter { Bytes = new List<byte>() };
                    MissionCodec.Write(ref writer, _message);
                    var reader = new ListReader { Bytes = writer.Bytes.ToArray() };
                    var read = new MissionMessage();
                    if (!MissionCodec.Read(ref reader, read) || reader.Remaining > 0) throw new InvalidOperationException("the codec");
                    walker.Client.Apply(read, Seconds);
                }
            }
        }

        /// <summary>The player does the step like a person: goes there, holds F or waits, lets go.</summary>
        public void Do(Walker walker, int mission, int step)
        {
            walker.GoTo(mission, step);
            var definition = Catalog.Missions[mission].Steps[step];
            if (definition.Kind == MissionStepKind.Hold)
            {
                walker.Client.Hold(mission, Seconds);
            }

            Run(definition.Seconds + 0.1f);
            walker.Client.LetGo();
        }

        public void DoAll(Walker walker, int mission)
        {
            for (var step = 0; step < Catalog.Missions[mission].Steps.Length; step++)
            {
                Do(walker, mission, step);
            }
        }

        bool IMissionWorld.IsInSight(Vector3 eye, Vector3 place) => Sight(eye, place);

        bool IMissionWorld.GiveReward(in MissionPlayer player, MissionDefinition mission)
        {
            var works = CratesWork && (CrateFor == null || CrateFor(player.Who));
            if (works)
            {
                Crates.Add((player.Who, mission.Id, player.Feet));
            }

            return works;
        }

        void IMissionWorld.MakeNoise(in MissionPlayer player, Vector3 place, float metres) => Noises.Add((player.EntityId, place, metres));

        bool IMissionWorld.AreTogether(Guid a, Guid b) => a != b && Party.Contains(a) && Party.Contains(b);

        public void Dispose()
        {
            if (_isLent)
            {
                return;
            }

            foreach (var mission in Catalog.Missions) UnityEngine.Object.DestroyImmediate(mission);
            UnityEngine.Object.DestroyImmediate(Catalog);
        }
    }
}
