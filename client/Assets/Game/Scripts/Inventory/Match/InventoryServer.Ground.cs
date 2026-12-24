using System;
using System.Collections.Generic;
using Game.Contracts.GameServer;
using Game.Inventory.Server;
using Game.Net;
using UnityEngine;

namespace Game.Inventory.Match
{
    /// <summary>What every commit means for the world the clients see: handles, positions, and how long things lie there.</summary>
    public sealed partial class InventoryServer
    {
        private readonly Dictionary<Guid, uint> _handles = new Dictionary<Guid, uint>();
        private readonly Dictionary<uint, Guid> _items = new Dictionary<uint, Guid>();
        private readonly Dictionary<Guid, GroundThing> _onGround = new Dictionary<Guid, GroundThing>();
        private readonly Dictionary<int, GroundThing> _containers = new Dictionary<int, GroundThing>();
        private readonly Queue<GroundThing> _dropped = new Queue<GroundThing>();
        private readonly Dictionary<Guid, DroppedThings> _droppers = new Dictionary<Guid, DroppedThings>(); // only who has something there
        private readonly Queue<GroundThing> _bodies = new Queue<GroundThing>();
        private readonly GroundLayer _ground = new GroundLayer();
        private uint _lastHandle;
        private int _droppedAlive;

        // Where the items of the running operation land when they go to the ground.
        private Vector3 _dropAt;
        private Guid _dropBy;
        private float _dropSpread;
        private int _dropSpot = -1;
        private int _dropCount;

        internal GroundLayer Ground => _ground;

        /// <summary><see cref="MaxDropped"/>; tests set a small one.</summary>
        internal int DropLimit { get; set; } = MaxDropped;

        internal int DroppedBy(Guid character) => _droppers.TryGetValue(character, out var by) ? by.Alive : 0;

        private void OnCommitted(InventoryResult result)
        {
            if (result.Error == InventoryError.Internal)
            {
                Debug.LogError($"{LogTag} an operation would have lost or duplicated an item and was undone.");
            }

            foreach (var change in result.Changes)
            {
                Touch(change.From);
                if (!change.To.Equals(change.From))
                {
                    Touch(change.To);
                }

                TrackGround(change);
                _roundsFired += change.Reason == ItemChangeReason.Fired ? change.Before.LoadedRounds - change.After.LoadedRounds : 0;
                if (change.Destroyed && _handles.Remove(change.ItemId, out var handle))
                {
                    _items.Remove(handle);
                }
            }
        }

        /// <summary>Weapons and clothes everybody sees on the player; the adapter sends only what changed.</summary>
        private readonly ulong[] _carriedParts = new ulong[4];

        private void ShowOnBody(Character character)
        {
            character.Player.SetCarried(character.Weapons.Carried());
            character.Weapons.CarriedParts(_carriedParts);
            character.Player.SetCarriedParts(_carriedParts);
            var worn = character.Items.Equipment;
            character.Player.SetWorn(WornItems.Pack(worn[(int)EquipSlot.Helmet], worn[(int)EquipSlot.Armor], worn[(int)EquipSlot.Backpack], _content.Catalog));
        }

        private void Touch(SlotAddress at)
        {
            var container = at.IsNowhere ? null : _world.FindContainer(at.Container);
            if (container == null || container == _world.Ground)
            {
                return;
            }

            if (container.Owner.Kind == OwnerKind.Character)
            {
                if (_byId.TryGetValue(container.Owner.Id, out var character))
                {
                    character.Dirty.Add(at);
                    if (container.Kind == ContainerKind.Equipment)
                    {
                        ShowOnBody(character);
                    }
                }

                return;
            }

            foreach (var client in _clients.Values)
            {
                if (client.Open != null && client.Open.Container == container.Id)
                {
                    client.OpenChanged = true;
                    client.OpenDirty.Add(at.Slot);
                }
            }

            if (container.Kind == ContainerKind.Stash)
            {
                return; // the player's for as long as it plays, empty or not
            }

            if (container.Kind == ContainerKind.Crate)
            {
                if (_containers.TryGetValue(container.Id, out var crate) && crate.Quantity != (container.IsEmpty ? 0 : 1))
                {
                    crate.Quantity = container.IsEmpty ? 0 : 1; // its light goes out, and on again after a refill
                    _ground.Changed(crate);
                }

                if (crate != null && crate.Expires > 0u && container.IsEmpty)
                {
                    RemoveContainer(crate); // a dropped crate, not one of the map's
                    return;
                }

                _spots.OnCrateChanged(container.Id, _tick);
            }
            else if (container.IsEmpty && _containers.TryGetValue(container.Id, out var body))
            {
                RemoveContainer(body); // nothing left on it
            }
        }

        private void TrackGround(in ItemChange change)
        {
            var there = !change.Destroyed && change.To.Container == _world.Ground.Id;
            if (_onGround.TryGetValue(change.ItemId, out var thing))
            {
                if (there)
                {
                    thing.Quantity = change.After.Quantity;
                    _ground.Changed(thing);
                    return;
                }

                _onGround.Remove(change.ItemId);
                _ground.Remove(thing.Handle);
                if (thing.Spot >= 0)
                {
                    _spots.OnTaken(thing.Spot, _tick);
                }
                else
                {
                    _droppedAlive--;
                    if (--thing.By.Alive == 0)
                    {
                        _droppers.Remove(thing.By.Character);
                    }
                }
            }
            else if (there)
            {
                thing = new GroundThing
                {
                    Handle = HandleOf(change.ItemId), Kind = GroundKind.Item, Item = change.ItemId, ItemType = change.After.Item,
                    Quantity = change.After.Quantity, Spot = _dropSpot, Position = Scatter(),
                };
                if (_dropSpot < 0)
                {
                    thing.Expires = _tick + (uint)(DroppedSeconds * TickRate);
                    _dropped.Enqueue(thing);
                    _droppedAlive++;
                    if (!_droppers.TryGetValue(_dropBy, out thing.By))
                    {
                        _droppers.Add(_dropBy, thing.By = new DroppedThings { Character = _dropBy });
                    }

                    ForgetTaken(thing.By);
                    thing.By.Things.Enqueue(thing);
                    thing.By.Alive++;
                }

                _onGround.Add(change.ItemId, thing);
                _ground.Add(thing);
            }
        }

        private void PlaceLoot(InventoryResult result, int spot, Vector3 middle, float spread)
        {
            (_dropAt, _dropSpread, _dropSpot, _dropCount) = (middle, spread, spot, 0);
            OnCommitted(result);
            (_dropSpread, _dropSpot) = (0f, -1);
        }

        private void ExpireGround()
        {
            while (_dropped.Count > 0 && (!IsThere(_dropped.Peek()) || _dropped.Peek().Expires <= _tick))
            {
                var thing = _dropped.Dequeue();
                if (IsThere(thing))
                {
                    Expire(thing);
                }
            }

            // Above either limit it costs whoever has the most there, so one player alone cannot push out what others dropped, also not
            // with several characters or by leaving and coming back as a new one.
            while (_droppedAlive > 0)
            {
                var most = MostDropped();
                if (most.Alive <= MaxDroppedEach && _droppedAlive <= DropLimit || !Expire(most.Things.Peek()))
                {
                    break;
                }
            }

            while (_bodies.Count > 0 && _bodies.Peek().Expires <= _tick)
            {
                RemoveContainer(_bodies.Dequeue());
            }
        }

        private bool Expire(GroundThing thing)
        {
            var result = _world.Expire(thing.Item);
            OnCommitted(result);
            return result.Ok;
        }

        /// <summary>Who has the most lying there; of two with as much, the one whose oldest is older. Its oldest is in front.</summary>
        private DroppedThings MostDropped()
        {
            DroppedThings most = null;
            foreach (var by in _droppers.Values)
            {
                if (most != null && by.Alive < most.Alive)
                {
                    continue;
                }

                ForgetTaken(by);
                if (most == null || by.Alive > most.Alive || by.Things.Peek().Expires < most.Things.Peek().Expires)
                {
                    most = by;
                }
            }

            return most;
        }

        private void ForgetTaken(DroppedThings by)
        {
            while (by.Things.Count > 0 && !IsThere(by.Things.Peek()))
            {
                by.Things.Dequeue();
            }
        }

        private bool IsThere(GroundThing thing) => _onGround.TryGetValue(thing.Item, out var there) && there == thing;

        private uint HandleOf(Guid item)
        {
            if (!_handles.TryGetValue(item, out var handle))
            {
                handle = ++_lastHandle;
                _handles.Add(item, handle);
                _items.Add(handle, item);
            }

            return handle;
        }

        private GroundThing AddContainer(GroundKind kind, int container, Vector3 position)
        {
            var thing = new GroundThing { Handle = ++_lastHandle, Kind = kind, Container = container, Position = position,
                Quantity = kind == GroundKind.Crate && _world.FindContainer(container).IsEmpty ? 0 : 1,
            };
            _containers.Add(container, thing);
            _ground.Add(thing);
            return thing;
        }

        public bool DropCrate(IInventoryPlayer player, IReadOnlyList<(string ItemId, int Amount)> items) =>
            DropCrate(player, items, null, out _);

        public bool DropCrate(
            IInventoryPlayer player, IReadOnlyList<(string ItemId, int Amount)> items, MissionProgressDto after, out bool isSaved)
        {
            isSaved = false;
            var specs = new List<ItemSpec>();
            foreach (var (id, amount) in items)
            {
                if (amount < 1 || !KitItems.Add(_content, specs, id, amount))
                {
                    Debug.LogError($"{LogTag} no crate: there is no item {id} x{amount}.");
                    return false;
                }
            }

            if (specs.Count == 0 || specs.Count > byte.MaxValue)
            {
                Debug.LogError($"{LogTag} no crate: {specs.Count} stacks do not go into one.");
                return false;
            }

            var crate = _world.AddCrate(specs.Count);
            var result = _world.Spawn(crate.Id, specs);
            if (!result.Ok)
            {
                _world.RemoveContainer(crate.Id);
                Debug.LogError($"{LogTag} no crate: {result.Error}.");
                return false;
            }

            // First of all: it goes into the operation that made the crate.
            isSaved = after != null && _characters.TryGetValue(player, out var character) && SaveMission(character.Id, after, withCrate: true);
            OnCommitted(result);
            var thing = AddContainer(GroundKind.Crate, crate.Id, InFrontOf(player, 1.2f));
            thing.Expires = _tick + (uint)(BodySeconds * TickRate);
            _bodies.Enqueue(thing); // the same time as a body, so the queue stays in order
            return true;
        }

        private void RemoveContainer(GroundThing thing)
        {
            if (!_containers.Remove(thing.Container))
            {
                return; // gone already
            }

            foreach (var client in _clients.Values)
            {
                if (client.Open?.Thing == thing)
                {
                    CloseOpen(client);
                }
            }

            _ground.Remove(thing.Handle);
            OnCommitted(_world.RemoveContainer(thing.Container));
        }

        // ------------------------------------------------------------------ positions

        /// <summary>A thrown weapon lands a few steps away, everything else at the feet.</summary>
        internal const float ThrowDistance = 2.6f;

        private static Vector3 InFrontOf(IInventoryPlayer player, float distance) =>
            OnFloor(Reachable(player.Feet, Quaternion.Euler(0f, player.Yaw, 0f) * Vector3.forward * distance));

        // Things of one operation and one place do not lie inside each other.
        private Vector3 Scatter()
        {
            var n = _dropCount++;
            var radius = _dropSpread > 0f ? _dropSpread * Mathf.Sqrt((n % 12 + 0.5f) / 12f) : 0.15f + 0.1f * (n % 3);
            return OnFloor(Reachable(_dropAt, Quaternion.Euler(0f, n * 137.5f, 0f) * Vector3.forward * radius));
        }

        /// <summary>The point at an offset, or just before the wall in between.</summary>
        private static Vector3 Reachable(Vector3 from, Vector3 offset)
        {
            var distance = offset.magnitude;
            return Physics.Raycast(from + Vector3.up * 0.5f, offset / distance, out var hit, distance + 0.2f, GameLayers.SightMask,
                QueryTriggerInteraction.Ignore)
                ? from + offset / distance * Mathf.Max(0f, hit.distance - 0.2f)
                : from + offset;
        }

        private static Vector3 OnFloor(Vector3 p) =>
            Physics.Raycast(p + Vector3.up * 0.5f, Vector3.down, out var hit, 20f, GameLayers.LevelMask, QueryTriggerInteraction.Ignore)
                ? hit.point
                : p;
    }
}
