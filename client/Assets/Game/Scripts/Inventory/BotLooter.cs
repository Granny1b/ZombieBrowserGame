using System.Collections.Generic;
using Game.Net;
using UnityEngine;

namespace Game.Inventory
{
    /// <summary>
    /// What a bot does with items (ADR 007 V5): walks to things nearby, picks them up, empties bodies and crates, and now
    /// and then drops, splits, moves, swaps, equips or uses something, so every request runs while it also fights. It knows
    /// only what a client knows.
    /// </summary>
    public sealed class BotLooter
    {
        private const float SearchMetres = 25f;
        private const float WalkSeconds = 9f;
        private const float IgnoreSeconds = 40f;

        private readonly ClientInventory _inventory;
        private readonly ItemContent _content;
        private readonly System.Random _random;
        private readonly ContainerLooter _containers;
        private readonly Dictionary<uint, float> _ignored = new Dictionary<uint, float>();
        private uint _target;
        private float _giveUp;
        private float _nextSearch;
        private float _nextChore;

        public BotLooter(ClientInventory inventory, ItemContent content, int seed)
        {
            _inventory = inventory;
            _content = content;
            _random = new System.Random(unchecked(seed * 421 + 11));
            _containers = new ContainerLooter(inventory);
        }

        /// <summary>Turns the walk towards something to pick up, and sends this tick's request. Once per tick.</summary>
        public PlayerInput Plan(PlayerInput input, Vector3 feet, Vector3 eye, int slotInHands, float now)
        {
            Chore(slotInHands, now);
            if (_containers.Handle != 0u)
            {
                _containers.Update(now);
                return Stand(input);
            }

            if (_target == 0u)
            {
                if (now >= _nextSearch)
                {
                    _nextSearch = now + 0.5f;
                    Search(feet, now);
                }

                return input;
            }

            if (!_inventory.Ground.TryGetValue(_target, out var thing) || now > _giveUp)
            {
                Ignore(_target, now);
                return input;
            }

            if (InventoryReach.InReach(feet, eye, thing.Position, InventoryReach.ClientMetres * 0.8f))
            {
                if (thing.Kind == GroundKind.Item)
                {
                    _inventory.Request(InventoryRequestKind.Pickup, thing.Handle);
                }
                else
                {
                    _containers.Start(thing.Handle, now);
                }

                Ignore(_target, now); // taken, or it does not fit
                return input;
            }

            var to = thing.Position - feet;
            input.Yaw = Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg;
            input.Move = Vector2.up;
            input.Buttons &= ~PlayerButtons.Jump;
            input.RequestedPosture = Posture.Stand;
            return input;
        }

        private static PlayerInput Stand(PlayerInput input)
        {
            input.Move = Vector2.zero;
            input.Buttons &= ~(PlayerButtons.Jump | PlayerButtons.Sprint);
            return input;
        }

        private void Search(Vector3 feet, float now)
        {
            var best = SearchMetres * SearchMetres;
            foreach (var thing in _inventory.Ground.Values)
            {
                var distance = (thing.Position - feet).sqrMagnitude;
                if (distance < best && (!_ignored.TryGetValue(thing.Handle, out var until) || until < now))
                {
                    best = distance;
                    _target = thing.Handle;
                }
            }

            _giveUp = now + WalkSeconds;
        }

        private void Ignore(uint handle, float now)
        {
            if (_ignored.Count > 500)
            {
                _ignored.Clear();
            }

            _ignored[handle] = now + IgnoreSeconds;
            _target = 0u;
        }

        // Every few seconds one thing a player would do in the inventory screen.
        private void Chore(int slotInHands, float now)
        {
            if (now < _nextChore)
            {
                return;
            }

            _nextChore = now + 2f + (float)_random.NextDouble() * 4f;
            var backpack = _inventory.Backpack;
            var slot = backpack.Count > 0 ? _random.Next(backpack.Count) : 0;
            var item = backpack.Count > 0 ? backpack[slot] : default;
            switch (_random.Next(9))
            {
                case 0: // the weapon in the hands goes: the hardest case for the prediction
                    if (slotInHands != (int)EquipSlot.Melee)
                    {
                        Drop(_inventory.Equipment[slotInHands], 0, now);
                    }

                    break;
                case 1:
                    Drop(item, item.Quantity > 1 ? _random.Next(1, item.Quantity + 1) : 0, now);
                    break;
                case 2:
                    if (item.Quantity > 1)
                    {
                        _inventory.Request(InventoryRequestKind.Split, item.Handle, _random.Next(1, item.Quantity));
                    }

                    break;
                case 3:
                    _inventory.Request(InventoryRequestKind.Move, item.Handle, 0, InventoryPlace.Backpack, _random.Next(_content.Carry.BaseSlots));
                    break;
                case 4: // swap the long guns
                    var gun = _inventory.Equipment[_random.Next(2)];
                    _inventory.Request(InventoryRequestKind.Move, gun.Handle, 0, InventoryPlace.Equipment,
                        gun.Handle == _inventory.Equipment[0].Handle ? 1 : 0);
                    break;
                case 5:
                    var worn = _inventory.Equipment[_random.Next(CarryRules.EquipSlotCount)]; // take something off
                    _inventory.Request(InventoryRequestKind.Move, worn.Handle, 0, InventoryPlace.Backpack, _random.Next(_content.Carry.BaseSlots));
                    break;
                case 6:
                    _inventory.Request(InventoryRequestKind.Use, item.Handle);
                    break;
                default:
                    Equip(now);
                    break;
            }
        }

        // Whatever lies in the backpack and has a slot goes on, in exchange for what is there.
        private void Equip(float now)
        {
            foreach (var item in _inventory.Backpack)
            {
                if (item.IsEmpty || !_content.Catalog.IsItem(item.Item))
                {
                    continue;
                }

                for (var slot = 0; slot < CarryRules.EquipSlotCount; slot++)
                {
                    if (CarryRules.Fits(_content.Catalog[item.Item], (EquipSlot)slot))
                    {
                        _inventory.Request(InventoryRequestKind.Move, item.Handle, 0, InventoryPlace.Equipment, slot);
                        return;
                    }
                }
            }
        }

        private void Drop(in ItemView item, int amount, float now)
        {
            if (!item.IsEmpty && _inventory.Request(InventoryRequestKind.Drop, item.Handle, amount) && amount == 0)
            {
                _ignored[item.Handle] = now + IgnoreSeconds / 4f;
            }
        }
    }
}
