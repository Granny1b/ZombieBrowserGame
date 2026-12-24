using System;
using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using Game.Net.Server;
using Game.Zombies;
using Game.Zombies.Server;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.Zombies
{
    /// <summary>Flat ground with optional boxes and a ledge, as pure maths.</summary>
    internal sealed class FakeZombieLevel : IZombieLevel, ILevelRaycaster
    {
        public readonly List<Bounds> Walls = new List<Bounds>();
        public float EdgeX = float.PositiveInfinity;

        /// <summary>Rays asked for: sight, and whether a blow lands.</summary>
        public int Looks;

        public bool Cast(Vector3 bottom, Vector3 top, float radius, Vector3 direction, float distance, out float hitDistance, out Vector3 normal)
        {
            hitDistance = distance;
            normal = Vector3.zero;
            var any = false;
            foreach (var wall in Walls)
            {
                if (wall.max.y < bottom.y - radius || wall.min.y > top.y + radius) continue;
                var grown = wall;
                grown.Expand(new Vector3(radius * 2f, 100f, radius * 2f));
                if (grown.Contains(bottom) || !grown.IntersectRay(new Ray(bottom, direction), out var t) || t > hitDistance) continue;
                hitDistance = t;
                any = true;
                var local = bottom + direction * t - wall.center;
                normal = Mathf.Abs(local.x) / grown.extents.x > Mathf.Abs(local.z) / grown.extents.z
                    ? new Vector3(Mathf.Sign(local.x), 0f, 0f)
                    : new Vector3(0f, 0f, Mathf.Sign(local.z));
            }

            return any;
        }

        public bool Fits(Vector3 bottom, Vector3 top, float radius)
        {
            foreach (var wall in Walls)
            {
                if (wall.max.y < bottom.y - radius || wall.min.y > top.y + radius) continue;
                var grown = wall;
                grown.Expand(new Vector3(radius * 2f, 100f, radius * 2f));
                if (grown.Contains(bottom)) return false;
            }

            return true;
        }

        public bool Ground(Vector3 from, float depth, out float height)
        {
            height = 0f;
            return from.x <= EdgeX && from.y >= 0f && from.y <= depth;
        }

        public bool Blocked(Vector3 from, Vector3 to)
        {
            Looks++;
            var way = to - from;
            return Raycast(from, way.normalized, way.magnitude, out _);
        }

        public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out float distance)
        {
            distance = maxDistance;
            foreach (var wall in Walls)
            {
                if (!wall.Contains(origin) && wall.IntersectRay(new Ray(origin, direction), out var t) && t < distance) distance = t;
            }

            return distance < maxDistance;
        }
    }

    internal sealed class HitLog : IShotResultSink
    {
        public readonly List<ShotHit> Hits = new List<ShotHit>();
        public readonly List<int> Damage = new List<int>();
        public void OnShotResolved(in FireSubmission submission, in FireResult result) { }

        public void OnHit(in ShotHit hit, in WeaponSettings weapon)
        {
            Hits.Add(hit);
            Damage.Add(DamageModel.HitCentiHp(weapon, hit.Region, hit.DistanceCm));
        }
    }

    internal struct ByteSink : IStateByteWriter
    {
        public List<byte> Bytes;
        public void WriteByte(byte value) => Bytes.Add(value);
    }

    internal sealed class ByteCursor
    {
        public byte[] Bytes;
        public int At;
    }

    internal struct ByteSource : IStateByteReader
    {
        public ByteCursor Cursor;
        public int Remaining => Cursor.Bytes.Length - Cursor.At;

        public byte ReadByte()
        {
            if (Cursor.At >= Cursor.Bytes.Length) throw new InvalidOperationException("read past the end");
            return Cursor.Bytes[Cursor.At++];
        }
    }

    /// <summary>Server, wire and one client in one process: every message goes through the codec.</summary>
    internal sealed class ZombieTestWorld
    {
        public const int Client = 1;
        public const int Shooter = 3;

        public readonly FakeZombieLevel Level = new FakeZombieLevel();
        public readonly ZombieServer Server;
        public readonly HitValidationService Validation;
        public readonly HitLog PlayerHits = new HitLog();
        public readonly ZombieCrowd Crowd = new ZombieCrowd();
        public readonly List<ZombiePrey> Players = new List<ZombiePrey>();
        public readonly ZombieDefinition Definition;
        public Vector3 ClientAt = Vector3.zero;
        public ScopeSight Sight;
        public bool ClientListens = true;
        public uint Tick = 100;
        public int LastBytes;
        private readonly ZombieMessage _out = new ZombieMessage();
        public readonly ZombieMessage In = new ZombieMessage();
        private readonly List<byte> _bytes = new List<byte>();

        public ZombieTestWorld(int capacity = 64, uint seed = 7, int perClient = 0)
        {
            Definition = ScriptableObject.CreateInstance<ZombieDefinition>();
            var definitions = new[] { Definition };
            ZombieCatalog.RegisterHitShapes(definitions);
            Server = new ZombieServer(Level);
            var rules = ZombieCrowdRules.Default;
            if (perClient > 0) rules.MaxPerClient = perClient;
            Server.Begin(definitions, capacity, seed, rules);
            Validation = new HitValidationService(HitboxHistory.DefaultCapacity, Level) { LogShots = false, MatchSecret = seed };
            Validation.ResultSink = new ShotResultRouter(PlayerHits, Server);
        }

        public ZombieInstance Zombie(int index) => Server.Zombies[index];

        public int Spawn(Vector3 feet, float yaw = 0f)
        {
            Assert.That(Server.TrySpawn(0, feet, yaw, Tick, out var index), Is.True);
            return index;
        }

        public void Step(int ticks = 1)
        {
            for (var i = 0; i < ticks; i++)
            {
                Tick++;
                Server.Step(Tick, Players, Validation, PlayerHits);
                _pellets.Clear();
                if (!ClientListens) continue;
                if (Server.Compose(Client, ClientAt, Tick, _out, Sight)) Deliver();
                else LastBytes = 0;
            }
        }

        private void Deliver()
        {
            _bytes.Clear();
            var sink = new ByteSink { Bytes = _bytes };
            ZombieCodec.Write(ref sink, _out);
            LastBytes = _bytes.Count;
            var source = new ByteSource { Cursor = new ByteCursor { Bytes = _bytes.ToArray() } };
            Assert.That(ZombieCodec.Read(ref source, In), Is.True);
            Assert.That(source.Remaining, Is.EqualTo(0));
            Crowd.Apply(In);
        }

        /// <summary>A rifle of exactly this damage that does the same everywhere.</summary>
        public static WeaponSettings Gun(int hp, ShotKind kind = ShotKind.Bullet)
        {
            var gun = WeaponSettings.TestRifle;
            gun.DamageCentiHp = hp * 100;
            gun.HeadPermille = gun.TorsoPermille = 1000;
            gun.LegsPermille = 500; // must not matter for zombies
            gun.AmmoDamagePermille = 1000;
            gun.Falloff = null;
            gun.SpreadHipMillideg = gun.SpreadAdsMillideg = gun.SpreadMovingMillidegPerMps = gun.BloomPerShotMillideg = 0;
            return gun;
        }

        /// <summary>A hit the validation already accepted.</summary>
        public void Hit(int index, ZombiePart part, int hp, int client = Client, uint input = 1, ShotKind kind = ShotKind.Bullet,
            int shooter = Shooter, int pellet = -1) => Hit(index, part, Gun(hp, kind), 0, client, input, kind, shooter, pellet);

        public void Hit(int index, ZombiePart part, in WeaponSettings weapon, int distanceCm, int client = Client, uint input = 1,
            ShotKind kind = ShotKind.Bullet, int shooter = Shooter, int pellet = -1)
        {
            // Without a number: the pellets of a shot in the order they come, the centre one first.
            var shot = (shooter, input, index);
            _pellets.TryGetValue(shot, out var next);
            _pellets[shot] = next + 1;
            Server.OnHit(new ShotHit
            {
                Pellet = (byte)(kind != ShotKind.Pellets ? 0 : pellet >= 0 ? pellet : next),
                DistanceCm = distanceCm, AttackerId = shooter, AttackerClientId = client, VictimId = CrowdIds.ToEntity(index), Part = (byte)part,
                Region = ZombieHitShapes.Region(part), InputTick = input, Kind = kind, Origin = new Vector3(0f, 1.6f, -10f),
                VictimFeet = Zombie(index).To.Position,
            }, weapon);
        }

        private readonly Dictionary<(int, uint, int), int> _pellets = new Dictionary<(int, uint, int), int>();

        /// <summary>A real shot through the hit validation, at what the client draws at <paramref name="view"/>.</summary>
        public void Fire(Vector3 eye, Vector3 direction, ViewTime view, in WeaponSettings gun, bool aiming = false)
        {
            AimMath.YawPitch(direction, out var yaw, out var pitch);
            Validation.RecordShooterInput(Shooter, new ShooterSnapshot
            {
                InputTick = Tick, ServerTick = Tick, Feet = eye - Vector3.up * HitboxLayout.Active.EyeHeight(Posture.Stand),
                Yaw = yaw, Pitch = pitch, Fire = true, Weapon = gun, Kind = gun.ShotKind, Pellets = (byte)gun.PelletCount, Aiming = aiming,
            });
            var status = Validation.SubmitFire(new FireSubmission
            {
                ShooterId = Shooter, ShooterClientId = Client, ArrivalTick = Tick, SenderTick = Tick, RoundTripTicks = 8d,
                Targets = new Filter { Server = Server },
                Request = new FireRequest { Direction = direction, InputTick = Tick, Tick = view.Tick, Alpha = view.Alpha },
            }, out var result);
            Assert.That(status, Is.EqualTo(FireSubmitStatus.Validated));
            Assert.That(result.Verdict, Is.EqualTo(FireVerdict.Evaluated));
        }

        private sealed class Filter : IHitTargetFilter
        {
            public ZombieServer Server;
            public bool CanHit(int entityId, ViewTime view) => CrowdIds.IsCrowd(entityId) && Server.CanHit(Client, entityId, view);
        }

        public void Dispose() => UnityEngine.Object.DestroyImmediate(Definition);
    }
}
