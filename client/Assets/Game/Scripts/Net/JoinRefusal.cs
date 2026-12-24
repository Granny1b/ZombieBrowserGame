namespace Game.Net
{
    /// <summary>
    /// Why a server sends a client away (ADR 011 S4). On the wire as a byte: append only, and an unknown one means
    /// <see cref="NotReady"/>.
    /// </summary>
    public enum JoinRefusal : byte
    {
        None = 0,

        /// <summary>This server saves characters and the client brought no ticket.</summary>
        LoginNeeded = 1,

        /// <summary>The server cannot let anybody in right now. Trying again later helps.</summary>
        NotReady = 2,

        /// <summary>The ticket is too old or was used. A new one helps.</summary>
        TicketRefused = 3,

        /// <summary>A character of this account is still in a world. Waiting helps.</summary>
        InWorld = 4,

        Banned = 5,

        /// <summary>The character owns something this server does not know.</summary>
        UnknownItems = 6,

        /// <summary>Client and server are not the same build: the page has to be loaded again.</summary>
        OtherVersion = 7,

        /// <summary>The same character plays from another window now.</summary>
        TakenOver = 8,

        /// <summary>An admin sent the player out (ADR 017). It may come back, but not by itself.</summary>
        Kicked = 9,

        /// <summary>Every place is taken (ADR 036). Trying again later helps.</summary>
        ServerFull = 10,

        /// <summary>An admin lets the server start again (ADR 045): it is back in a moment, perhaps with other weapon numbers.</summary>
        Restarting = 11,
    }

    public static class JoinRefusals
    {
        /// <summary>Whether to come back without asking the player.</summary>
        public static bool TryAgain(this JoinRefusal why) =>
            why == JoinRefusal.None || why == JoinRefusal.NotReady || why == JoinRefusal.TicketRefused || why > JoinRefusal.Kicked;
    }
}
