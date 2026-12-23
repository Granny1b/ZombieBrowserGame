using System;
using System.Collections.Generic;
using System.Text;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.DevTools
{
    /// <summary>What the targets wear: the share of a hit that it stops, permille.</summary>
    public readonly struct RangeArmor
    {
        public readonly string Name;
        public readonly int Body;
        public readonly int Head;

        public RangeArmor(string name, int body, int head)
        {
            Name = name;
            Body = body;
            Head = head;
        }

        public int On(HitboxRegion region) => region == HitboxRegion.Torso ? Body : region == HitboxRegion.Head ? Head : 0;
    }

    /// <summary>
    /// The standing targets of the firing range (ADR 037): a small crowd in the place of the zombies, so a shot at one goes
    /// through the game's own way from the trigger to the damage. They have a player's shape (<see cref="HitBodies.Player"/>)
    /// and are players to the damage service, with health, armour and a hit marker for the shooter. A dead one stands up
    /// again; one that is hit and then left alone is whole again, or the next time to kill would be too short.
    /// </summary>
    public sealed class FiringRangeTargets : ICrowdServer, ICrowdView, IShotResultSink, IArmorSource
    {
        public const uint DownTicks = 2 * CombatUnits.TickRate;
        public const uint HealTicks = 5 * CombatUnits.TickRate;
        private const int Nobody = -1; // no client plays a target

        private sealed class Target
        {
            public int Id;
            public HitboxPose Pose;
            public int Health;
            public int FullHealth;
            public bool Alive;

            /// <summary>The first tick with a pose since it stands.</summary>
            public uint Since;

            public uint DiedAt;
            public uint HitAt;

            /// <summary>Came in before the damage of this tick is applied, and those of the tick before, which are.</summary>
            public List<ShotHit> Arrived = new List<ShotHit>();
            public List<ShotHit> Applied = new List<ShotHit>();

            /// <summary>The same two for a shot from before the numbers started over: it hurts, but counts nowhere.</summary>
            public bool OldArrived;
            public bool OldApplied;
        }

        private readonly List<Target> _targets = new List<Target>();
        private readonly IHitValidationService _shots;
        private readonly IDamageService _damage;
        private readonly Func<RangeShooter?> _shooter;
        private IShotResultSink _sink;
        private IArmorSource _armor;
        private RangeArmor _worn;
        private bool _startOver;
        private bool _allWhole;

        /// <summary>The input ticks of the newest shot, and of the last one that belongs to the numbers before these.</summary>
        private uint _newestShot;
        private uint _oldShots;

        /// <param name="shooter">The weapon the player holds and its newest shot; null when there is none.</param>
        public FiringRangeTargets(IHitValidationService shots, IDamageService damage, FiringRangeLog log, IEnumerable<Vector3> feet,
            float yaw, Func<RangeShooter?> shooter)
        {
            _shots = shots;
            _damage = damage;
            _shooter = shooter;
            Log = log;
            foreach (var place in feet)
            {
                var id = CrowdIds.ToEntity(_targets.Count);
                _targets.Add(new Target { Id = id, Pose = new HitboxPose { EntityId = id, Feet = place, Yaw = yaw } });
            }
        }

        public FiringRangeLog Log { get; }
        public int Count => _targets.Count;

        /// <summary>For everything after this moment; the numbers start over.</summary>
        public RangeArmor Armor
        {
            get => _worn;
            set
            {
                _worn = value;
                StartOver();
            }
        }

        /// <summary>Whole targets and new numbers, from the next tick on.</summary>
        public void StartOver() => _startOver = true;

        public bool IsStanding(int index) => _targets[index].Alive;

        public int HealthCentiHp(int index) => _damage.HealthCentiHp(_targets[index].Id);

        /// <summary>Puts itself between the shots and the damage, and in the place of the zombies.</summary>
        public void Install()
        {
            _sink = _shots.ResultSink;
            _armor = _damage.Armor;
            _shots.ResultSink = this;
            _damage.Armor = this;
            CrowdServices.Server = this;
            CrowdServices.View = this;
        }

        /// <summary>Only what is still its own: when the server stopped, the game may have cleaned up already.</summary>
        public void Remove()
        {
            if (ReferenceEquals(_shots.ResultSink, this))
            {
                _shots.ResultSink = _sink;
            }

            if (ReferenceEquals(_damage.Armor, this))
            {
                _damage.Armor = _armor;
            }

            if (ReferenceEquals(CrowdServices.Server, this))
            {
                CrowdServices.Server = null;
            }

            if (ReferenceEquals(CrowdServices.View, this))
            {
                CrowdServices.View = null;
            }

            foreach (var target in _targets)
            {
                _damage.Remove(target.Id);
            }
        }

        // ------------------------------------------------------------------ the server's tick

        /// <summary>
        /// The session calls this after the shots of the tick are in and before their damage is applied. So the health it finds
        /// is what the tick before left.
        /// </summary>
        public void Tick(uint serverTick)
        {
            foreach (var target in _targets)
            {
                if (_allWhole || target.OldApplied)
                {
                    target.Applied.Clear(); // they belong to numbers that are gone
                }

                Settle(target, serverTick);
            }

            if (_startOver)
            {
                _startOver = false;
                Log.Clear();
                _allWhole = true;
                _oldShots = _newestShot;
                foreach (var target in _targets)
                {
                    target.OldArrived |= target.Arrived.Count > 0; // the damage of this tick is still to come
                }
            }

            foreach (var target in _targets)
            {
                // Before the damage of this tick, so a hit that is under way lands on the whole body.
                if (_allWhole || target.OldApplied || (target.Alive ? target.HitAt != 0 && serverTick >= target.HitAt + HealTicks
                        : target.DiedAt == 0 || serverTick >= target.DiedAt + DownTicks))
                {
                    StandUp(target, serverTick);
                }

                if (target.Alive)
                {
                    _shots.RecordPose(new NetTick(serverTick), target.Pose);
                }

                (target.Arrived, target.Applied) = (target.Applied, target.Arrived);
                (target.OldArrived, target.OldApplied) = (false, target.OldArrived);
            }

            _allWhole = false;
        }

        private void Settle(Target target, uint serverTick)
        {
            if (target.Alive && target.Applied.Count > 0)
            {
                var health = _damage.HealthCentiHp(target.Id);
                var killed = !_damage.IsAlive(target.Id);
                Log.Settle(target.Id, target.Applied, target.Health - health, killed, target.FullHealth, _worn.Body);
                target.Health = health;
                target.HitAt = serverTick;
                if (killed)
                {
                    target.Alive = false;
                    target.DiedAt = serverTick;
                }
            }

            target.Applied.Clear();
        }

        private void StandUp(Target target, uint serverTick)
        {
            _damage.Register(target.Id, Nobody);
            _shots.MarkAlive(target.Id);
            Log.Forget(target.Id);
            target.Health = target.FullHealth = _damage.HealthCentiHp(target.Id);
            target.Since = target.Alive ? target.Since : serverTick;
            target.Alive = true;
            target.HitAt = 0;
        }

        private Target Find(int entityId)
        {
            var index = CrowdIds.IsCrowd(entityId) ? CrowdIds.ToIndex(entityId) : -1;
            return index >= 0 && index < _targets.Count ? _targets[index] : null;
        }

        int ICrowdServer.Alive
        {
            get
            {
                var alive = 0;
                foreach (var target in _targets)
                {
                    alive += target.Alive ? 1 : 0;
                }

                return alive;
            }
        }

        bool ICrowdServer.TrySpawn(string zombieId, Vector3 feet, float yaw, out int entityId)
        {
            entityId = -1;
            return false;
        }

        /// <summary>Asked before a player is put somewhere: a target does nobody any harm.</summary>
        bool ICrowdServer.AnyNear(Vector3 place, float metres) => false;

        public bool CanHit(int clientId, int entityId, ViewTime view)
        {
            var target = Find(entityId);
            return target != null && target.Alive && view.Tick >= target.Since && _damage.IsAlive(entityId);
        }

        public bool IsDeadAt(int entityId, ViewTime view) => !CanHit(-1, entityId, view);

        void ICrowdServer.MakeNoise(int entityId, Vector3 place, float metres)
        {
        }

        void ICrowdServer.AppendJson(StringBuilder json) => json.Append("{\"firingRange\":").Append(_targets.Count).Append('}');

        void ICrowdServer.AppendClientJson(int clientId, StringBuilder json)
        {
        }

        // ------------------------------------------------------------------ what the server did with a shot

        public void OnShotResolved(in FireSubmission submission, in FireResult result)
        {
            _sink?.OnShotResolved(submission, result);
            if (result.Verdict == FireVerdict.Evaluated && _shooter() is { } shooter)
            {
                Use(shooter);
                _newestShot = Math.Max(_newestShot, result.InputTick);
                Log.Shot(result.InputTick, submission.Request.Direction, shooter);
            }
        }

        public void OnHit(in ShotHit hit, in WeaponSettings weapon)
        {
            _sink?.OnHit(hit, weapon); // the damage is the game's business
            var target = Find(hit.VictimId);
            if (target == null)
            {
                return;
            }

            if (hit.InputTick <= _oldShots)
            {
                target.OldArrived = true; // a bolt that was in the air when the numbers started over
                return;
            }

            // The settings come with the shot, so a part on the weapon is in the numbers without a word about it here.
            var shooter = _shooter() ?? default;
            shooter.WeaponIndex = hit.WeaponIndex;
            shooter.Settings = weapon;
            Use(shooter);
            Log.Hit(hit);
            target.Arrived.Add(hit);
        }

        /// <summary>Another weapon finds whole targets.</summary>
        private void Use(in RangeShooter shooter)
        {
            if (Log.Use(shooter))
            {
                _allWhole = true;
                _oldShots = _newestShot;
            }
        }

        public int ArmorPermille(int entityId, HitboxRegion region) =>
            Find(entityId) != null ? _worn.On(region) : _armor?.ArmorPermille(entityId, region) ?? 0;

        /// <summary>A target's armour does not wear out, or the tenth kill would differ from the first.</summary>
        public void OnStopped(int entityId, HitboxRegion region, int centiHp)
        {
            if (Find(entityId) == null)
            {
                _armor?.OnStopped(entityId, region, centiHp);
            }
        }

        // ------------------------------------------------------------------ what the player sees

        bool ICrowdView.AnyDrawn => _targets.Count > 0;

        uint ICrowdView.EarliestEnterTick => uint.MaxValue;

        public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out HitboxHit hit, out HitboxPose pose)
        {
            hit = HitboxHit.Miss;
            pose = default;
            foreach (var target in _targets)
            {
                if (target.Alive && HitboxLayout.Raycast(target.Pose, origin, direction, maxDistance, out var other) && other.Beats(hit))
                {
                    hit = other;
                    hit.EntityId = target.Id;
                    pose = target.Pose;
                }
            }

            return hit.IsHit;
        }

        /// <summary>False: the help at point blank is for zombies only (ADR 009), and these stand for players.</summary>
        bool ICrowdView.AnyWithin(Vector3 place, float metres) => false;

        void ICrowdView.OwnShot(int entityId, Vector3 point, Vector3 direction)
        {
        }

        bool ICrowdView.TryGetBotTarget(Vector3 eye, int choice, out Vector3 point)
        {
            point = default;
            return false;
        }
    }
}
