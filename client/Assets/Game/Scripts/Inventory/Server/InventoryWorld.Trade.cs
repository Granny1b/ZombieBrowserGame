using System;
using System.Collections.Generic;

namespace Game.Inventory.Server
{
    /// <summary>Trade between two characters (ADR 021 T3).</summary>
    public sealed partial class InventoryWorld
    {
        /// <summary>
        /// The character whose limits refused the last operation that touched two (no room, too heavy); empty when it was
        /// not a limit. Read it right after the operation.
        /// </summary>
        public Guid RefusedFor { get; private set; }

        /// <summary>
        /// Swaps two offers in one operation with the reason <see cref="ItemChangeReason.Trade"/>, so one group of the journal:
        /// all of it or nothing. Each offered item must lie in the backpack of the one who offers it and be exactly its copy
        /// (amounts, wear, rounds and their kind); it goes to the first free slot of the other backpack and keeps its id, never
        /// merged into a stack, so its audit row reads "this item went from A to B". The traded items name each other in a
        /// ring (<see cref="ItemChange.Related"/>): each the next one, a single one itself. The API refuses a trade that
        /// lacks one of them. No room or too heavy on either side refuses all of it; <see cref="RefusedFor"/> says whose.
        /// </summary>
        /// <param name="offerOfA">Copies of the items as the other one was shown them. One side may be empty: a present.</param>
        public InventoryResult Trade(Guid a, IReadOnlyList<ItemInstance> offerOfA, Guid b, IReadOnlyList<ItemInstance> offerOfB)
        {
            RefusedFor = Guid.Empty;
            var first = FindCharacter(a);
            var second = FindCharacter(b);
            if (first == null || second == null)
            {
                return Refuse(InventoryError.UnknownCharacter);
            }

            var count = (offerOfA?.Count ?? 0) + (offerOfB?.Count ?? 0);
            if (a == b || count == 0)
            {
                return Refuse(InventoryError.NothingToDo);
            }

            var ids = new HashSet<Guid>();
            foreach (var offer in new[] { offerOfA, offerOfB })
            {
                for (var i = 0; offer != null && i < offer.Count; i++)
                {
                    if (offer[i].IsEmpty || !ids.Add(offer[i].Id))
                    {
                        return Refuse(InventoryError.InvalidAmount);
                    }
                }
            }

            var refused = Guid.Empty;
            var result = Run(ItemChangeReason.Trade, tx =>
            {
                var order = new List<Guid>(count);
                var error = TakeOut(tx, first, offerOfA, order);
                if (error == InventoryError.None)
                {
                    error = TakeOut(tx, second, offerOfB, order);
                }

                if (error == InventoryError.None)
                {
                    error = PutIn(tx, second, offerOfA, ref refused);
                }

                if (error == InventoryError.None)
                {
                    error = PutIn(tx, first, offerOfB, ref refused);
                }

                if (error != InventoryError.None)
                {
                    return error;
                }

                for (var i = 0; i < order.Count; i++)
                {
                    tx.Relate(order[i], order[(i + 1) % order.Count]);
                }

                return InventoryError.None;
            });
            RefusedFor = refused != Guid.Empty ? refused : RefusedFor;
            return result;
        }

        private InventoryError TakeOut(InventoryTransaction tx, CharacterInventory from, IReadOnlyList<ItemInstance> offer, List<Guid> order)
        {
            for (var i = 0; offer != null && i < offer.Count; i++)
            {
                if (!Index.TryGetValue(offer[i].Id, out var at) || at.Container != from.Backpack.Id || !tx[at].Equals(offer[i]))
                {
                    return InventoryError.ItemGone;
                }

                tx.Set(at, default);
                order.Add(offer[i].Id);
            }

            return InventoryError.None;
        }

        private static InventoryError PutIn(InventoryTransaction tx, CharacterInventory to, IReadOnlyList<ItemInstance> offer, ref Guid refused)
        {
            for (var i = 0; offer != null && i < offer.Count; i++)
            {
                var free = tx.FreeSlot(to.Backpack, to.UsableSlots);
                if (free < 0)
                {
                    refused = to.Id;
                    return InventoryError.NoSpace;
                }

                tx.Set(new SlotAddress(to.Backpack.Id, free), offer[i]);
            }

            return InventoryError.None;
        }
    }
}
