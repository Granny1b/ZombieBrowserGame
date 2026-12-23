using System;
using System.Collections.Generic;

namespace Game.Inventory.Server
{
    /// <summary>Why an item changed (the <c>reason</c> of an <c>item_audit</c> row).</summary>
    public enum ItemChangeReason : byte
    {
        LootSpawn,
        StarterKit,
        Pickup,
        Drop,
        Move,
        Split,
        Loaded,
        Unloaded,
        Fired,
        Used,
        Worn,
        Death,
        Expired,

        /// <summary>From one character's backpack to another's, both agreed (ADR 021). Only if the API knows it.</summary>
        Trade,

        /// <summary>A part went on a weapon, and what was in its place came off (ADR 034). Only if the API knows it.</summary>
        Fit,

        /// <summary>A part came off a weapon. Only if the API knows it.</summary>
        Unfit,
    }

    /// <summary>
    /// What one committed operation did to one item (ADR 007 I10): the item and its place before and after. Applying every
    /// change in order rebuilds the world, which is what Phase 5 persistence relies on.
    /// </summary>
    public readonly struct ItemChange
    {
        /// <summary>Increasing by one per change, per game server.</summary>
        public readonly long Sequence;

        public readonly ItemChangeReason Reason;

        /// <summary>Empty when the operation created the item.</summary>
        public readonly ItemInstance Before;

        /// <summary>Empty when the item no longer exists.</summary>
        public readonly ItemInstance After;

        public readonly SlotAddress From;
        public readonly SlotAddress To;
        public readonly ItemOwner FromOwner;
        public readonly ItemOwner ToOwner;

        /// <summary>The other item of a split, merge, load or unload; empty when there is none.</summary>
        public readonly Guid Related;

        public ItemChange(long sequence, ItemChangeReason reason, in ItemInstance before, in ItemInstance after,
            SlotAddress from, SlotAddress to, ItemOwner fromOwner, ItemOwner toOwner, Guid related)
        {
            Sequence = sequence;
            Reason = reason;
            Before = before;
            After = after;
            From = from;
            To = to;
            FromOwner = fromOwner;
            ToOwner = toOwner;
            Related = related;
        }

        public Guid ItemId => Before.IsEmpty ? After.Id : Before.Id;

        public bool Created => Before.IsEmpty;

        public bool Destroyed => After.IsEmpty;

        /// <summary>
        /// Belongs in <c>item_audit</c>: everything except a move between slots of the same owner, which changes nothing
        /// about the item itself.
        /// </summary>
        public bool IsAudited => Created || Destroyed || !FromOwner.Equals(ToOwner) || !Before.Equals(After);

        public override string ToString() => $"{Sequence} {Reason}: [{Before}] {From} -> [{After}] {To}";
    }

    /// <summary>
    /// Receives every committed operation, in order. <see cref="Append"/> runs before the operation becomes final: if it
    /// throws, the operation is undone, so nothing can happen without being recorded.
    /// </summary>
    public interface IItemJournal
    {
        void Append(IReadOnlyList<ItemChange> changes);
    }

    /// <summary>Creates the UUIDs of new items.</summary>
    public interface IItemIdSource
    {
        Guid Next();
    }

    /// <summary>Random UUIDs.</summary>
    public sealed class RandomItemIds : IItemIdSource
    {
        public Guid Next() => Guid.NewGuid();
    }

    /// <summary>The outcome of one operation.</summary>
    public readonly struct InventoryResult
    {
        private static readonly ItemChange[] NoChanges = Array.Empty<ItemChange>();
        private readonly IReadOnlyList<ItemChange> _changes;

        internal InventoryResult(InventoryError error, int amount, Guid item, IReadOnlyList<ItemChange> changes)
        {
            Error = error;
            Amount = amount;
            Item = item;
            _changes = changes;
        }

        /// <summary>Nothing happened, for a reason only the caller of the world knows.</summary>
        public static InventoryResult Refused(InventoryError error) => new InventoryResult(error, 0, Guid.Empty, null);

        public InventoryError Error { get; }

        public bool Ok => Error == InventoryError.None;

        /// <summary>Units actually moved, loaded, used or created; can be less than asked for (a partial pickup).</summary>
        public int Amount { get; }

        /// <summary>
        /// The item that holds them now: a new id after a split, the last stack when they went onto several. Empty for
        /// operations on many items (<see cref="Changes"/> has them all).
        /// </summary>
        public Guid Item { get; }

        /// <summary>Also given to the <see cref="IItemJournal"/>. Empty when refused.</summary>
        public IReadOnlyList<ItemChange> Changes => _changes ?? NoChanges;

        public override string ToString() => Ok ? $"ok {Amount} {Item}" : Error.ToString();
    }
}
