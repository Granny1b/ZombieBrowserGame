using System;
using Game.Contracts.Items;
using Game.Inventory.Server;
using Game.Net.Combat;
using Game.Persistence;

namespace Game.Inventory.Match
{
    /// <summary>
    /// Parts of weapons (ADR 034): who may fit and take off what, and when. The change itself is one commit of
    /// <see cref="InventoryWorld"/>; for a weapon in a weapon slot it waits for its tick like everything the weapon step loses.
    /// </summary>
    public sealed partial class InventoryServer
    {
        /// <summary>
        /// Like trading: only while the server saves normally, or saves nothing at all, and only if its API lists both reasons.
        /// That is not a way to run with an API from before the parts: it refuses every item entry, because of the field
        /// <c>attachments</c>. <see cref="SaveLink"/> stops at the start of the run then, before anybody joins.
        /// </summary>
        internal bool MayFit =>
            _link == null || _link.State == SaveState.Ready && _link.Knows(ItemReasons.Fit) && _link.Knows(ItemReasons.Unfit);

        /// <param name="item">What the request's handle means: the part to fit, or the weapon to take one off.</param>
        private InventoryReply PreparePart(Character character, InventoryRequest request, Guid item,
            out Func<InventoryWorld, InventoryResult> operation)
        {
            operation = null;
            if (!MayFit)
            {
                return InventoryReply.PartsOff;
            }

            var isFit = request.Kind == InventoryRequestKind.Fit;
            var weapon = item;
            if (isFit && !_items.TryGetValue(request.Weapon, out weapon))
            {
                return (InventoryReply)InventoryError.ItemGone;
            }

            var error = CheckCarried(character, item, weapon);
            if (error != InventoryError.None)
            {
                return (InventoryReply)error;
            }

            if (InHandsAndBusy(character, weapon))
            {
                return InventoryReply.WeaponBusy;
            }

            var id = character.Id;
            var place = request.Slot;
            operation = w =>
            {
                var still = CheckCarried(character, item, weapon);
                return still != InventoryError.None ? InventoryResult.Refused(still)
                    : isFit ? w.Fit(id, item, weapon) : w.Unfit(id, weapon, place);
            };
            return InventoryReply.Done;
        }

        /// <summary>Only what is worn or in the backpack: not in the stash, an open crate or on the ground.</summary>
        private InventoryError CheckCarried(Character character, Guid item, Guid weapon)
        {
            if (!_world.TryFind(item, out var at, out _) || !_world.TryFind(weapon, out var weaponAt, out _))
            {
                return InventoryError.ItemGone;
            }

            return IsCarried(character, at.Container) && IsCarried(character, weaponAt.Container)
                ? InventoryError.None
                : InventoryError.NotYours;
        }

        /// <summary>
        /// Not while it is reloaded, drawn, put away or in a burst. One that starts before the change's tick ends there without
        /// moving rounds (<see cref="LoadoutChange.Apply"/>).
        /// </summary>
        private bool InHandsAndBusy(Character character, Guid weapon)
        {
            character.Player.ReadWeapons(out var state, out _);
            return character.Items.Equipment[state.Slot].Id == weapon && state.Phase != WeaponPhase.Ready;
        }
    }
}
