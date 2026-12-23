using System;
using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.DevTools
{
    /// <summary>The weapon in the hands when a shot left it.</summary>
    public struct RangeShooter
    {
        public int WeaponIndex;
        public WeaponSettings Settings;
        public FireMode Mode;
        public bool Aiming;

        /// <summary>How many shots of the spray came before this one (<see cref="RecoilModel.Offset"/>).</summary>
        public int SprayIndex;
    }

    /// <summary>One target from its first hit to its death.</summary>
    public struct RangeKill
    {
        public int Target;

        /// <summary>Of the shot that killed.</summary>
        public int DistanceCm;

        /// <summary>Shots that hit; the pellets of one shot are one.</summary>
        public int Shots;

        /// <summary>From the first shot that hit to the one that killed.</summary>
        public int Ms;

        public int HealthCentiHp;
        public int ArmorPermille;
        public int Pellets;
        public int PelletHits;
        public WeaponSettings Settings;
        public FireMode Mode;

        /// <summary>Of the pellets of the shots that hit, permille; 1000 for a bullet.</summary>
        public int PelletPermille => Pellets > 0 ? (int)((PelletHits * 1000L + Pellets / 2) / Pellets) : 1000;

        /// <summary>What <see cref="TtkModel"/> says for the same weapon, distance and armour with every shot in the body.</summary>
        public void Model(int pelletPermille, out int shots, out int ms)
        {
            shots = TtkModel.ShotsToKill(Settings, HealthCentiHp, HitboxRegion.Torso, DistanceCm, pelletPermille, ArmorPermille);
            ms = TtkModel.TtkMs(Settings, Mode, HealthCentiHp, HitboxRegion.Torso, DistanceCm, pelletPermille, ArmorPermille);
        }
    }

    /// <summary>Where one shot of a spray went, degrees from its first shot: x to the right, y up.</summary>
    public struct RangeTracePoint
    {
        public Vector2 Shot;

        /// <summary>Where the weapon's recoil alone would have put it (<see cref="RecoilModel"/>).</summary>
        public Vector2 Pattern;
    }

    /// <summary>
    /// What the firing range counts (ADR 037). It is told what the server did with each shot and works nothing out by itself:
    /// damage is the health a target really lost. Everything starts over when another weapon fires, because the numbers of
    /// two weapons in one sum say nothing.
    /// </summary>
    public sealed class FiringRangeLog
    {
        /// <summary>A longer pause between two shots is no shooting: it does not count in the damage per second.</summary>
        public const int PauseMs = 2000;

        private sealed class Round
        {
            public uint FirstInput;
            public uint LastInput;
            public int Shots;
            public int PelletHits;
        }

        private readonly Dictionary<int, Round> _rounds = new Dictionary<int, Round>();
        private readonly List<RangeTracePoint> _trace = new List<RangeTracePoint>();
        private readonly int[] _regions = new int[5];
        private Vector2 _firstShot;
        private Vector2 _firstOffset;
        private int _lastSpray;
        private bool _hasShot;
        private bool _hasHit;
        private uint _lastShotInput;
        private uint _lastHitInput;
        private long _shootingMs;

        /// <summary>Goes up with every change, so the panel knows when to write its texts again.</summary>
        public int Version { get; private set; }

        /// <summary>The weapon the numbers belong to, -1 = none yet.</summary>
        public int WeaponIndex { get; private set; } = -1;

        public WeaponSettings Settings { get; private set; }
        public FireMode Mode { get; private set; }
        public int Shots { get; private set; }

        /// <summary>Shots with at least one hit.</summary>
        public int ShotsThatHit { get; private set; }

        /// <summary>Pellets of all shots, and those that hit; 0 for a weapon that fires bullets.</summary>
        public int Pellets { get; private set; }

        public int PelletHits { get; private set; }

        /// <summary>The health the targets lost, centi-HP.</summary>
        public long DamageCentiHp { get; private set; }

        public int Kills { get; private set; }
        public RangeKill LastKill { get; private set; }

        /// <summary>The newest hit: which target, and how far away.</summary>
        public int LastTarget { get; private set; } = -1;

        public int LastDistanceCm { get; private set; }

        /// <summary>The newest spray.</summary>
        public IReadOnlyList<RangeTracePoint> Trace => _trace;

        /// <summary>Hits on a part of the body; each pellet is one.</summary>
        public int HitsOn(HitboxRegion region) => _regions[(int)region];

        /// <summary>Damage per second while shooting, centi-HP; the last shot counts with the weapon's own pace.</summary>
        public int DamagePerSecondCentiHp
        {
            get
            {
                if (Shots == 0)
                {
                    return 0;
                }

                var ms = _shootingMs + ShotMs(Settings, Mode);
                return (int)(DamageCentiHp * 1000L / Math.Max(1L, ms));
            }
        }

        /// <summary>The weapon's own pace from one shot to the next, as <see cref="TtkModel"/> times it.</summary>
        public static int ShotMs(in WeaponSettings settings, FireMode mode)
        {
            var shots = settings.IsMelee ? 10 : Math.Min(10, settings.MagazineSize);
            var ticks = shots > 1 ? TtkModel.TicksForShots(settings, mode, shots) : 0;
            return ticks > 0 ? CombatUnits.TicksToMs(ticks) / (shots - 1) : 1000;
        }

        /// <summary>
        /// Damage per second with every shot in the body at one distance, centi-HP. Counted like the measured one: a shot
        /// takes no more than the health that is left, so two shots of 85 at 100 health are 100.
        /// </summary>
        public static int ModelPerSecondCentiHp(in WeaponSettings settings, FireMode mode, int distanceCm, int pelletPermille, int armorPermille,
            int healthCentiHp)
        {
            var shot = (long)TtkModel.ShotCentiHp(settings, HitboxRegion.Torso, distanceCm, pelletPermille, armorPermille);
            if (shot <= 0)
            {
                return 0;
            }

            var shots = (healthCentiHp + shot - 1) / shot;
            return (int)(healthCentiHp * 1000L / (shots * Math.Max(1, ShotMs(settings, mode))));
        }

        /// <summary>The numbers start over; the weapon stays the same until another one fires.</summary>
        public void Clear()
        {
            _rounds.Clear();
            _trace.Clear();
            Array.Clear(_regions, 0, _regions.Length);
            _hasShot = _hasHit = false;
            _shootingMs = 0;
            LastTarget = -1;
            Shots = ShotsThatHit = Pellets = PelletHits = Kills = LastDistanceCm = 0;
            DamageCentiHp = 0;
            LastKill = default;
            Version++;
        }

        /// <summary>True when the numbers started over because this is another weapon.</summary>
        public bool Use(in RangeShooter shooter)
        {
            var other = WeaponIndex >= 0 && shooter.WeaponIndex != WeaponIndex;
            if (other)
            {
                Clear();
            }

            WeaponIndex = shooter.WeaponIndex;
            Settings = shooter.Settings;
            Mode = shooter.Mode;
            return other;
        }

        /// <summary>The server evaluated a shot; its hits come through <see cref="Hit"/>, before or after this.</summary>
        public void Shot(uint inputTick, Vector3 direction, in RangeShooter shooter)
        {
            Use(shooter);
            if (_hasShot && inputTick > _lastShotInput)
            {
                var own = ShotMs(Settings, Mode);
                var gap = CombatUnits.TicksToMs((int)Math.Min(inputTick - _lastShotInput, 100000u));
                _shootingMs += gap <= Math.Max(PauseMs, own + own / 2) ? gap : own;
            }

            _hasShot = true;
            _lastShotInput = inputTick;
            Shots++;
            if (Settings.PelletCount > 1)
            {
                Pellets += Settings.PelletCount;
            }

            if (!Settings.IsMelee)
            {
                Follow(direction, shooter);
            }

            Version++;
        }

        private void Follow(Vector3 direction, in RangeShooter shooter)
        {
            AimMath.YawPitch(direction, out var yaw, out var pitch);
            var shot = new Vector2(yaw, -pitch);
            RecoilModel.Offset(shooter.Settings, shooter.SprayIndex, shooter.Aiming, out var up, out var right);
            var offset = new Vector2(right, up) / 1000f;

            // The index only grows inside a spray. After a pause it has gone down, all the way or a part of it.
            if (_trace.Count == 0 || shooter.SprayIndex <= _lastSpray)
            {
                _trace.Clear();
                _firstShot = shot;
                _firstOffset = offset;
            }

            _lastSpray = shooter.SprayIndex;
            _trace.Add(new RangeTracePoint
            {
                Shot = new Vector2(Mathf.DeltaAngle(_firstShot.x, shot.x), shot.y - _firstShot.y),
                Pattern = offset - _firstOffset,
            });
        }

        /// <summary>One bullet or pellet met a target. What it did comes with <see cref="Settle"/>.</summary>
        public void Hit(in ShotHit hit)
        {
            if ((int)hit.Region < _regions.Length)
            {
                _regions[(int)hit.Region]++;
            }

            if (!_hasHit || hit.InputTick > _lastHitInput)
            {
                ShotsThatHit++;
                _hasHit = true;
                _lastHitInput = hit.InputTick;
            }

            PelletHits += Settings.PelletCount > 1 ? 1 : 0;
            LastTarget = hit.VictimId;
            LastDistanceCm = hit.DistanceCm;
            Version++;
        }

        /// <summary>
        /// The hits of one server tick on one target were applied: it lost <paramref name="lostCentiHp"/>.
        /// </summary>
        /// <param name="hits">In the order in which they count.</param>
        /// <param name="healthCentiHp">Full health.</param>
        public void Settle(int target, IReadOnlyList<ShotHit> hits, int lostCentiHp, bool killed, int healthCentiHp, int armorPermille)
        {
            if (hits.Count == 0)
            {
                return;
            }

            DamageCentiHp += lostCentiHp;
            if (!_rounds.TryGetValue(target, out var round))
            {
                _rounds.Add(target, round = new Round { FirstInput = hits[0].InputTick });
            }

            // Two shots in one tick happen when the server catches up: the later one may have hit a body that was dead.
            var left = killed ? lostCentiHp : int.MaxValue;
            var last = hits[0];
            for (var i = 0; i < hits.Count; i++)
            {
                var hit = hits[i];
                if (left <= 0 && hit.InputTick != last.InputTick)
                {
                    break;
                }

                if (round.Shots == 0 || hit.InputTick != round.LastInput)
                {
                    round.Shots++;
                    round.LastInput = hit.InputTick;
                }

                round.PelletHits++;
                last = hit;
                left -= killed ? DamageModel.HitCentiHp(Settings, hit.Region, hit.DistanceCm, hit.Region == HitboxRegion.Torso ? armorPermille : 0) : 0;
            }

            if (killed)
            {
                _rounds.Remove(target);
                Kills++;
                LastKill = new RangeKill
                {
                    Target = target, DistanceCm = last.DistanceCm, Shots = round.Shots,
                    Ms = CombatUnits.TicksToMs((int)(round.LastInput - round.FirstInput)),
                    HealthCentiHp = healthCentiHp, ArmorPermille = armorPermille, Settings = Settings, Mode = Mode,
                    Pellets = Settings.PelletCount > 1 ? round.Shots * Settings.PelletCount : 0, PelletHits = round.PelletHits,
                };
            }

            Version++;
        }

        /// <summary>A target stands there whole again: what hit it before belongs to no kill.</summary>
        public void Forget(int target)
        {
            if (_rounds.Remove(target))
            {
                Version++;
            }
        }
    }
}
