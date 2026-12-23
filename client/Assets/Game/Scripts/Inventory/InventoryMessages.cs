using System.Collections.Generic;
using UnityEngine;

namespace Game.Inventory
{
    /// <summary>One request of a client. Items and containers are named by their handle, never by UUID or slot.</summary>
    public struct InventoryRequest
    {
        /// <summary>Comes back in the answer.</summary>
        public byte Id;

        public InventoryRequestKind Kind;
        public uint Handle;

        /// <summary>Units; 0 = all of it.</summary>
        public int Amount;

        /// <summary>Move only.</summary>
        public InventoryPlace Place;

        /// <summary>Move only. <see cref="AnySlot"/> = the server chooses. For Unfit the place on the weapon.</summary>
        public byte Slot;

        /// <summary>Fit only: the handle of the weapon.</summary>
        public uint Weapon;

        /// <summary>
        /// Where it fits: worn in a slot that takes it, or in the backpack or open container on stacks of its kind and then a
        /// free slot. A client that asks twice before the first answer cannot know which slot is still free.
        /// </summary>
        public const byte AnySlot = 255;
    }

    /// <summary>An item as a client knows it. The handle is valid for this server run only.</summary>
    public struct ItemView
    {
        public uint Handle;
        public int Item;
        public int Quantity;
        public int Durability;
        public int LoadedRounds;

        /// <summary>A weapon's parts (ADR 034).</summary>
        public WeaponParts Parts;

        public bool IsEmpty => Handle == 0u;
    }

    public enum GroundKind : byte
    {
        Item = 0,
        Body = 1,
        Crate = 2,

        /// <summary>A chest that opens the player's own stash (ADR 020). It holds nothing itself.</summary>
        Stash = 3,
    }

    /// <summary>Why a slot of the stash cannot be used in the game (ADR 020 Z3).</summary>
    public enum StashLock : byte
    {
        None = 0,

        /// <summary>This version does not have the item in it. It comes back with an update.</summary>
        NeedsUpdate = 1,

        /// <summary>It has to be split and there were not enough free slots when the player joined.</summary>
        NeedsRoom = 2,

        /// <summary>Something is wrong with it. The item is kept.</summary>
        Broken = 3,
    }

    /// <summary>Something lying in the world.</summary>
    public struct GroundView
    {
        public uint Handle;
        public GroundKind Kind;

        /// <summary>Items only; what a body or crate holds is secret until it is opened.</summary>
        public int Item;

        public int Quantity;
        public Vector3 Position;
    }

    /// <summary>Everything one client has to know about items after one server tick. Reused, so use it at once.</summary>
    public sealed class InventoryMessage
    {
        public struct OwnSlot
        {
            public InventoryPlace Place;
            public byte Slot;
            public ItemView Item;

            /// <summary>The stash only: then there is no <see cref="Item"/>.</summary>
            public StashLock Lock;
        }

        public struct Reply
        {
            public byte Id;
            public InventoryReply Result;
            public int Amount;
        }

        /// <summary>The own inventory starts again from empty (a spawn).</summary>
        public bool Reset;

        public readonly List<OwnSlot> Own = new List<OwnSlot>();

        /// <summary>The grid cell in the middle of what this client is shown; it forgets what lies more than a cell away.</summary>
        public bool HasWorld;

        public int CellX, CellZ;
        public readonly List<GroundView> Enters = new List<GroundView>();
        public readonly List<uint> Leaves = new List<uint>();

        /// <summary>The open container changed: another one (<see cref="OpenReset"/>), closed (handle 0) or some slots.</summary>
        public bool HasOpen;

        public bool OpenReset;
        public uint OpenHandle;
        public byte OpenSlots;

        /// <summary>What is open is the player's own stash.</summary>
        public bool OpenIsStash;

        /// <summary>The stash only: from this slot on things only come out.</summary>
        public byte OpenUsable;

        public readonly List<OwnSlot> Open = new List<OwnSlot>();

        public readonly List<Reply> Replies = new List<Reply>();

        /// <summary>The trade changed (ADR 021): <see cref="Trade"/> holds all of it.</summary>
        public bool HasTrade;

        public readonly TradeView Trade = new TradeView();

        public bool IsEmpty => !Reset && Own.Count == 0 && !HasWorld && !HasOpen && Replies.Count == 0 && !HasTrade;

        public void Clear()
        {
            Reset = HasWorld = HasOpen = OpenReset = OpenIsStash = HasTrade = false;
            Trade.Clear();
            OpenHandle = 0u;
            OpenSlots = OpenUsable = 0;
            CellX = CellZ = 0;
            Own.Clear();
            Enters.Clear();
            Leaves.Clear();
            Open.Clear();
            Replies.Clear();
        }
    }
}
