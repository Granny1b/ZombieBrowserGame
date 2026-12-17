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
    }
}
