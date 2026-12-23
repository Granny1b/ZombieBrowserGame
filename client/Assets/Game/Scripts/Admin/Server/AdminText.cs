using System.Globalization;
using System.Text;
using Game.Net;

namespace Game.Admin.Server
{
    /// <summary>Names and reasons come from players: nothing in them may look like another line or other words of the log.</summary>
    public static class AdminText
    {
        /// <summary>Without line ends, control characters and the marks that turn the direction of text.</summary>
        public static string Clean(string text, int most)
        {
            var clean = new StringBuilder();
            foreach (var c in text ?? string.Empty)
            {
                var kind = char.GetUnicodeCategory(c);
                var hidden = kind == UnicodeCategory.Control || kind == UnicodeCategory.Format ||
                             kind == UnicodeCategory.LineSeparator || kind == UnicodeCategory.ParagraphSeparator;
                clean.Append(hidden ? ' ' : c);
            }

            var result = clean.ToString().Trim();
            return result.Length <= most ? result : result.Substring(0, most).TrimEnd();
        }

        public static string Quote(string text, int most) =>
            "\"" + Clean(text, most).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        public static string Who(string name, System.Guid account) => $"{Quote(name, AdminCodec.MaxNameLength)} (account {account})";

        public static string Who(PlayerRecord player) => Who(player.Name, player.Account);

        /// <summary>
        /// Why the server asks somebody to look at a player (ADR 042), and the numbers it is about. Never more than that: each of
        /// these can also come from a bad connection, or from playing well.
        /// </summary>
        public static string Why(OddSigns signs, in ShooterNumbers n)
        {
            var why = new System.Collections.Generic.List<string>();
            if ((signs & OddSigns.WrongDirection) != 0) why.Add($"{n.WrongDirection} shots would have hit where it was not looking");
            if ((signs & OddSigns.NotFired) != 0) why.Add($"{n.NotFired} shots that its gun did not fire");
            if ((signs & OddSigns.LateView) != 0) why.Add($"{n.LateView} shots at where others were too long ago");
            if ((signs & OddSigns.Throttled) != 0) why.Add($"more movement than there was time for, during {n.Throttled / NetworkTimings.ServerTickRate} s");
            if ((signs & OddSigns.Headshots) != 0) why.Add($"{n.Headshots} of {n.PlayerHits} hits on players in the head");
            return $"{string.Join("; ", why)}. In the last 10 minutes at most: {n.Shots} shots, {n.Refused} refused, " +
                   $"{n.PlayerHits} hit players, {n.HitMetres} m away on average, {n.Kills} kills";
        }

        /// <summary>E.g. <c>2 h</c>; <c>ended</c> for 0.</summary>
        public static string Time(int minutes) => minutes <= 0 ? "ended"
            : minutes < 60 ? $"for {minutes} min"
            : minutes < 1440 ? $"for {(minutes / 60f).ToString("0.#", CultureInfo.InvariantCulture)} h"
            : $"for {(minutes / 1440f).ToString("0.#", CultureInfo.InvariantCulture)} days";
    }
}
