using System;
using System.Globalization;
using Game.Inventory;

namespace Game.Trade.UI
{
    /// <summary>Everything the trade says to the player, in plain words (ADR 021).</summary>
    public static class TradeWords
    {
        public const string Title = "Trading with ";
        public const string YourBackpack = "YOUR BACKPACK  (click to offer)";
        public const string YouGive = "YOU GIVE  (click to take back)";
        public const string Gives = " GIVES";
        public const string Confirm = "Confirm";
        public const string Confirmed = "Confirmed";
        public const string Cancel = "Cancel  [Esc]";
        public const string Over = "This trade is over.";
        public const string BackToTheGame = "Esc: back to the game";
        public const string New = "NEW  ";
        public const string Nothing = "Nothing";

        /// <summary>When it is not certain whom something is about: no name is better than a wrong one.</summary>
        public const string Somebody = "The other player";

        /// <summary>The backpack list when it is longer than the panel.</summary>
        public static string BackpackPage(int first, int shown, int count) =>
            count <= shown ? YourBackpack : $"YOUR BACKPACK  {first + 1}-{Math.Min(first + shown, count)} of {count}  (wheel to scroll)";

        public static string Prompt(string name) => "[F]  Trade with " + name;

        public static string Question(string name) =>
            name + " wants to trade with you.\n[Y] or [9] Yes     [N] or [0] No     [Shift + N] Not this player again";

        public static string Asking(string name) => "You asked " + name + " to trade. Waiting for an answer...";

        public static string NameOf(string name, int clientId) =>
            string.IsNullOrWhiteSpace(name) ? "Player " + clientId.ToString(CultureInfo.InvariantCulture) : name;

        /// <summary>The line under the title.</summary>
        public static string State(in TradeShown shown, string partner)
        {
            if (shown.Carrying)
            {
                return "Both agreed. Handing it over...";
            }

            if (shown.MineConfirmed && shown.TheirsConfirmed)
            {
                return "Both agreed.";
            }

            if (shown.MineConfirmed)
            {
                return "You agreed. Waiting for " + partner + ".";
            }

            if (shown.TheirsConfirmed)
            {
                return partner + " agreed to exactly this. Look it over and confirm.";
            }

            return shown.Changed
                ? "Something changed. Look it over before you confirm."
                : "Put things on the table, then confirm. Both must agree to the same offer.";
        }

        /// <summary>A short notice when a trade, question or attempt ended. Empty = nothing to say.</summary>
        public static string Ended(TradeEnd end, bool theirs, string partner) => end switch
        {
            TradeEnd.Done => "Trade done.",
            TradeEnd.Declined => "No trade.",
            TradeEnd.CancelledByMe => "You cancelled the trade.",
            TradeEnd.CancelledByOther => partner + " cancelled the trade.",
            TradeEnd.NotTogether => "Trade cancelled: both must stay in the safe zone, close together.",
            TradeEnd.Gone => "Trade cancelled: the other player is gone.",
            TradeEnd.Idle => "Trade cancelled: nobody did anything for a long time.",
            TradeEnd.NotSaving => "Trade cancelled: the server cannot save right now. Nothing changed hands.",
            TradeEnd.NoTick => "It could not be handed over in time. Nothing changed hands: confirm again.",
            TradeEnd.Changed => "Something changed at the last moment. Nothing changed hands: look again and confirm again.",
            TradeEnd.NoRoom => (theirs ? partner + "'s backpack" : "Your backpack") + " has no room for it. Nothing changed hands.",
            TradeEnd.TooHeavy => (theirs ? partner : "You") + " could not carry that much. Nothing changed hands.",
            TradeEnd.Busy => partner + " is trading with somebody else now.",
            TradeEnd.NoAnswer => "No answer.",
            _ => string.Empty,
        };

        /// <summary>Why a request was refused. Empty = nothing worth saying.</summary>
        public static string Refused(InventoryReply reply) => reply switch
        {
            InventoryReply.TradeOff => "Trading is not possible on this server right now.",
            InventoryReply.TradeBusy => "One of you is already trading or asking somebody.",
            InventoryReply.TradeNotTogether => "Trading only works in a safe zone, close together.",
            InventoryReply.TradeWait => "You cannot ask this player again yet.",
            InventoryReply.TradeFull => "No more than " + TradeRules.MaxOffers + " things on one side.",
            InventoryReply.TradeChanged => "The offer changed. Look again.",
            _ => string.Empty,
        };

        /// <summary>One item on the table.</summary>
        public static string Item(ItemContent content, int item, int quantity, int durability, int rounds, int ammo,
            WeaponParts parts = default)
        {
            if (content == null || !content.Catalog.IsItem(item))
            {
                return "Unknown thing";
            }

            var settings = content.Catalog[item];
            var line = content.NameOf(item);
            if (quantity != 1)
            {
                line += "  x" + quantity.ToString(CultureInfo.InvariantCulture);
            }

            if (settings.MagazineSize > 0)
            {
                line += "  " + rounds.ToString(CultureInfo.InvariantCulture) + "/" + content.Catalog.MagazineSize(item, parts).ToString(CultureInfo.InvariantCulture) +
                        (rounds > 0 && ammo >= 0 && content.Catalog.IsItem(ammo) ? " " + content.NameOf(ammo) : string.Empty);
            }

            for (var place = 0; place < WeaponParts.Places; place++)
            {
                var part = content.Catalog.PartItem(parts[place]);
                line += part >= 0 ? "  + " + content.NameOf(part) : string.Empty;
            }

            if (settings.MaxDurability > 0)
            {
                line += "  condition " + durability.ToString(CultureInfo.InvariantCulture) + "/" +
                        settings.MaxDurability.ToString(CultureInfo.InvariantCulture);
            }

            return line;
        }
    }

    /// <summary>What the screen shows of a <see cref="TradeView"/>, for the words.</summary>
    public struct TradeShown
    {
        public bool MineConfirmed;
        public bool TheirsConfirmed;
        public bool Carrying;

        /// <summary>The other side changed since the player last looked.</summary>
        public bool Changed;
    }
}
