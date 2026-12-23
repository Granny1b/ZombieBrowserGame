using System;
using System.Collections.Generic;
using System.Linq;
using Game.Contracts.GameServer;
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

        public MissionServer Server { get; private set; } = new MissionServer();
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

        /// <summary>What the API would have, by character and mission. Everything goes through JSON as on the wire.</summary>
        public readonly Dictionary<(Guid Who, string Mission), MissionProgressDto> Saved = new Dictionary<(Guid, string), MissionProgressDto>();

        /// <summary>False: nothing is saved, or the API does not keep missions.</summary>
        public bool Saves = true;

        /// <summary>False: tickets still bring missions, but the API takes no more of them (it was just rolled back).</summary>
        public bool SavingWorks = true;

        /// <summary>The time of day when the server starts. It goes on with the ticks.</summary>
        public DateTime Started = new DateTime(2026, 12, 23, 23, 59, 0, DateTimeKind.Utc);

        /// <summary>The living guards, and every one that ever came.</summary>
        public readonly List<CrowdHandle> Guards = new List<CrowdHandle>();
        public readonly List<(string Zombie, Vector3 Place)> GuardsCame = new List<(string, Vector3)>();
        public Func<bool> RoomForGuards = () => true;
        public int GuardsAskedFor;

        private readonly MissionMessage _message = new MissionMessage();
        private readonly bool _isLent;
        private readonly float _waitSeconds;

        public MissionWorld(float waitSeconds = -1f)
        {
            _waitSeconds = waitSeconds;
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

        /// <summary>
        /// The server was killed and starts again after <paramref name="secondsLater"/>: it knows only what was saved, its ticks
        /// begin at 0, and the zombies are gone. Everybody comes back.
        /// </summary>
        public void Restart(float secondsLater = 0f)
        {
            Started += TimeSpan.FromSeconds(Seconds + secondsLater);
            Now = 0;
            Guards.Clear();
            Server = new MissionServer();
            Server.Begin(Places, this, _waitSeconds);
            foreach (var walker in Walkers)
            {
                walker.Client.Clear();
                Server.Join(walker.Who, SavedOf(walker));
            }

            Run(0.1f);
        }

        /// <summary>What a ticket brings; null from an API that does not keep missions.</summary>
        public MissionProgressDto[] SavedOf(Walker walker) => Saves ? Saved.Where(s => s.Key.Who == walker.Who).Select(s => s.Value).ToArray() : null;

        /// <summary>Its player goes and comes back.</summary>
        /// <param name="isNewVisit">The character had left the world in between.</param>
        public void Reconnect(Walker walker, bool isNewVisit)
        {
            walker.IsHere = false;
            Server.Leave(walker.Who);
            Run(0.1f);
            walker.IsHere = true;
            walker.Client.Clear();
            Server.Join(walker.Who, isNewVisit ? SavedOf(walker) : null);
            Run(0.1f);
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

        bool IMissionWorld.GiveReward(in MissionPlayer player, MissionDefinition mission, MissionProgressDto after, out bool isSaved)
        {
            var works = CratesWork && (CrateFor == null || CrateFor(player.Who));
            if (works)
            {
                Crates.Add((player.Who, mission.Id, player.Feet));
            }

            isSaved = works && ((IMissionWorld)this).Save(player.Who, after);
            return works;
        }

        bool IMissionWorld.Save(Guid who, MissionProgressDto progress)
        {
            if (Saves && SavingWorks)
            {
                Saved[(who, progress.missionId)] = JsonUtility.FromJson<MissionProgressDto>(JsonUtility.ToJson(progress));
            }

            return Saves && SavingWorks;
        }

        DateTime IMissionWorld.UtcNow => Started + TimeSpan.FromSeconds(Seconds);

        bool IMissionWorld.TryPlaceGuard(string zombieId, Vector3 place, float nearest, float farthest, out CrowdHandle guard)
        {
            GuardsAskedFor++;
            guard = default;
            if (nearest < 20f || farthest <= nearest || !RoomForGuards())
            {
                return false;
            }

            GuardsCame.Add((zombieId, place));
            guard = new CrowdHandle(CrowdIds.First, (uint)GuardsCame.Count); // the same place in the crowd again and again
            Guards.Add(guard);
            return true;
        }

        bool IMissionWorld.Lives(CrowdHandle guard) => Guards.Contains(guard);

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
