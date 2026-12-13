namespace Game.Inventory
{
    /// <summary>
    /// The in-match inventory actions a client may *request* from the game server (roadmap Phase 4).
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
    }
}
