using System;
using System.Collections.Generic;
using System.Diagnostics;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Net.Server
{
    /// <summary>A validated melee swing start, as <see cref="HitValidationService"/> hands it to <see cref="ServerMelee"/>.</summary>
    public struct SwingStart
    {
        public int ShooterId;
        public int ShooterClientId;

        /// <summary>The input tick whose weapon step started the swing (the request's input tick).</summary>
        public uint InputTick;

        /// <summary>The view time the shooter drew the others at when it started the swing.</summary>
        public ViewTime View;

        public int WeaponIndex;
        public int AmmoKey;
        public IHitTargetFilter Targets;
    }

    /// <summary>
    /// Server-only melee sweeps (ADR 005 W7, W19). The swing's windup, active and recovery ticks are the server's own
    /// weapon step (<see cref="ShooterSnapshot.SwingActive"/>); the request of kind melee names the swing's start input
    /// and the view time the shooter drew the others at. On every active input (k inputs after the start) the server
    /// sweeps the weapon's reach from that input's eye along its look against the capsules inflated by the weapon's sweep
    /// radius (<see cref="HitboxHistory.Sweep"/>, distance 0 for a target in front of the look the segment starts in, the
    /// region its axis passes nearest), rewound to view + k, and stops at the level; a player whose reached body point the
    /// level hides from the eye is not hit (no hits through thin walls). The first player reached ends the swing: one
    /// target per swing. Active inputs that ran before
    /// the request was validated are swept at once (catch-up, from the shooter's recorded inputs); later ones as they
    /// run. An active input the server simulated after the shooter died never hits.
    /// </summary>
    public sealed class ServerMelee
    {
        /// <summary>A swing is forgotten this many inputs after its start (a phase is at most 255 ticks).</summary>
        public const int MaxSwingInputs = 3 * CombatUnits.MaxPhaseTicks;

        private struct Swing
        {
            public SwingStart Start;
            public uint LastSweptInputTick;
            public bool SawActive;
        }

        private readonly HitboxHistory _history;
        private readonly ILevelRaycaster _level;
        private readonly Action<IHitTargetFilter> _release;
        private readonly List<Swing> _swings = new List<Swing>(16);

        public int Swings { get; private set; }
        public int Sweeps { get; private set; }
        public int Hits { get; private set; }

        /// <summary>The cost of the sweeps (level raycast, rewind, sweep, restore), microseconds: total and largest.</summary>
        public double MicrosecondsTotal { get; private set; }

        public double MicrosecondsMax { get; private set; }

        public int Active => _swings.Count;

        public ServerMelee(HitboxHistory history, ILevelRaycaster level, Action<IHitTargetFilter> release)
        {
            _history = history ?? throw new ArgumentNullException(nameof(history));
            _level = level ?? throw new ArgumentNullException(nameof(level));
            _release = release;
        }

        /// <summary>
        /// Registers a swing whose start input was simulated (validated request) and sweeps the active inputs already
        /// recorded after it. A swing of the same shooter still running is replaced.
        /// </summary>
        public void Start(in SwingStart start, ShooterInputs inputs, IShotResultSink sink)
        {
            Forget(start.ShooterId);
            Swings++;
            var swing = new Swing { Start = start, LastSweptInputTick = start.InputTick };
            var ended = false;
            for (var i = 0; i < inputs.Count && !ended; i++)
            {
                ref readonly var snapshot = ref inputs.OldestFirst(i);
                if (snapshot.InputTick > start.InputTick)
                {
                    ended = Step(ref swing, snapshot, inputs, sink);
                }
            }

            if (ended)
            {
                _release?.Invoke(start.Targets);
            }
            else
            {
                _swings.Add(swing);
            }
        }

        /// <summary>Server: an input of <paramref name="shooterId"/> ran; sweeps it if it is an active tick of its swing.</summary>
        public void OnInput(int shooterId, in ShooterSnapshot snapshot, ShooterInputs inputs, IShotResultSink sink)
        {
            for (var i = 0; i < _swings.Count; i++)
            {
                if (_swings[i].Start.ShooterId != shooterId)
                {
                    continue;
                }

                var swing = _swings[i];
                if (Step(ref swing, snapshot, inputs, sink))
                {
                    _swings.RemoveAt(i);
                    _release?.Invoke(swing.Start.Targets);
                }
                else
                {
                    _swings[i] = swing;
                }

                return;
            }
        }

        public void Forget(int shooterId)
        {
            for (var i = _swings.Count - 1; i >= 0; i--)
            {
                if (_swings[i].Start.ShooterId == shooterId)
                {
                    _release?.Invoke(_swings[i].Start.Targets);
                    _swings.RemoveAt(i);
                }
            }
        }

        public void Clear()
        {
            foreach (var swing in _swings)
            {
                _release?.Invoke(swing.Start.Targets);
            }

            _swings.Clear();
            Swings = Sweeps = Hits = 0;
            MicrosecondsTotal = MicrosecondsMax = 0d;
        }

        /// <summary>One recorded input after the start. True when the swing is over (hit, ended, dead, too old).</summary>
        private bool Step(ref Swing swing, in ShooterSnapshot snapshot, ShooterInputs inputs, IShotResultSink sink)
        {
            if (snapshot.InputTick <= swing.LastSweptInputTick)
            {
                return false; // already swept (catch-up), or older
            }

            swing.LastSweptInputTick = snapshot.InputTick;
            var k = snapshot.InputTick - swing.Start.InputTick;
            if (!snapshot.SwingActive)
            {
                // Windup before the active ticks; once they were seen, the next other input ends the swing.
                return swing.SawActive || k > MaxSwingInputs;
            }

            swing.SawActive = true;
            if (inputs != null && inputs.RanAfterDeath(snapshot.ServerTick))
            {
                return true; // a dead player's swing hits nobody
            }

            Sweeps++;
            var start = Stopwatch.GetTimestamp();
            var weapon = snapshot.Weapon;
            var reach = Mathf.Max(0f, weapon.ReachCm / 100f);
            var radius = Mathf.Max(0f, weapon.SweepRadiusCm / 100f);
            var origin = snapshot.Eye;
            var look = snapshot.Look;
            if (_level.Raycast(origin, look, reach, out var levelDistance) && levelDistance < reach)
            {
                reach = levelDistance; // the swing stops at a wall
            }

            HitboxHit hit;
            Vector3 victimFeet = default;
            var view = new ViewTime(swing.Start.View.Tick + k, swing.Start.View.Alpha);
            using (_history.Rewind(view))
            {
                if (_history.Sweep(origin, look, reach, radius, swing.Start.ShooterId, out hit, swing.Start.Targets,
                        _level) &&
                    _history.TryGetActivePose(hit.EntityId, out var pose))
                {
                    victimFeet = pose.Feet;
                }
            }

            var microseconds = (Stopwatch.GetTimestamp() - start) * 1_000_000d / Stopwatch.Frequency;
            MicrosecondsTotal += microseconds;
            MicrosecondsMax = Math.Max(MicrosecondsMax, microseconds);
            ShotPasses.Raise(new ShotPass
            {
                Origin = origin, Direction = look, Distance = hit.IsHit ? hit.Distance : reach, Radius = radius,
                ShooterId = swing.Start.ShooterId, ShooterClientId = swing.Start.ShooterClientId, Kind = ShotKind.Melee,
                Tick = snapshot.ServerTick,
            }); // ADR 024 W4: the same reach and radius as the hit test
            if (!hit.IsHit)
            {
                return false;
            }

            Hits++;
            sink?.OnHit(new ShotHit
            {
                AttackerId = swing.Start.ShooterId,
                AttackerClientId = swing.Start.ShooterClientId,
                VictimId = hit.EntityId,
                Region = hit.Region,
                Part = hit.Part,
                DistanceCm = Mathf.RoundToInt(hit.Distance * 100f),
                Kind = ShotKind.Melee,
                InputTick = swing.Start.InputTick,
                ShotServerTick = snapshot.ServerTick,
                WeaponIndex = swing.Start.WeaponIndex,
                AmmoKey = swing.Start.AmmoKey,
                Origin = origin,
                VictimFeet = victimFeet,
            }, weapon);
            return true; // one target per swing
        }
    }
}
