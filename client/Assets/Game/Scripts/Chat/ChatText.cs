using System.Globalization;

namespace Game.Chat
{
    /// <summary>
    /// What may stand in a line (ADR 016 C5): characters that can be seen, single spaces between them, nothing before or
    /// after. Client and server use the same rules; only the server's result counts.
    /// </summary>
    public static class ChatText
    {
        private const int MaxMarks = 2;

        private enum Kind : byte
        {
            Nothing,
            Space,

            /// <summary>An accent on the letter before it.</summary>
            Mark,
            Letter,
            Sign,
        }

        /// <summary>Cleans the first <paramref name="length"/> characters in place and returns how many are left.</summary>
        public static int Clean(char[] text, int length)
        {
            var kept = 0;
            var marks = 0;
            var onLetter = false;
            var space = false;
            for (var i = 0; i < length; i++)
            {
                var c = text[i];
                var kind = KindOf(c);
                if (kind == Kind.Nothing)
                {
                    continue;
                }

                if (kind == Kind.Space)
                {
                    space = kept > 0;
                    onLetter = false;
                    continue;
                }

                if (kind == Kind.Mark)
                {
                    if (!onLetter || marks == MaxMarks)
                    {
                        continue;
                    }

                    marks++;
                }
                else
                {
                    onLetter = kind == Kind.Letter;
                    marks = 0;
                }

                if (space)
                {
                    text[kept++] = ' '; // never ahead of i: the space was a character too
                    space = false;
                }

                text[kept++] = c;
            }

            return kept;
        }

        private static Kind KindOf(char c)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (c == '\t' || c == '\n' || c == '\r' || c == '\u0085' || category == UnicodeCategory.SpaceSeparator ||
                category == UnicodeCategory.LineSeparator || category == UnicodeCategory.ParagraphSeparator)
            {
                return Kind.Space;
            }

            if (!IsKnown(c))
            {
                return Kind.Nothing;
            }

            switch (category)
            {
                case UnicodeCategory.UppercaseLetter:
                case UnicodeCategory.LowercaseLetter:
                case UnicodeCategory.TitlecaseLetter:
                case UnicodeCategory.ModifierLetter:
                case UnicodeCategory.OtherLetter:
                case UnicodeCategory.DecimalDigitNumber:
                case UnicodeCategory.OtherNumber:
                    return Kind.Letter;
                case UnicodeCategory.NonSpacingMark:
                    return Kind.Mark;
                case UnicodeCategory.ConnectorPunctuation:
                case UnicodeCategory.DashPunctuation:
                case UnicodeCategory.OpenPunctuation:
                case UnicodeCategory.ClosePunctuation:
                case UnicodeCategory.InitialQuotePunctuation:
                case UnicodeCategory.FinalQuotePunctuation:
                case UnicodeCategory.OtherPunctuation:
                case UnicodeCategory.MathSymbol:
                case UnicodeCategory.CurrencySymbol:
                case UnicodeCategory.ModifierSymbol:
                case UnicodeCategory.OtherSymbol:
                    return Kind.Sign;
                default:
                    return Kind.Nothing; // control, format, unassigned
            }
        }

        /// <summary>
        /// The blocks the game's font can draw in a browser, which has no other font to fall back on: Latin, Greek, Cyrillic and
        /// their signs. A list of what is allowed, because nobody can list all characters that draw nothing or too much.
        /// </summary>
        private static bool IsKnown(char c) =>
            c < '\u0250' ||
            c >= '\u0300' && c < '\u0530' && c != '\u034F' || // the one accent that draws nothing
            c >= '\u1E00' && c < '\u1F00' ||
            c >= '\u2010' && c < '\u2028' ||
            c >= '\u2030' && c < '\u203B' ||
            c >= '\u20A0' && c < '\u20C0' ||
            c == '\u2116' || c == '\u2122';
    }
}
