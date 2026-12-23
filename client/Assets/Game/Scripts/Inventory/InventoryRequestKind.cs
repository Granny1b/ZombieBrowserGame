namespace Game.Inventory
{
    /// <summary>
    /// The in-match inventory actions a client may *request* from the game server (roadmap Phase 4, ADR 007 I8).
    /// The server validates every request and applies it to its authoritative inventory state; the client never
    /// changes its own inventory. Persistent ownership changes are then committed through the API.
    /// </summary>
    public enum InventoryRequestKind : byte
    {
        Pickup = 0,
        Drop = 1,
        Move = 2,
        Split = 3,
        Use = 4,

        /// <summary>Show what a body or crate in reach holds, or at a chest the own stash, and keep showing it until it is closed or out of reach.</summary>
        Open = 5,
        Close = 6,

        // ---- Trade between players (ADR 021). Only in a safe zone, and only where the server can save it.

        /// <summary>Ask the player with this client id (<see cref="InventoryRequest.Handle"/>) to trade.</summary>
        TradeAsk = 7,

        /// <summary>Answer the question of this client id; <see cref="InventoryRequest.Amount"/> is a <see cref="TradeAnswer"/>.</summary>
        TradeAnswer = 8,

        /// <summary>Put a whole stack of the own backpack on the table (its handle).</summary>
        TradeOffer = 9,

        /// <summary>Take an own item off the table again.</summary>
        TradeTakeBack = 10,

        /// <summary>Agree to the offer with this number (<see cref="InventoryRequest.Handle"/>), exactly as it was shown.</summary>
        TradeConfirm = 11,

        /// <summary>End the trade, or take back the own question.</summary>
        TradeCancel = 12,

        // ---- Parts of weapons (ADR 034). Appended: the numbers are on the wire.

        /// <summary>Put the part with this handle on the own weapon <see cref="InventoryRequest.Weapon"/>.</summary>
        Fit = 13,

        /// <summary>Take the part in <see cref="InventoryRequest.Slot"/> (a place of <see cref="WeaponParts"/>) off this weapon.</summary>
        Unfit = 14,
    }

    /// <summary>The container a <see cref="InventoryRequestKind.Move"/> puts an item in, as the client names it.</summary>
    public enum InventoryPlace : byte
    {
        Equipment = 0,
        Backpack = 1,

        /// <summary>The one body, crate or stash the player has open.</summary>
        Open = 2,
    }

    /// <summary>
    /// The server's answer to a request: <see cref="InventoryError"/> with the same numbers, and what only the match knows.
    /// </summary>
    public enum InventoryReply : byte
    {
        Done = 0,

        /// <summary>Everything below is an <see cref="InventoryError"/>.</summary>
        FirstMatchReply = 64,

        TooFar = FirstMatchReply,
        Dead,
        TooFast,
        NotOpen,
        BadRequest,

        /// <summary>The stash opens only there.</summary>
        NotInSafeZone,

        /// <summary>The server cannot save right now, so it does not let anybody believe a thing is safe in there.</summary>
        StashClosed,

        /// <summary>Trading is off here: the server cannot save it right now, or its API does not know trades yet.</summary>
        TradeOff,

        /// <summary>One of the two is already trading or asking, or has been asked.</summary>
        TradeBusy,

        /// <summary>Not both in a safe zone and close together.</summary>
        TradeNotTogether,

        /// <summary>Asked again too soon after a "no", or shut out.</summary>
        TradeWait,

        /// <summary>The offer has changed since: look again.</summary>
        TradeChanged,

        /// <summary>No more items on one side.</summary>
        TradeFull,

        // ---- Timed use (ADR 023 S4). Appended: the numbers are on the wire.

        /// <summary>The use runs; the item is used up at its end, unless something cancels it.</summary>
        UseStarted,

        /// <summary>It would do nothing now (D11): it is kept.</summary>
        NothingToGain,

        /// <summary>Another use is running.</summary>
        Busy,

        // ---- Parts of weapons (ADR 034).

        /// <summary>The weapon in the hands is being reloaded, drawn or fired: first finish that.</summary>
        WeaponBusy,

        /// <summary>The server cannot save parts right now, or its API does not know them yet.</summary>
        PartsOff,
    }
}
