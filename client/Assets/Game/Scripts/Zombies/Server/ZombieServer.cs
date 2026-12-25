using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

[assembly: InternalsVisibleTo("Game.Tests.Zombies")]
[assembly: InternalsVisibleTo("Game.Zombies.Editor")]

namespace Game.Zombies.Server
{
    /// <summary>The crowd on the server (<see cref="IZombieServer"/>, ADR 006). A plain object: no GameObjects, no colliders.</summary>
    public sealed class ZombieServer : IZombieServer
    {
        /// <summary>Longer than any shot can still be rewound (the hitbox history keeps 48 ticks).</summary>
        internal const uint ReuseAfterTicks = 50;

        /// <summary>
        /// Nearer than this to a player or a client's place it stays awake or wakes up, metres: more than the farthest a client is
        /// sent (<see cref="ZombieInterest"/>: 84 m along each axis) and what a player runs in <see cref="WakeEveryTicks"/>.
        /// </summary>
        internal const float WakeMetres = 130f;
        private const uint WakeEveryTicks = 30;
        private const uint AwakeTicks = 150;

        private readonly ZombieTimings _timings = new ZombieTimings();
        private readonly ZombieBrain _brain;
        private readonly IZombieLevel _level;
        private readonly ZombieDamage _damage = new ZombieDamage();
        private readonly ZombieInterest _interest = new ZombieInterest();
        private readonly List<ZombieEvent> _events = new List<ZombieEvent>(64);
        private readonly List<ZombieShotResult> _results = new List<ZombieShotResult>(16);
        private ZombieDefinition[] _definitions = Array.Empty<ZombieDefinition>();
        private ZombieInstance[] _zombies = Array.Empty<ZombieInstance>();
        private int _used; // indexes below this were used at least once

        // The ones that take part in this tick, corpses too, in ascending order; and where they are.
        private int[] _awake = Array.Empty<int>();
        private int _awakeCount;
        private readonly ZombieGrid _grid = new ZombieGrid();
        private uint _random = 1u;
        private ZombieServerStats _stats;

        private readonly List<Noise> _noises = new List<Noise>(16);
        private readonly bool _findsPaths;
        private bool _hasLevelPaths;

        /// <summary>Of the process and not of this crowd: a handle from before the server started again must not fit a new zombie.</summary>
        private static uint _lives;

        /// <summary>A shot or something else loud of this tick, as a zombie hears it.</summary>
        private struct Noise
        {
            public int EntityId;
            public Vector3 Place;

            /// <summary>As a weapon has it: a zombie hears its <see cref="ZombieSettings.HearingPermille"/> of it.</summary>
            public float RadiusM;
        }

        public ZombieServer() : this(new PhysicsZombieLevel()) => _findsPaths = true;

        public ZombieServer(IZombieLevel level)
        {
            _level = level;
            _brain = new ZombieBrain(level, _timings, _grid);
        }

        public ZombieServerStats Stats
        {
            get
            {
                var stats = _stats;
                for (var i = 0; i < _used; i++)
                {
                    if (_zombies[i].Alive)
                    {
                        stats.Alive++;
                        if (!_zombies[i].Asleep) stats.Awake++;
                    }
                    else if (_zombies[i].Active) stats.Corpses++;
                }

                return stats;
            }
        }

        public int Alive
        {
            get
            {
                var alive = 0;
                for (var i = 0; i < _used; i++)
                {
                    if (_zombies[i].Alive) alive++;
                }

                return alive;
            }
        }

        public ZombieTimings Timings => _timings;

        internal ZombieInstance[] Zombies => _zombies;

        internal List<ZombieEvent> Events => _events;

        public void Begin(ZombieDefinition[] definitions, int capacity, uint seed) =>
            Begin(definitions, capacity, seed, ZombieCrowdRules.Default);

        public void Begin(ZombieDefinition[] definitions, int capacity, uint seed, in ZombieCrowdRules rules)
        {
            _definitions = definitions ?? Array.Empty<ZombieDefinition>();
            capacity = Mathf.Clamp(capacity, 0, ushort.MaxValue);
            _zombies = new ZombieInstance[capacity];
            for (var i = 0; i < capacity; i++)
            {
                _zombies[i] = new ZombieInstance { Index = i };
            }

            _used = 0;
            _awake = new int[capacity];
            _awakeCount = 0;
            _grid.Begin(capacity);
            _brain.Begin(capacity);
            _random = seed == 0u ? 1u : seed;
            _stats = default;
            _events.Clear();
            _results.Clear();
            _damage.Clear();
            _interest.Begin(capacity, rules);
            _brain.FastRateM = rules.FastRateM;
            _brain.RareRateM = rules.RareRateM;
            _noises.Clear();
            _timings.Clear();
            if (_findsPaths)
            {
                var paths = NavMeshZombiePaths.ForLevel(MapInfo.Active);
                _brain.Paths = paths;
                _hasLevelPaths = paths != null;
            }
        }

        /// <summary>Tests and the spawn editor: paths of their own.</summary>
        internal IZombiePaths Paths { set => _brain.Paths = value; }

        public bool TrySpawn(int definition, Vector3 feet, float yaw, uint tick, out int index)
        {
            index = -1;
            if (definition < 0 || definition >= _definitions.Length || definition >= ZombieHitShapes.MaxDefinitions ||
                _definitions[definition] == null || !_level.Ground(feet + Vector3.up, 4f, out var ground))
            {
                return false;
            }

            for (var i = 0; i < _zombies.Length && index < 0; i++)
            {
                if (!_zombies[i].Active && (i >= _used || tick >= _zombies[i].ReusableAt))
                {
                    index = i;
                }
            }

            if (index < 0)
            {
                return false;
            }

            _used = Math.Max(_used, index + 1);
            _random = _random * 1664525u + 1013904223u;
            feet.y = ground;
            var settings = _definitions[definition].Settings;
            var z = _zombies[index];
            z.Active = true;
            z.DefinitionIndex = definition;
            z.Zone = -1;
            z.Guard = false;
            z.Lurks = false;
            z.Generation = ++_lives == 0u ? ++_lives : _lives;
            z.Settings = settings;
            z.Outfit = _definitions[definition].Outfit(_random >> 8);
            z.Loss = LimbLoss.None;
            for (var i = 0; i < ZombieAnatomy.Count; i++)
            {
                z.Health[i] = settings.PartHealthCentiHp((ZombiePart)i);
            }

            z.Helmet = settings.HelmetHits;
            z.State = ZombieState.Idle;
            z.Yaw = Mathf.Repeat(yaw, 360f);
            z.To = new ZombieKey { Tick = tick, Feet = PoseQuantization.ToGrid(feet), Yaw = ZombieKey.PackYaw(yaw) };
            z.From = z.To;
            z.Moved = false;
            z.Step = Vector3Int.zero;
            z.KeepsYaw = false;
            z.Home = feet;
            z.Random = _random ^ unchecked((uint)(index + 1) * 2654435761u);
            z.Target = -1;
            z.HitBy = -1;
            z.HoldFor = -1;
            z.HoldUntil = 0u;
            z.Hidden = 0;
            z.HasGoal = false;
            z.Heard = false;
            z.CornerCount = 0;
            z.NextPath = 0u;
            z.PathCut = false;
            z.StraightKnown = false;
            z.Asleep = false;
            z.AwakeUntil = tick + AwakeTicks; // time to step away from one that appeared at the same place
            z.Stuck = 0;
            z.PauseUntil = tick + (uint)(z.Next01() * CombatUnits.MsToTicks(settings.WanderPauseMaxMs));
            z.BusyUntil = z.NextAttack = z.AttackImpact = z.DeathTick = 0u;
            z.Attacking = false;
            z.AttackCount = (byte)(z.NextRandom() & 63u);
            _interest.OnSpawned(index);
            _stats.Spawned++;
            return true;
        }

        public bool CanStand(Vector3 feet) => ZombiePlaceCheck.HasRoom(feet) && (!_hasLevelPaths || ZombiePlaceCheck.OnPaths(feet));

        public bool TryStandNear(Vector3 wanted, out Vector3 feet) =>
            ZombiePlaceCheck.TryStandNear(wanted, _hasLevelPaths, out feet) && CanStand(feet);

        public bool TryWay(Vector3 from, Vector3 to, float longest, out Vector3 end)
        {
            end = to;
            return !_hasLevelPaths || ZombiePlaceCheck.TryWay(from, to, longest, out end);
        }

        public void SetHome(int index, Vector3 home)
        {
            var z = _zombies[index];
            z.Home = home;
            z.PauseUntil = 0u; // on its way at once
        }

        public void SetGuard(int index) => _zombies[index].Guard = true;

        public void SetLurking(int index) => _zombies[index].Lurks = true;

        public uint GenerationOf(int index) =>
            (uint)index < (uint)_used && _zombies[index].Alive ? _zombies[index].Generation : 0u;

        public void SetZone(int index, int zone) => _zombies[index].Zone = zone;

        public void CountZones(int[] alive)
        {
            Array.Clear(alive, 0, alive.Length);
            for (var i = 0; i < _used; i++)
            {
                var z = _zombies[i];
                if (z.Alive && (uint)z.Zone < (uint)alive.Length) alive[z.Zone]++;
            }
        }

        /// <summary>Every shot that was really fired is heard, whatever it hit.</summary>
        public void OnShotResolved(in FireSubmission submission, in FireResult result)
        {
            if (result.Verdict == FireVerdict.Evaluated && result.HasOrigin && result.NoiseRadiusCm > 0)
            {
                _noises.Add(new Noise
                {
                    EntityId = submission.ShooterId, Place = result.Origin, RadiusM = result.NoiseRadiusCm * 0.01f,
                });
            }
        }

        // Kept like a shot's: at the height of an eye, and with the radius of which a normal zombie hears just these metres.
        public void MakeNoise(int entityId, Vector3 place, float metres) => _noises.Add(new Noise
        {
            EntityId = entityId, Place = place + Vector3.up * 1.5f, RadiusM = metres * 1000f / ZombieSettings.NormalHearingPermille,
        });

        private void HearNoises(uint tick)
        {
            foreach (var noise in _noises)
            {
                for (var i = 0; i < _used; i++)
                {
                    var z = _zombies[i];
                    if (!z.Alive)
                    {
                        continue;
                    }

                    var radius = noise.RadiusM * z.Settings.HearingPermille * 0.001f;
                    if ((z.To.Position - noise.Place).sqrMagnitude <= radius * radius)
                    {
                        z.Asleep = false;
                        // The origin is the shooter's eye; zombies walk to feet.
                        ZombieBrain.Hear(z, noise.EntityId, noise.Place + Vector3.down * 1.5f, tick, false);
                    }
                }
            }

            _noises.Clear();
        }

        /// <summary>
        /// Running feet are heard: a sprinting player within a zombie's <see cref="ZombieSettings.SprintHeardCm"/> draws it to
        /// where they are, like a shot (through walls too). Of several only the nearest. Each tick while they sprint, so it
        /// follows them. A zombie still tracking that player (seen within its <see cref="ZombieSettings.TrackMs"/>) goes by its
        /// eyes and that memory as before: a sound would end the tracking at the place it was heard. Not for players the zombies
        /// ignore (safe zone, god mode).
        /// </summary>
        private void HearSprinting(ZombieInstance z, List<ZombiePrey> players, uint tick)
        {
            var reach = z.Settings.SprintHeardCm * 0.01f;
            if (reach <= 0f)
            {
                return;
            }

            var best = reach * reach;
            var found = -1;
            for (var p = 0; p < players.Count; p++)
            {
                if (!players[p].Sprinting || players[p].Ignored)
                {
                    continue;
                }

                var distance = (z.To.Position - players[p].Feet).sqrMagnitude;
                if (distance <= best)
                {
                    best = distance;
                    found = p;
                }
            }

            if (found < 0 || z.Target == players[found].EntityId &&
                tick - z.TargetSeen <= (uint)CombatUnits.MsToTicks(z.Settings.TrackMs))
            {
                return;
            }

            if (!z.Heard)
            {
                _stats.SprintHeard++;
            }

            ZombieBrain.Hear(z, players[found].EntityId, players[found].Feet, tick, false);
        }

        internal static void Wake(ZombieInstance z, uint tick)
        {
            z.Asleep = false;
            z.AwakeUntil = tick + AwakeTicks;
            // Not all that wake together walk off together.
            z.PauseUntil = tick + (uint)(z.Next01() * CombatUnits.MsToTicks(z.Settings.WanderPauseMaxMs));
        }

        private bool AnyoneNear(Vector3 at, List<ZombiePrey> players)
        {
            for (var p = 0; p < players.Count; p++)
            {
                var way = players[p].Feet - at;
                if (way.x * way.x + way.z * way.z <= WakeMetres * WakeMetres)
                {
                    return true;
                }
            }

            return _interest.AnyViewerNear(at, WakeMetres);
        }

        /// <summary>It has nothing to do, nobody has it and nobody is near, for a while.</summary>
        private bool MaySleep(ZombieInstance z, List<ZombiePrey> players, uint tick)
        {
            if (z.Target >= 0 || z.Heard || z.HasGoal || z.Attacking || tick < z.BusyUntil || tick < z.To.Tick || tick < z.AwakeUntil)
            {
                return false;
            }

            if (_interest.IsHeld(z.Index) || AnyoneNear(z.To.Position, players))
            {
                z.AwakeUntil = tick + AwakeTicks;
                return false;
            }

            return true;
        }

        /// <summary>Who takes part in this tick. A sleeping one looks up now and then whether somebody came near.</summary>
        private void Muster(List<ZombiePrey> players, uint tick)
        {
            _awakeCount = 0;
            _grid.Clear();
            for (var i = 0; i < _used; i++)
            {
                var z = _zombies[i];
                if (!z.Active)
                {
                    continue;
                }

                if (z.Asleep)
                {
                    if ((tick + (uint)i) % WakeEveryTicks != 0u || !AnyoneNear(z.To.Position, players))
                    {
                        continue;
                    }

                    Wake(z, tick);
                }

                _awake[_awakeCount++] = i;
                if (z.Alive) _grid.Add(i, z.To.Position);
            }
        }

        public void OnHit(in ShotHit hit, in WeaponSettings weapon)
        {
            var index = CrowdIds.ToIndex(hit.VictimId);
            var vest = (uint)index < (uint)_zombies.Length && _zombies[index].Active ? _zombies[index].Settings.BodyArmorPermille : 0;
            if ((uint)index < (uint)_zombies.Length)
            {
                _zombies[index].Asleep = false;
            }

            _damage.Add(hit, weapon, vest);
        }

        public void Step(uint tick, List<ZombiePrey> players, IHitValidationService history, IShotResultSink playerDamage)
        {
            var clock = ZombieTimings.Now;
            _timings.BeginTick(tick);
            _events.Clear();
            _results.Clear();
            _damage.Apply(_zombies, tick, _events, _results, ref _stats);
            clock = _timings.Add(ZombiePhase.Damage, clock);
            HearNoises(tick);
            Muster(players, tick);
            for (var n = 0; n < _awakeCount; n++)
            {
                if (_zombies[_awake[n]].Alive) HearSprinting(_zombies[_awake[n]], players, tick);
            }

            clock = _timings.Add(ZombiePhase.Senses, clock);
            _brain.BeginTick();
            for (var n = 0; n < _awakeCount; n++)
            {
                var i = _awake[(int)((n + tick * 7u) % (uint)_awakeCount)]; // another one first in each tick: the paths of a tick are few
                var z = _zombies[i];
                z.Moved = false;
                if (!z.Alive)
                {
                    if (tick - z.DeathTick >= (uint)CombatUnits.MsToTicks(z.Settings.CorpseMs))
                    {
                        z.Active = false;
                        z.ReusableAt = tick + ReuseAfterTicks;
                    }

                    continue;
                }

                if (z.Attacking && tick >= z.AttackImpact && _brain.Impact(z, tick, players, playerDamage))
                {
                    _stats.AttacksLanded++;
                }

                // A third of the crowd decides in each tick, so the work and the messages are even.
                if (tick % ZombieKey.NearTicks == (uint)(i % ZombieKey.NearTicks))
                {
                    if (MaySleep(z, players, tick))
                    {
                        z.Asleep = true;
                    }
                    else if (tick >= z.To.Tick)
                    {
                        _brain.Decide(z, tick, _zombies, players, _events, ref _stats);
                    }
                }
            }

            clock = _timings.Add(ZombiePhase.Decide, clock);
            // In the order of their ids: the rewind finds a body in two ticks by its place.
            for (var n = 0; history != null && n < _awakeCount; n++)
            {
                var i = _awake[n];
                var z = _zombies[i];
                if (z.Alive)
                {
                    history.RecordPose(new NetTick(tick), ZombieKey.Pose(i, z.DefinitionIndex, z.From, z.To, z.Loss, tick));
                }
            }

            _timings.Add(ZombiePhase.Record, clock);
        }

        public bool Compose(int clientId, Vector3 position, uint tick, ZombieMessage message, in ScopeSight sight = default) =>
            _interest.Compose(clientId, position, sight, tick, _zombies, _used, _awake, _awakeCount, _events, _results, message, ref _stats);

        public void ForgetClient(int clientId) => _interest.Forget(clientId);

        public bool TakeClientStats(int clientId, out ZombieClientStats stats) => _interest.TakeStats(clientId, out stats);

        public bool AnyNear(Vector3 place, float metres) => NearestTo(place) <= metres;

        public float NearestTo(Vector3 place)
        {
            var nearest = float.PositiveInfinity;
            for (var i = 0; i < _used; i++)
            {
                var z = _zombies[i];
                if (z.Alive) nearest = Mathf.Min(nearest, (z.To.Position - place).sqrMagnitude);
            }

            return Mathf.Sqrt(nearest);
        }

        public int RemoveNear(Vector3 place, float metres, uint tick)
        {
            var removed = 0;
            for (var i = 0; i < _used && metres > 0f; i++)
            {
                var z = _zombies[i];
                if (z.Alive && !z.Guard && (z.To.Position - place).sqrMagnitude <= metres * metres)
                {
                    // As a corpse goes: who has it hears that in the next tick, and shots under way find nobody.
                    z.Active = false;
                    z.ReusableAt = tick + ReuseAfterTicks;
                    removed++;
                }
            }

            return removed;
        }

        public bool CanHit(int clientId, int entityId, ViewTime view)
        {
            var index = CrowdIds.ToIndex(entityId);
            return (uint)index < (uint)_zombies.Length && _interest.Had(clientId, index, view) && !IsDeadAt(entityId, view);
        }

        /// <summary>The dead are drawn falling from their death tick on, and cannot be hit there.</summary>
        public bool IsDeadAt(int entityId, ViewTime view)
        {
            var index = CrowdIds.ToIndex(entityId);
            return (uint)index < (uint)_zombies.Length && _zombies[index].State == ZombieState.Dead &&
                   view.Tick + (view.Alpha > 0f ? 1u : 0u) >= _zombies[index].DeathTick;
        }
    }
}
