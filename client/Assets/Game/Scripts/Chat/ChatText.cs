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
            if (DrawsBadly(c))
            {
                return Kind.Nothing;
            }

            switch (CharUnicodeInfo.GetUnicodeCategory(c))
            {
                case UnicodeCategory.UppercaseLetter:
                case UnicodeCategory.LowercaseLetter:
                case UnicodeCategory.TitlecaseLetter:
                case UnicodeCategory.ModifierLetter:
                case UnicodeCategory.OtherLetter:
                case UnicodeCategory.DecimalDigitNumber:
                case UnicodeCategory.LetterNumber:
                case UnicodeCategory.OtherNumber:
                    return Kind.Letter;
                case UnicodeCategory.NonSpacingMark:
                case UnicodeCategory.SpacingCombiningMark:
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
                case UnicodeCategory.SpaceSeparator:
                case UnicodeCategory.LineSeparator:
                case UnicodeCategory.ParagraphSeparator:
                    return Kind.Space;
                case UnicodeCategory.Control:
                    return c == '\t' || c == '\n' || c == '\r' ? Kind.Space : Kind.Nothing;
                default:
                    return Kind.Nothing; // format, surrogate, private use, unassigned
            }
        }

        /// <summary>A letter, mark or sign by its category, but it draws nothing, or far more than one character.</summary>
        private static bool DrawsBadly(char c)
        {
            switch (c)
            {
                case '\u034F': // combining grapheme joiner
                case '\u115F': // Hangul fillers
                case '\u1160':
                case '\u3164':
                case '\uFFA0':
                case '\u17B4': // Khmer inherent vowels
                case '\u17B5':
                case '\u2800': // empty braille
                case '\uFDFD': // a whole sentence in one sign
                case '\uFFFC': // object placeholder
                case '\uFFFD': // what broken UTF-8 becomes
                    return true;
                default:
                    return c >= '\u180B' && c <= '\u180F' || c >= '\uFE00' && c <= '\uFE0F'; // variation selectors
            }
        }
    }
}
