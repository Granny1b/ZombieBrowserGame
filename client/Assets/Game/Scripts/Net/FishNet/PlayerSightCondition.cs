using System.Collections.Generic;
using FishNet.Component.Observing;
using FishNet.Connection;
using FishNet.Object;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Who gets a player: everybody within the distance, as before, and who looks at them through a scope (<see cref="ScopeSight"/>,
    /// ADR 038). FishNet asks about twice a second. Every player object has its own copy.
    /// </summary>
    public sealed class PlayerSightCondition : DistanceCondition
    {
        // By client: until which tick it keeps this player. Empty as long as nobody looks from afar.
        private readonly Dictionary<int, uint> _until = new Dictionary<int, uint>();

        public override bool ConditionMet(NetworkConnection connection, bool currentlyAdded, out bool notProcessed)
        {
            if (base.ConditionMet(connection, currentlyAdded, out notProcessed))
            {
                return true;
            }

            var sight = default(ScopeSight);
            foreach (var owned in connection.Objects)
            {
                if (FishNetPredictedMotor.TryGetSpawned(owned.ObjectId, out var viewer))
                {
                    sight = Of(viewer);
                    break;
                }
            }

            var had = _until.TryGetValue(connection.ClientId, out var until);
            if (!had && !sight.IsOpen)
            {
                return false;
            }

            var keeps = sight.Keeps(NetworkObject.transform.position, NetworkObject.TimeManager.LocalTick, ref until);
            if (keeps)
            {
                _until[connection.ClientId] = until;
            }
            else if (had)
            {
                _until.Remove(connection.ClientId);
            }

            return keeps;
        }

        public override void Deinitialize(bool destroyed)
        {
            _until.Clear();
            base.Deinitialize(destroyed);
        }

        /// <summary>Server: what this player sees through the scope now, from the server's own state of the weapon, its parts and the aim.</summary>
        public static ScopeSight Of(FishNetPredictedMotor player)
        {
            var state = player.State;
            if (!state.Aiming || !state.Armed)
            {
                return default;
            }

            var weapon = player.Loadout.Get(state.Weapon.Slot);
            var zoom = weapon.HasWeapon ? SightZoom.Of(weapon.WeaponIndex, weapon.Parts) : 0f;
            return ScopeSight.Of(player.Combat == null || !player.Combat.ServerDead, true, zoom, state.Position, state.Yaw);
        }
    }
}
