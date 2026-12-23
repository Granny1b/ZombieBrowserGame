using System.Collections.Generic;

namespace Game.Inventory
{
    /// <summary>The limits of a trade between two players (ADR 021), the same on server and client.</summary>
    public static class TradeRules
    {
        /// <summary>Whole stacks from the backpack, at most this many on each side (Q1).</summary>
        public const int MaxOffers = 12;

        /// <summary>Both in a safe zone and at most this far apart, the whole time (Q3).</summary>
        public const float Metres = 5f;

        /// <summary>How long a question waits for an answer.</summary>
        public const float QuestionSeconds = 20f;

        /// <summary>After a "no" or no answer the same player cannot be asked again for this long.</summary>
        public const float PauseSeconds = 30f;

        /// <summary>After taking back one's own question, the same player cannot be asked again for this long.</summary>
        public const float AskAgainSeconds = 5f;

        /// <summary>Both confirmed, but the hand-over cannot start (a request still waits for its tick): confirm again after this.</summary>
        public const float StartSeconds = 5f;

        /// <summary>A trade without any input of either player for this long ends.</summary>
        public const float IdleSeconds = 180f;

        /// <summary>Both confirmed: this long for both input ticks to come (T4), else the confirmations are void.</summary>
        public const float AttemptSeconds = 2f;

        /// <summary>The client's confirm button stays off this long after a change (comfort only; the number protects).</summary>
        public const float ConfirmDelaySeconds = 1.5f;
    }

    /// <summary>The trade requests of <see cref="InventoryRequest"/>: what <see cref="InventoryRequest.Amount"/> means in an answer.</summary>
    public enum TradeAnswer : byte
    {
        No = 0,
        Yes = 1,

        /// <summary>No, and this player may not ask again until it leaves.</summary>
        ShutOut = 2,
    }

    /// <summary>Why the last trade, or the last attempt to carry it out, ended. Shown once.</summary>
    public enum TradeEnd : byte
    {
        None = 0,
        Done,

        /// <summary>The other one said no, or cancelled the question. Asking the same one again waits a while.</summary>
        Declined,

        CancelledByMe,
        CancelledByOther,

        /// <summary>One of the two is no longer in the safe zone, or they are too far apart.</summary>
        NotTogether,

        /// <summary>One of the two died or left.</summary>
        Gone,

        /// <summary>Nobody did anything for a long time.</summary>
        Idle,

        /// <summary>The server cannot save right now; nothing changed.</summary>
        NotSaving,

        /// <summary>Both had confirmed, but it could not be carried out in time: confirm again.</summary>
        NoTick,

        /// <summary>Both had confirmed, but something changed at the last moment: look again and confirm again.</summary>
        Changed,

        /// <summary>My backpack has no room or would be too heavy (or the other one's, see <see cref="TradeView.EndedTheirs"/>).</summary>
        NoRoom,
        TooHeavy,

        /// <summary>The other one started a trade with somebody else.</summary>
        Busy,

        /// <summary>The other one did not answer in time. Asking again is fine at once: maybe they did not see it.</summary>
        NoAnswer,
    }

    public static class TradeRequests
    {
        /// <summary>The kinds of ADR 021, between other kinds on the wire.</summary>
        public static bool IsTrade(this InventoryRequestKind kind) =>
            kind >= InventoryRequestKind.TradeAsk && kind <= InventoryRequestKind.TradeCancel;
    }

    /// <summary>One item on the other player's side, exactly as the server will hand it over.</summary>
    public struct TradeItem
    {
        public int Item;
        public int Quantity;
        public int Durability;
        public int LoadedRounds;

        /// <summary>The kind of the rounds in it; -1 when it holds none.</summary>
        public int LoadedAmmo;

        /// <summary>A weapon's parts (ADR 034).</summary>
        public WeaponParts Parts;
    }

    /// <summary>The trade as one client sees it. Sent whole whenever it changed.</summary>
    public sealed class TradeView
    {
        /// <summary>Who asks this player to trade (client id), -1 = nobody.</summary>
        public int AskedBy = -1;

        /// <summary>Whom this player asked (client id), -1 = nobody.</summary>
        public int Asking = -1;

        /// <summary>The other player of the trade (client id), -1 = no trade.</summary>
        public int Partner = -1;

        /// <summary>
        /// The number of the offer as it is now. A confirmation names it; every change of either side raises it and voids
        /// both confirmations (ADR 021 T2).
        /// </summary>
        public uint Number;

        public bool MineConfirmed;
        public bool TheirsConfirmed;

        /// <summary>Both confirmed and the server is carrying it out: nothing can be changed now.</summary>
        public bool Carrying;

        /// <summary>The handles of the own items on the table.</summary>
        public readonly List<uint> Mine = new List<uint>();

        public readonly List<TradeItem> Theirs = new List<TradeItem>();

        /// <summary>What ended the last trade or attempt, once.</summary>
        public TradeEnd Ended;

        /// <summary>With <see cref="TradeEnd.NoRoom"/> and <see cref="TradeEnd.TooHeavy"/>: it was the other one's backpack.</summary>
        public bool EndedTheirs;

        public bool IsTrading => Partner >= 0;

        public void Clear()
        {
            AskedBy = Asking = Partner = -1;
            Number = 0u;
            MineConfirmed = TheirsConfirmed = Carrying = EndedTheirs = false;
            Ended = TradeEnd.None;
            Mine.Clear();
            Theirs.Clear();
        }

        public void CopyFrom(TradeView other)
        {
            AskedBy = other.AskedBy;
            Asking = other.Asking;
            Partner = other.Partner;
            Number = other.Number;
            MineConfirmed = other.MineConfirmed;
            TheirsConfirmed = other.TheirsConfirmed;
            Carrying = other.Carrying;
            Ended = other.Ended;
            EndedTheirs = other.EndedTheirs;
            Mine.Clear();
            Mine.AddRange(other.Mine);
            Theirs.Clear();
            Theirs.AddRange(other.Theirs);
        }
    }

    /// <summary>Finds another player to trade with (client only); the netcode adapter sets it.</summary>
    public interface ITradePartners
    {
        /// <summary>The nearest other living player within <paramref name="metres"/> of these feet, as its client id.</summary>
        bool TryFindNearest(UnityEngine.Vector3 feet, float metres, out int clientId, out float distance);
    }

    public static class TradePartners
    {
        /// <summary>Null = nobody to trade with (no netcode, a server).</summary>
        public static ITradePartners Finder { get; set; }
    }
}
