using System.Collections.Generic;
using FishNet.Component.Observing;
using FishNet.Connection;
using FishNet.Managing.Timing;
using FishNet.Object;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Who gets a player: everybody within the distance, as before, and who looks at them through a scope (<see cref="ScopeView"/>,
    /// ADR 038). FishNet asks about twice a second. Every player object has its own copy, which also keeps where that player's own
    /// scope looks, for this and for the zombies.
    /// </summary>
    public sealed class PlayerSightCondition : DistanceCondition
    {
        // By object id, server only.
        private static readonly Dictionary<int, PlayerSightCondition> s_all = new Dictionary<int, PlayerSightCondition>();

        private readonly ScopeView _view = new ScopeView();
        private FishNetPredictedMotor _player;
        private TimeManager _time;
        private int _id;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => s_all.Clear();

        /// <summary>Server: what this player sees through the scope now. The same for players and zombies.</summary>
        public static ScopeSight Of(FishNetPredictedMotor player) =>
            s_all.TryGetValue(player.ObjectId, out var own) && own._player == player ? own._view.Sight : default;

        public override void Initialize(NetworkObject networkObject)
        {
            base.Initialize(networkObject);
            Stop();
            if (!networkObject.TryGetComponent(out _player))
            {
                return;
            }

            _id = networkObject.ObjectId;
            s_all[_id] = this;
            _time = networkObject.TimeManager;
            _time.OnPostTick += OnPostTick;
        }

        public override void Deinitialize(bool destroyed)
        {
            Stop();
            base.Deinitialize(destroyed);
        }

        public override bool ConditionMet(NetworkConnection connection, bool currentlyAdded, out bool notProcessed)
        {
            if (base.ConditionMet(connection, currentlyAdded, out notProcessed))
            {
                return true;
            }

            foreach (var owned in connection.Objects)
            {
                if (s_all.TryGetValue(owned.ObjectId, out var viewer))
                {
                    return viewer._view.KeepsPlayer(NetworkObject.ObjectId, NetworkObject.transform.position, NetworkObject.TimeManager.LocalTick);
                }
            }

            return false;
        }

        /// <summary>From the server's own state of the weapon, its parts and the aim.</summary>
        private void OnPostTick()
        {
            var state = _player.State;
            var aims = state.Aiming && state.Armed;
            var weapon = aims ? _player.Loadout.Get(state.Weapon.Slot) : default;
            _view.Step(_player.Combat == null || !_player.Combat.ServerDead, aims,
                weapon.HasWeapon ? SightZoom.Of(weapon.WeaponIndex, weapon.Parts) : 0f, state.Position, state.Yaw);
        }

        private void Stop()
        {
            if (_time == null)
            {
                return;
            }

            _time.OnPostTick -= OnPostTick;
            _time = null;
            if (s_all.TryGetValue(_id, out var own) && own == this)
            {
                s_all.Remove(_id);
            }

            foreach (var other in s_all.Values)
            {
                other._view.Forget(_id);
            }
        }
    }
}
