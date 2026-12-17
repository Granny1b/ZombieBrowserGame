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

        /// <summary>E.g. <c>2 h</c>; <c>ended</c> for 0.</summary>
        public static string Time(int minutes) => minutes <= 0 ? "ended"
            : minutes < 60 ? $"for {minutes} min"
            : minutes < 1440 ? $"for {(minutes / 60f).ToString("0.#", CultureInfo.InvariantCulture)} h"
            : $"for {(minutes / 1440f).ToString("0.#", CultureInfo.InvariantCulture)} days";
    }
}
