using System;
using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Weapons
{
    /// <summary>
    /// What a weapon does, from the same models the server runs (<see cref="DamageModel"/>, <see cref="TtkModel"/>), for the
    /// numbers and charts of the Weapon Creator and the admin's page. Made for one answer, never kept. A shotgun's pellets count with the share that usually hits at a distance.
    /// </summary>
    public sealed class WeaponNumbers
    {
        /// <summary>"Cannot happen": more hits than a magazine holds, or beyond the longest range.</summary>
        public const int Never = -1;

        private readonly WeaponSettings _settings;
        private readonly CombatRulesSettings _rules;
        private readonly HitTarget _target;

        /// <summary>The time for a number of shots is simulated; the charts ask for the same few again and again.</summary>
        private readonly Dictionary<int, int> _timeOfShots = new Dictionary<int, int>();

        private readonly Dictionary<int, int> _hitting = new Dictionary<int, int>();

        /// <summary>Against the body of a healthy player without a vest.</summary>
        public WeaponNumbers(WeaponCatalog catalog, WeaponDefinition weapon)
            : this(catalog, weapon, HitTarget.Body)
        {
        }

        public WeaponNumbers(WeaponCatalog catalog, WeaponDefinition weapon, HitTarget target)
        {
            _target = target;
            _rules = catalog.BakeRules();
            _settings = catalog.Bake(weapon);
            ReloadMs = weapon.IsMelee ? 0 : WeaponEdits.FullReloadMs(weapon);
        }

        /// <summary>The distance the summary is about: 10 m, or the reach of a melee weapon.</summary>
        public int TypicalDistanceCm => _settings.IsMelee ? Mathf.Min(100, _settings.ReachCm) : WeaponDefinition.TtkFloorDistanceCm;

        /// <summary>How far a hit is possible. A bullet that flies is gone after its longest flight, 1 s at most on the server.</summary>
        private int MostCm
        {
            get
            {
                const int second = CombatUnits.TickRate;
                var ticks = _settings.MaxFlightTicks > 0 ? Math.Min(_settings.MaxFlightTicks, second) : second;
                return _settings.Projectile
                    ? (int)Math.Min(_settings.MaxRangeCm, (long)_settings.MuzzleVelocityCmPerS * ticks / second)
                    : _settings.MaxRangeCm;
            }
        }

        public int MagazineSize => _settings.MagazineSize;

        public int ReloadMs { get; }

        public float ShotsPerSecond
        {
            get
            {
                var mode = _settings.DefaultFireMode;
                if (!_settings.IsMelee && mode != FireMode.Burst)
                {
                    return _settings.RateFor(mode) / 60f;
                }

                // Bursts with their pauses and whole swings: measured, from the start of one to the start of a later one.
                var shots = _settings.IsMelee ? 11
                    : Math.Max(Math.Min(2, _settings.MagazineSize), 1 + (_settings.MagazineSize - 1) / _settings.BurstCount * _settings.BurstCount);
                var ticks = TtkModel.TicksForShots(_settings, mode, shots);
                return ticks > 0 ? (shots - 1) * (float)CombatUnits.TickRate / ticks : 0f;
            }
        }

        /// <summary>Health points one shot takes, all pellets that usually hit together. NaN = too far.</summary>
        public float Damage(int distanceCm)
        {
            if (distanceCm > MostCm)
            {
                return float.NaN;
            }

            var damage = TtkModel.ShotCentiHp(_settings, _target.Region, distanceCm, Hitting(distanceCm), _target.ArmorPermille);
            // A hit on the head that always kills has a number without a meaning; all health is what it takes.
            var kills = _target.Region == HitboxRegion.Head && _settings.HeadshotsKill && damage > 0;
            return (kills ? _rules.MaxHealthCentiHp : damage) / 100f;
        }

        /// <summary>Hits to kill a healthy player, or <see cref="Never"/>.</summary>
        public int ShotsToKill(int distanceCm)
        {
            if (distanceCm > MostCm)
            {
                return Never;
            }

            var shots = TtkModel.ShotsToKill(_settings, _rules.MaxHealthCentiHp, _target.Region, distanceCm, Hitting(distanceCm), _target.ArmorPermille);
            return shots == int.MaxValue ? Never : shots;
        }

        /// <summary>From the first shot to the one that kills, or <see cref="Never"/> when one magazine is not enough.</summary>
        public int TimeToKillMs(int distanceCm)
        {
            var shots = ShotsToKill(distanceCm);
            if (shots == Never || shots > (_settings.IsMelee ? WeaponDefinition.MaxMagazine : _settings.MagazineSize))
            {
                return Never;
            }

            if (!_timeOfShots.TryGetValue(shots, out var ms))
            {
                ms = TtkModel.MinTtkMs(_settings, _rules.MaxHealthCentiHp, _target.Region, distanceCm, Hitting(distanceCm), _target.ArmorPermille);
                _timeOfShots.Add(shots, ms);
            }

            return ms;
        }

        /// <summary>How far the charts go: past the last change of the damage and the good range, but not beyond the longest range.</summary>
        public static int ChartRangeCm(WeaponDefinition weapon)
        {
            var last = weapon.EffectiveRangeCm;
            foreach (var key in weapon.Falloff ?? Array.Empty<FalloffKey>())
            {
                last = Math.Max(last, key.DistanceCm);
            }

            return Math.Max(500, (int)Math.Min(weapon.MaxRangeCm, last * 1.2));
        }

        /// <summary>The points of the recoil a player sees, in degrees: x to the right, y up. The first shot is at 0.</summary>
        public Vector2[] Recoil(int shots, bool aiming)
        {
            var points = new Vector2[Mathf.Max(1, shots)];
            for (var i = 0; i < points.Length; i++)
            {
                RecoilModel.Offset(_settings, i, aiming, out var pitch, out var yaw);
                points[i] = new Vector2(yaw, pitch) / 1000f;
            }

            return points;
        }

        private int Hitting(int distanceCm)
        {
            if (!_hitting.TryGetValue(distanceCm, out var permille))
            {
                permille = PelletModel.HitPermille(_settings, distanceCm);
                _hitting.Add(distanceCm, permille);
            }

            return permille;
        }
    }
}
