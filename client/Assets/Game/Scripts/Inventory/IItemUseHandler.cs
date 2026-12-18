using System;

namespace Game.Inventory
{
    /// <summary>
    /// A <c>Use</c> of an item with a use time (ADR 023 S4), as the inventory server hands it to the survival feature. Nothing
    /// was used up yet.
    /// </summary>
    public readonly struct ItemUseStart
    {
        /// <summary>The client that asked; it plays <see cref="Player"/>.</summary>
        public readonly int ClientId;

        public readonly IInventoryPlayer Player;

        /// <summary>The inventory's character (on a server that does not save, a new one each life).</summary>
        public readonly Guid Character;

        /// <summary>The item instance, for <see cref="IItemUses.ConsumeForUse"/>.</summary>
        public readonly Guid Item;

        /// <summary>Its handle on the client's screen.</summary>
        public readonly uint Handle;

        /// <summary>Catalog index of its kind.</summary>
        public readonly int CatalogIndex;

        /// <summary>What it does: <see cref="ItemSettings.UseTicks"/> is above 0.</summary>
        public readonly ItemSettings Settings;

        /// <summary>The server tick the request is handled on.</summary>
        public readonly uint Tick;

        /// <summary>Where to use it up at the end.</summary>
        public readonly IItemUses Inventory;

        public ItemUseStart(int clientId, IInventoryPlayer player, Guid character, Guid item, uint handle, int catalogIndex,
            ItemSettings settings, uint tick, IItemUses inventory)
        {
            ClientId = clientId;
            Player = player;
            Character = character;
            Item = item;
            Handle = handle;
            CatalogIndex = catalogIndex;
            Settings = settings;
            Tick = tick;
            Inventory = inventory;
        }
    }

    /// <summary>
    /// The survival feature's side of a timed use (ADR 023 S4). Server only, called on the main thread from the inventory
    /// server's request handling.
    /// </summary>
    public interface IItemUseHandler
    {
        /// <summary>
        /// Starts the use if it may (alive, nothing else in use, it would do something: D11) and uses up nothing. Answers
        /// <see cref="InventoryReply.UseStarted"/>, <see cref="InventoryReply.NothingToGain"/>, <see cref="InventoryReply.Busy"/>
        /// or <see cref="InventoryReply.Dead"/>; the client is told that answer.
        /// </summary>
        InventoryReply Begin(in ItemUseStart use);
    }

    /// <summary>The inventory server's side of a timed use: implemented by the match's inventory server.</summary>
    public interface IItemUses
    {
        /// <summary>
        /// The use ran its time: uses up one unit through the inventory's normal <c>Use</c> (journal reason <c>used</c>).
        /// False when it is no longer in this client's own backpack or worn, or the client's character is dead or in a
        /// trade's hand-over; then nothing happened and the effect must not be given.
        /// </summary>
        bool ConsumeForUse(int clientId, Guid item, int catalogIndex);
    }

    /// <summary>Where the survival feature plugs in (ADR 014 style).</summary>
    public static class ItemUses
    {
        /// <summary>
        /// Null = no survival feature: items with a use time are used up at once, as before ADR 023. An inventory server's
        /// own <c>UseHandler</c> comes first.
        /// </summary>
        public static IItemUseHandler Handler { get; set; }
    }
}
