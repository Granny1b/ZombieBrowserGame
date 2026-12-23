using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Inventory
{
    /// <summary>Sends requests to the server; the netcode adapter implements it.</summary>
    public interface IInventoryLink
    {
        void Send(in InventoryRequest request);
    }

    /// <summary>
    /// What this client knows about items: its own inventory, what lies nearby and the open body or crate. Changed only by
    /// the server's messages; a request changes nothing until the answer comes (ADR 007 I8).
    /// </summary>
    public sealed class ClientInventory
    {
        private const byte MaxPending = 16;

        private readonly Dictionary<uint, GroundView> _ground = new Dictionary<uint, GroundView>();
        private readonly Dictionary<byte, InventoryRequest> _pending = new Dictionary<byte, InventoryRequest>();
        private readonly List<uint> _gone = new List<uint>();
        private ItemView[] _backpack = Array.Empty<ItemView>();
        private ItemView[] _open = Array.Empty<ItemView>();
        private StashLock[] _locks = Array.Empty<StashLock>();
        private byte _lastId;

        /// <summary>The local player's inventory of this process (also on a host).</summary>
        public static ClientInventory Local { get; } = new ClientInventory();

        public IInventoryLink Link { get; set; }

        /// <summary>One per <see cref="EquipSlot"/>.</summary>
        public ItemView[] Equipment { get; } = new ItemView[CarryRules.EquipSlotCount];

        public IReadOnlyList<ItemView> Backpack => _backpack;

        public IReadOnlyDictionary<uint, GroundView> Ground => _ground;

        /// <summary>The open body or crate, or the chest of the open stash; 0 = none.</summary>
        public uint OpenHandle { get; private set; }

        /// <summary>What is open is the own stash: its slots stay where they are, and some may be locked.</summary>
        public bool IsStashOpen { get; private set; }

        /// <summary>Things can be put into the open container below this slot; above it they only come out.</summary>
        public int OpenUsable { get; private set; }

        public StashLock LockOf(int openSlot) => openSlot >= 0 && openSlot < _locks.Length ? _locks[openSlot] : StashLock.None;

        /// <summary>The server may take a thing into this slot of the open container.</summary>
        public bool CanPutInto(int openSlot) => openSlot >= 0 && openSlot < OpenUsable && LockOf(openSlot) == StashLock.None;

        public IReadOnlyList<ItemView> OpenItems => _open;

        /// <summary>Requests without an answer yet.</summary>
        public int Pending => _pending.Count;

        /// <summary>Goes up with every message, so views can tell when to look again.</summary>
        public int Version { get; private set; }

        public int Requests { get; private set; }
        public int Done { get; private set; }
        public int Refused { get; private set; }

        /// <summary>The server answered a request.</summary>
        public event Action<InventoryRequest, InventoryReply, int> Answered;

        /// <summary>The trade as the server tells it (ADR 021). <see cref="TradeView.Ended"/> is always None here: see <see cref="TradeEnded"/>.</summary>
        public TradeView Trade { get; } = new TradeView();

        /// <summary>Goes up whenever <see cref="Trade"/> changed.</summary>
        public int TradeVersion { get; private set; }

        /// <summary>A trade, question or attempt ended; true = because of the other one's backpack.</summary>
        public event Action<TradeEnd, bool> TradeEnded;

        /// <summary>
        /// A trade request (ADR 021). Unlike <see cref="Request"/> the handle may be 0 or a number. False when nothing was sent.
        /// </summary>
        public bool RequestTrade(InventoryRequestKind kind, uint handle = 0u, int amount = 0)
        {
            if (Link == null || _pending.Count >= MaxPending || !kind.IsTrade())
            {
                return false;
            }

            do
            {
                _lastId++;
            }
            while (_pending.ContainsKey(_lastId));

            var request = new InventoryRequest { Id = _lastId, Kind = kind, Handle = handle, Amount = amount };
            _pending.Add(_lastId, request);
            Requests++;
            Link.Send(request);
            return true;
        }

        public void Clear()
        {
            Array.Clear(Equipment, 0, Equipment.Length);
            _backpack = Array.Empty<ItemView>();
            _ground.Clear();
            _pending.Clear();
            ShowOpen(0u, 0, false, 0);
            Trade.Clear();
            TradeVersion++;
            Version++;
        }

        /// <summary>Asks the server. False when nothing was sent: no connection, or too many requests without an answer.</summary>
        public bool Request(InventoryRequestKind kind, uint handle, int amount = 0, InventoryPlace place = default, int slot = 0,
            uint weapon = 0u)
        {
            if (Link == null || _pending.Count >= MaxPending || handle == 0u || IsPending(handle) || weapon != 0u && IsPending(weapon))
            {
                return false;
            }

            do
            {
                _lastId++;
            }
            while (_pending.ContainsKey(_lastId));

            var request = new InventoryRequest
            {
                Id = _lastId, Kind = kind, Handle = handle, Amount = amount, Place = place, Slot = (byte)slot, Weapon = weapon,
            };
            _pending.Add(_lastId, request);
            Requests++;
            Link.Send(request);
            return true;
        }

        /// <summary>Asks for a part to be put on a weapon (ADR 034).</summary>
        public bool RequestFit(uint part, uint weapon) => weapon != 0u && Request(InventoryRequestKind.Fit, part, weapon: weapon);

        /// <summary>Asks for the part in a place (<see cref="WeaponParts"/>) to be taken off a weapon.</summary>
        public bool RequestUnfit(uint weapon, int place) => Request(InventoryRequestKind.Unfit, weapon, slot: place);

        /// <summary>An answer about this item is still under way.</summary>
        public bool IsPending(uint handle)
        {
            foreach (var request in _pending.Values)
            {
                if (request.Handle == handle || request.Weapon == handle)
                {
                    return true;
                }
            }

            return false;
        }

        public void Apply(InventoryMessage m)
        {
            Version++;
            if (m.Reset)
            {
                Array.Clear(Equipment, 0, Equipment.Length);
                _backpack = Array.Empty<ItemView>();
                _pending.Clear();
                ShowOpen(0u, 0, false, 0);
            }

            foreach (var slot in m.Own)
            {
                if (slot.Place == InventoryPlace.Equipment)
                {
                    if (slot.Slot < Equipment.Length)
                    {
                        Equipment[slot.Slot] = slot.Item;
                    }
                }
                else
                {
                    if (slot.Slot >= _backpack.Length)
                    {
                        Array.Resize(ref _backpack, slot.Slot + 1);
                    }

                    _backpack[slot.Slot] = slot.Item;
                }
            }

            if (m.HasWorld)
            {
                ApplyWorld(m);
            }

            if (m.HasOpen)
            {
                if (m.OpenReset || m.OpenHandle != OpenHandle)
                {
                    ShowOpen(m.OpenHandle, m.OpenSlots, m.OpenIsStash, m.OpenUsable);
                }

                foreach (var slot in m.Open)
                {
                    if (slot.Slot < _open.Length)
                    {
                        _open[slot.Slot] = slot.Item;
                        _locks[slot.Slot] = slot.Lock;
                    }
                }
            }

            if (m.HasTrade)
            {
                var ended = m.Trade.Ended;
                Trade.CopyFrom(m.Trade);
                Trade.Ended = TradeEnd.None;
                TradeVersion++;
                if (ended != TradeEnd.None)
                {
                    TradeEnded?.Invoke(ended, m.Trade.EndedTheirs);
                }
            }

            foreach (var reply in m.Replies)
            {
                if (!_pending.Remove(reply.Id, out var request))
                {
                    continue;
                }

                // A timed use (ADR 023 S4) answers UseStarted: the server took it, so it is no refusal.
                if (reply.Result == InventoryReply.Done || reply.Result == InventoryReply.UseStarted)
                {
                    Done++;
                }
                else
                {
                    Refused++;
                }

                Answered?.Invoke(request, reply.Result, reply.Amount);
            }
        }

        private void ShowOpen(uint handle, int slots, bool isStash, int usable)
        {
            slots = handle != 0u ? slots : 0;
            OpenHandle = handle;
            IsStashOpen = handle != 0u && isStash;
            OpenUsable = IsStashOpen ? usable : slots;
            _open = slots > 0 ? new ItemView[slots] : Array.Empty<ItemView>();
            _locks = slots > 0 ? new StashLock[slots] : Array.Empty<StashLock>();
        }

        private void ApplyWorld(InventoryMessage m)
        {
            foreach (var handle in m.Leaves)
            {
                _ground.Remove(handle);
            }

            _gone.Clear();
            foreach (var pair in _ground)
            {
                if (Mathf.Abs(InventoryCodec.Cell(pair.Value.Position.x) - m.CellX) > 1 ||
                    Mathf.Abs(InventoryCodec.Cell(pair.Value.Position.z) - m.CellZ) > 1)
                {
                    _gone.Add(pair.Key);
                }
            }

            foreach (var handle in _gone)
            {
                _ground.Remove(handle);
            }

            foreach (var enter in m.Enters)
            {
                _ground[enter.Handle] = enter;
            }
        }

        // ------------------------------------------------------------------ for the HUD and the bots

        /// <summary>Units of an item in the backpack.</summary>
        public int Count(int item)
        {
            var count = 0;
            foreach (var slot in _backpack)
            {
                count += !slot.IsEmpty && slot.Item == item ? slot.Quantity : 0;
            }

            return count;
        }

        public long CarriedGrams(ItemContent content)
        {
            long grams = 0;
            foreach (var item in Equipment)
            {
                grams += Weigh(content, item);
            }

            foreach (var item in _backpack)
            {
                grams += Weigh(content, item);
            }

            return grams;
        }

        public int LimitGrams(ItemContent content)
        {
            var pack = Equipment[(int)EquipSlot.Backpack];
            return content.Carry.BaseCarryGrams + (!pack.IsEmpty && content.Catalog.IsItem(pack.Item)
                ? content.Catalog[pack.Item].ExtraCarryGrams
                : 0);
        }

        private static long Weigh(ItemContent content, in ItemView item)
        {
            if (item.IsEmpty || !content.Catalog.IsItem(item.Item))
            {
                return 0;
            }

            var ammo = content.Catalog.DefaultAmmo(item.Item);
            var parts = 0L;
            for (var place = 0; place < WeaponParts.Places; place++)
            {
                var part = content.Catalog.PartItem(item.Parts[place]);
                parts += part >= 0 ? content.Catalog[part].WeightGrams : 0;
            }

            return parts + (long)content.Catalog[item.Item].WeightGrams * item.Quantity +
                   (ammo >= 0 ? (long)content.Catalog[ammo].WeightGrams * item.LoadedRounds : 0);
        }

        /// <summary>Everything in reach that can be taken or opened; an empty crate cannot.</summary>
        public void FindInReach(Vector3 feet, Vector3 eye, List<uint> handles)
        {
            foreach (var pair in _ground)
            {
                if (pair.Value.Quantity > 0 && InventoryReach.InReach(feet, eye, pair.Value.Position, InventoryReach.ClientMetres))
                {
                    handles.Add(pair.Key);
                }
            }
        }

        /// <summary>
        /// What a press of the pickup key means: the thing in reach that the player looks at most directly. False when there
        /// is none.
        /// </summary>
        public bool TryFindTarget(Vector3 feet, Vector3 eye, Vector3 look, out GroundView target)
        {
            target = default;
            var best = -1f;
            foreach (var pair in _ground)
            {
                var to = pair.Value.Position - eye;
                var facing = Vector3.Dot(to.normalized, look) + 0.4f / (0.4f + (pair.Value.Position - feet).magnitude);
                if (facing > best && InventoryReach.InReach(feet, eye, pair.Value.Position, InventoryReach.ClientMetres))
                {
                    best = facing;
                    target = pair.Value;
                }
            }

            return best > -1f;
        }
    }
}
