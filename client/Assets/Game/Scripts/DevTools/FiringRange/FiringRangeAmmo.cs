using System;
using System.Collections.Generic;
using System.Reflection;
using Game.Inventory;
using Game.Net.Combat;
using Game.Player;
using UnityEngine;

namespace Game.DevTools
{
    /// <summary>
    /// Rounds that never run out: when the spare ones get few, the server puts down a crate, as it does for a mission, and it
    /// is emptied into the backpack at once. No other way gives a player items, and the range makes none.
    /// </summary>
    public sealed class FiringRangeAmmo
    {
        /// <summary>The running match's items. In an assembly with the network library, which the tools do not know.</summary>
        public const string ServerTypeName = "Game.Net.FishNet.FishNetInventory, Game.Net.FishNet";

        private const int Magazines = 3;
        private const float TryAgainSeconds = 2f;

        private readonly ClientInventory _inventory = ClientInventory.Local;
        private readonly ContainerLooter _looter;
        private readonly Func<IInventoryServer> _server;
        private readonly HashSet<uint> _before = new HashSet<uint>();
        private bool _waits;
        private float _next;

        public FiringRangeAmmo()
        {
            _looter = new ContainerLooter(_inventory);
            var running = FindServer();
            _server = () => running?.GetValue(null) as IInventoryServer;
        }

        public static PropertyInfo FindServer() =>
            Type.GetType(ServerTypeName)?.GetProperty("Server", BindingFlags.Public | BindingFlags.Static);

        public void Update(Component player, IPlayerMotorView motor, float now)
        {
            if (_looter.Handle != 0u)
            {
                _looter.Update(now);
                return;
            }

            if (_waits && TryFindCrate(out var crate))
            {
                _waits = false;
                _looter.Start(crate, now);
                return;
            }

            if (now < _next || !motor.State.Armed || !(player is IInventoryPlayer carrier) || !IsLow(motor, out var item, out var rounds))
            {
                return;
            }

            _next = now + TryAgainSeconds;
            _before.Clear();
            foreach (var handle in _inventory.Ground.Keys)
            {
                _before.Add(handle);
            }

            _waits = _server()?.DropCrate(carrier, new[] { (item, rounds) }) == true;
        }

        private static bool IsLow(IPlayerMotorView motor, out string item, out int rounds)
        {
            item = null;
            rounds = 0;
            var loadout = motor.Loadout;
            var slot = motor.State.Weapon.Slot;
            var content = ItemContent.Active;
            if (content == null || !loadout.Has(slot))
            {
                return false;
            }

            var held = loadout.Get(slot);
            var ammo = held.Settings.IsMelee ? -1 : content.ItemOfAmmo(held.AmmoKey);
            if (ammo < 0 || held.Reserve > held.Settings.MagazineSize)
            {
                return false;
            }

            item = content.Catalog[ammo].Id;
            rounds = held.Settings.MagazineSize * Magazines;
            return true;
        }

        private bool TryFindCrate(out uint handle)
        {
            foreach (var thing in _inventory.Ground)
            {
                if (thing.Value.Kind == GroundKind.Crate && thing.Value.Quantity > 0 && !_before.Contains(thing.Key))
                {
                    handle = thing.Key;
                    return true;
                }
            }

            handle = 0u;
            return false;
        }
    }
}
