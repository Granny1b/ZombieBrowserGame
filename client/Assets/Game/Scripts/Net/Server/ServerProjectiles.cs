using System;
using System.Collections.Generic;
using System.Diagnostics;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Net.Server
{
    /// <summary>A validated projectile shot, as <see cref="HitValidationService"/> hands it to <see cref="ServerProjectiles"/>.</summary>
    public struct ProjectileLaunch
    {
        public int ShooterId;
        public int ShooterClientId;

        /// <summary>The shooter's input tick of the shot.</summary>
        public uint InputTick;

        /// <summary>The server tick in which that input ran: flight tick k belongs to server tick <c>ShotServerTick + k</c>.</summary>
        public uint ShotServerTick;

        /// <summary>The view time the shooter drew the others at: flight tick k is tested against the poses at view + k.</summary>
        public ViewTime View;

        /// <summary>The shooter's eye on the server, and the shot's direction after spread (normalised).</summary>
        public Vector3 Origin;

        public Vector3 Direction;

        public WeaponSettings Weapon;
        public int WeaponIndex;
        public int AmmoKey;

        /// <summary>Who the shot may hit (the shooter's filter, or the targets it had when its request arrived).</summary>
        public IHitTargetFilter Targets;
    }

    /// <summary>
    /// Server-only, lag-compensated projectiles (ADR 005 W7, W8), in the shooter's timeline as in Fusion's lag-compensated
    /// projectiles: flight tick k (k = 1, 2, ...) is one straight chord from the bullet's position at k - 1 to k
    /// (<see cref="ProjectileModel.PositionAtTick"/>: muzzle velocity along the aim, the zeroing rise and gravity along
    /// world up; the chord's error against the parabola is at most g dt² / 8 = 1.4 mm at 30 Hz), tested against the
    /// <see cref="HitboxHistory"/> at the shot's view time + k (a constant rewind age: the shot's own age, so the 48-tick
    /// ring always holds it) and against the static level as it is now. A launch catches up the chords whose server tick
    /// already passed (the request waited, or arrived after its input ran); then <see cref="Tick"/> runs one chord per
    /// server tick. A projectile ends at the first player (one hit), at the level, past the weapon's max range or after
    /// its max flight time (at most 1 s). Hits go to the result sink with the travelled path as the falloff distance.
    /// No per-tick allocation: flights live in a pre-sized list (<see cref="MaxInFlight"/>).
    /// </summary>
    public sealed class ServerProjectiles
    {
        /// <summary>At most this many projectiles fly at once (a sniper fires at most 45 RPM; never reached).</summary>
        public const int MaxInFlight = 256;

        /// <summary>The longest flight, ticks (1 s; <c>maxFlightMs</c> is validated to at most 1000 ms).</summary>
        public const int MaxFlightTicks = CombatUnits.TickRate;

        private struct Flight
        {
            public ProjectileLaunch Launch;
            public int NextK;
            public Vector3 Position; // after chord NextK - 1
            public float Travelled; // path length so far, metres
            public bool Ended;
        }

        private readonly HitboxHistory _history;
        private readonly ILevelRaycaster _level;
        private readonly Action<IHitTargetFilter> _release;
        private readonly List<Flight> _flights = new List<Flight>(32);

        public int Launched { get; private set; }
        public int Hits { get; private set; }
        public int LevelHits { get; private set; }
        public int Expired { get; private set; }

        /// <summary>Launches refused because <see cref="MaxInFlight"/> were flying (never expected).</summary>
        public int Dropped { get; private set; }

        /// <summary>Chords flown (one rewind and raycast each) and their cost, microseconds (total, largest).</summary>
        public int Chords { get; private set; }

        public double MicrosecondsTotal { get; private set; }
        public double MicrosecondsMax { get; private set; }

        public int InFlight => _flights.Count;

        /// <param name="release">Called with a flight's target filter when the flight ends (pooled filters go back).</param>
        public ServerProjectiles(HitboxHistory history, ILevelRaycaster level, Action<IHitTargetFilter> release)
        {
            _history = history ?? throw new ArgumentNullException(nameof(history));
            _level = level ?? throw new ArgumentNullException(nameof(level));
            _release = release;
        }

        /// <summary>
        /// Starts a flight while server tick <paramref name="nowTick"/> runs (before its post-tick): the chords of every
        /// earlier server tick since the shot are flown at once (catch-up); this tick's chord comes with <see cref="Tick"/>.
        /// </summary>
        public bool Launch(in ProjectileLaunch launch, uint nowTick, IShotResultSink sink)
        {
            if (_flights.Count >= MaxInFlight)
            {
                Dropped++;
                _release?.Invoke(launch.Targets);
                return false;
            }

            Launched++;
            var flight = new Flight { Launch = launch, NextK = 1, Position = launch.Origin };
            if (nowTick > 0u)
            {
                Advance(ref flight, nowTick - 1u, sink);
            }

            if (flight.Ended)
            {
                _release?.Invoke(launch.Targets);
                return true;
            }

            _flights.Add(flight);
            return true;
        }

        /// <summary>Server, once per tick (post-tick, before the damage flush): every flight flies its chord of this tick.</summary>
        public void Tick(uint serverTick, IShotResultSink sink)
        {
            for (var i = 0; i < _flights.Count;)
            {
                var flight = _flights[i];
                Advance(ref flight, serverTick, sink);
                if (flight.Ended)
                {
                    _flights.RemoveAt(i); // keeps launch order (hits reach the sink in a fixed order)
                    _release?.Invoke(flight.Launch.Targets);
                }
                else
                {
                    _flights[i] = flight;
                    i++;
                }
            }
        }

        /// <summary>Drops the flights of a despawned shooter.</summary>
        public void Forget(int shooterId)
        {
            for (var i = _flights.Count - 1; i >= 0; i--)
            {
                if (_flights[i].Launch.ShooterId == shooterId)
                {
                    _release?.Invoke(_flights[i].Launch.Targets);
                    _flights.RemoveAt(i);
                }
            }
        }

        public void Clear()
        {
            foreach (var flight in _flights)
            {
                _release?.Invoke(flight.Launch.Targets);
            }

            _flights.Clear();
            Launched = Hits = LevelHits = Expired = Dropped = Chords = 0;
            MicrosecondsTotal = MicrosecondsMax = 0d;
        }

        /// <summary>The bullet's position <paramref name="k"/> ticks after the shot (eye-relative model, world space).</summary>
        public static Vector3 PositionAt(in ProjectileLaunch launch, int k)
        {
            ProjectileModel.PositionAtTick(launch.Weapon, k, out var forwardUm, out var riseUm);
            const double umPerMetre = ProjectileModel.MicrometresPerCm * 100d;
            return launch.Origin + launch.Direction * (float)(forwardUm / umPerMetre) + Vector3.up * (float)(riseUm / umPerMetre);
        }

        /// <summary>The flight's last flight tick (the weapon's, capped at 1 s; 1 s when the weapon has none).</summary>
        public static int FlightTicks(in WeaponSettings weapon) =>
            weapon.MaxFlightTicks > 0 && weapon.MaxFlightTicks < MaxFlightTicks ? weapon.MaxFlightTicks : MaxFlightTicks;

        private void Advance(ref Flight flight, uint upToServerTick, IShotResultSink sink)
        {
            ref readonly var launch = ref flight.Launch;
            var lastK = FlightTicks(launch.Weapon);
            var maxRange = launch.Weapon.MaxRangeCm > 0 ? launch.Weapon.MaxRangeCm / 100f : float.PositiveInfinity;
            while (!flight.Ended && (long)launch.ShotServerTick + flight.NextK <= upToServerTick)
            {
                var k = flight.NextK;
                if (k > lastK || launch.Weapon.MuzzleVelocityCmPerS <= 0 || flight.Travelled >= maxRange)
                {
                    Expired++;
                    flight.Ended = true;
                    return;
                }

                var from = flight.Position;
                var to = PositionAt(launch, k);
                var chord = to - from;
                var length = chord.magnitude;
                flight.NextK = k + 1;
                if (length < 1e-6f)
                {
                    continue;
                }

                var direction = chord / length;
                if (flight.Travelled + length > maxRange)
                {
                    length = maxRange - flight.Travelled; // the last chord stops at the max range
                }

                var start = Stopwatch.GetTimestamp();
                var levelHit = _level.Raycast(from, direction, length, out var levelDistance) && levelDistance <= length;
                var reach = levelHit ? levelDistance : length;
                HitboxHit hit;
                Vector3 victimFeet = default;
                var view = new ViewTime(launch.View.Tick + (uint)k, launch.View.Alpha);
                using (_history.Rewind(view))
                {
                    if (_history.Raycast(from, direction, reach, launch.ShooterId, out hit, launch.Targets) &&
                        _history.TryGetActivePose(hit.EntityId, out var pose))
                    {
                        victimFeet = pose.Feet;
                    }
                }

                var microseconds = (Stopwatch.GetTimestamp() - start) * 1_000_000d / Stopwatch.Frequency;
                ShotPasses.Raise(new ShotPass
                {
                    Origin = from, Direction = direction, Distance = hit.IsHit ? hit.Distance : reach, ShooterId = launch.ShooterId,
                    ShooterClientId = launch.ShooterClientId, Kind = ShotKind.Projectile, Tick = upToServerTick,
                }); // ADR 024 W4
                Chords++;
                MicrosecondsTotal += microseconds;
                MicrosecondsMax = Math.Max(MicrosecondsMax, microseconds);
                ShotTimes.Chord.Add(microseconds);

                if (hit.IsHit)
                {
                    Hits++;
                    flight.Ended = true;
                    sink?.OnHit(new ShotHit
                    {
                        AttackerId = launch.ShooterId,
                        AttackerClientId = launch.ShooterClientId,
                        VictimId = hit.EntityId,
                        Region = hit.Region,
                        Part = hit.Part,
                        DistanceCm = Mathf.RoundToInt((flight.Travelled + hit.Distance) * 100f),
                        Kind = ShotKind.Projectile,
                        InputTick = launch.InputTick,
                        ShotServerTick = launch.ShotServerTick,
                        WeaponIndex = launch.WeaponIndex,
                        AmmoKey = launch.AmmoKey,
                        Origin = launch.Origin,
                        VictimFeet = victimFeet,
                    }, launch.Weapon);
                    return;
                }

                if (levelHit)
                {
                    LevelHits++;
                    flight.Ended = true;
                    return;
                }

                flight.Travelled += length;
                flight.Position = to;
            }
        }
    }
}
