using System;
using System.Text;

namespace Game.Api.Reports
{
    /// <summary>
    /// Takes out of a bug report what nobody should send (ADR 041): addresses, web addresses, e-mails, long random strings
    /// (tokens, tickets, ids), what stands behind "password=" or "password": and the user's name in a folder. The game
    /// cleans before it sends and the API cleans again, with this same file: backend/Api/Reports and
    /// client/Assets/Game/Scripts/Reports may differ only in the namespace (a test compares them). No regular expressions and
    /// no method that calls itself: what a player writes must not be able to make it slow or stop the API.
    /// </summary>
    public static class ReportCleaner
    {
        public const string Address = "[address]";
        public const string Mail = "[e-mail]";
        public const string Secret = "[secret]";
        public const string UserName = "[name]";

        private const int ShortestSecret = 20;
        private const int LongestFolder = 64;
        private const int LongestWord = 400;

        private static readonly string[] SecretWords = { "password", "passwd", "pwd", "token", "ticket", "secret", "authorization", "apikey", "api_key", "api-key" };
        private static readonly string[] UserFolders = { "users\\", "users/", "/home/" };

        // Ends of host names. Not the ones that are also file names here (sh, py, cs, zip).
        private static readonly string[] HostEnds =
        {
            "com", "net", "org", "io", "dev", "gg", "eu", "se", "app", "xyz", "info", "co", "uk", "de", "me", "tv", "online", "cloud", "site", "club",
            "games", "tech", "ai", "us", "ca", "nl", "fr", "dk", "fi", "no", "pl", "ru", "cn", "es", "ch", "at", "be", "biz", "local", "internal", "lan",
        };

        // "Motor.cs:120" is a place in a file, not a server with a port.
        private static readonly string[] FileEnds = { "cs", "js", "jslib", "cpp", "c", "h", "html", "shader", "hlsl", "json", "unity", "wasm" };

        public static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return "";
            }

            var clean = new StringBuilder(text.Length + 16);
            var i = 0;
            while (i < text.Length)
            {
                if (IsBreak(text[i]))
                {
                    clean.Append(text[i++]);
                    continue;
                }

                var end = i;
                while (end < text.Length && !IsBreak(text[end]))
                {
                    end++;
                }

                if (end - i > LongestWord)
                {
                    // Nobody writes this, and looking for addresses in it could take long.
                    clean.Append(Secret);
                    i = end;
                    continue;
                }

                i = Word(text, i, end, clean);
            }

            return clean.ToString();
        }

        /// <summary>Writes the word from <paramref name="start"/> to <paramref name="end"/>, cleaned. Returns where to go on.</summary>
        private static int Word(string text, int start, int end, StringBuilder clean)
        {
            // https://..., wss://..., file://...: everything up to the next space or quote goes, brackets and commas too.
            var scheme = text.IndexOf("://", start, end - start, StringComparison.Ordinal);
            if (scheme > start)
            {
                var from = scheme;
                while (from > start && (IsLetterOrDigit(text[from - 1]) || text[from - 1] == '+' || text[from - 1] == '-' || text[from - 1] == '.'))
                {
                    from--;
                }

                Pieces(text, start, from, clean);
                clean.Append(Address);
                return EndOfAddress(text, scheme);
            }

            // C:\Users\<name>\...: the name can have spaces, so it ends at the next slash and not with the word.
            foreach (var folder in UserFolders)
            {
                var at = text.IndexOf(folder, start, end - start, StringComparison.OrdinalIgnoreCase);
                if (at < 0)
                {
                    continue;
                }

                var name = at + folder.Length;
                var stop = name;
                while (stop < text.Length && stop - name < LongestFolder && text[stop] != '\\' && text[stop] != '/' && text[stop] != '\n' && text[stop] != '"')
                {
                    stop++;
                }

                if (stop >= text.Length || (text[stop] != '\\' && text[stop] != '/'))
                {
                    stop = Math.Max(name, end); // no slash behind it: the rest of this word
                }

                if (stop > name && text[name] != '[')
                {
                    Pieces(text, start, at, clean);
                    clean.Append(text, at, folder.Length).Append(UserName);
                    return stop;
                }
            }

            var mail = text.IndexOf('@', start, end - start);
            if (mail > start && mail < end - 1)
            {
                clean.Append(Mail);
                return end;
            }

            // password=..., token: ..., "password": "...", Bearer ...
            var mark = EndOfSecretWord(text, start, end);
            if (mark > 0)
            {
                clean.Append(text, start, mark - start);
                var value = mark;
                var quotes = 0;
                while (value < text.Length && IsBeforeValue(text[value]))
                {
                    quotes += IsQuote(text[value]) ? 1 : 0;
                    clean.Append(text[value++]);
                }

                // In quotes it may have spaces and brackets. Two quotes are an empty value, or belong to something else.
                if (quotes == 1 && IsQuote(text[value - 1]) && EndOfQuote(text, value) is var close && close > value)
                {
                    clean.Append(Secret);
                    return close;
                }

                var stop = value;
                while (stop < text.Length && !IsBreak(text[stop]))
                {
                    stop++;
                }

                if (Same(text, value, stop, "bearer"))
                {
                    return value; // "Authorization: Bearer abc": the secret is one word further
                }

                if (stop > value)
                {
                    clean.Append(Secret);
                }

                return stop;
            }

            Pieces(text, start, end, clean);
            return end;
        }

        /// <summary>Behind "password=" in a word, or behind the word "bearer"; else 0.</summary>
        private static int EndOfSecretWord(string text, int start, int end)
        {
            if (Same(text, start, end, "bearer"))
            {
                return end;
            }

            for (var i = start; i < end; i++)
            {
                if (text[i] != '=' && text[i] != ':')
                {
                    continue;
                }

                foreach (var word in SecretWords)
                {
                    var from = i - word.Length;
                    if (from >= start && Same(text, from, i, word))
                    {
                        return i + 1;
                    }
                }
            }

            // "password":"..." and password = ...: the sign stands behind a quote or a space.
            var last = end;
            while (last > start && text[last - 1] == '\\')
            {
                last--; // \"password\": \"...\"
            }

            foreach (var word in SecretWords)
            {
                if (last - word.Length < start || !Same(text, last - word.Length, last, word))
                {
                    continue;
                }

                var sign = last;
                while (sign < text.Length && (text[sign] == ' ' || text[sign] == '\t' || text[sign] == '\\' || IsQuote(text[sign])))
                {
                    sign++;
                }

                return sign < text.Length && (text[sign] == '=' || text[sign] == ':') ? sign + 1 : 0;
            }

            return 0;
        }

        private static bool IsQuote(char c) => c == '"' || c == '\'' || c == '`';

        /// <summary>What may stand between "password=" and the value, as in ":=" and "=>" too.</summary>
        private static bool IsBeforeValue(char c) => c == ' ' || c == '\t' || c == '\\' || c == '=' || c == ':' || c == '>' || IsQuote(c);

        /// <summary>The quote that ends what begins at <paramref name="from"/>, on the same line and not far away; else 0.</summary>
        private static int EndOfQuote(string text, int from)
        {
            var quote = text[from - 1];
            for (var i = from; i < text.Length && i - from <= LongestWord && text[i] != '\n'; i++)
            {
                if (text[i] == quote)
                {
                    return i;
                }
            }

            return 0;
        }

        /// <summary>A part of a word: first a whole base64 text, then what lies between other signs.</summary>
        private static void Pieces(string text, int start, int end, StringBuilder clean)
        {
            var i = start;
            while (i < end)
            {
                if (!IsHostSign(text[i]))
                {
                    clean.Append(text[i++]);
                    continue;
                }

                var stop = i;
                while (stop < end && (IsHostSign(text[stop]) || text[stop] == '+' || text[stop] == '/' || text[stop] == '='))
                {
                    stop++;
                }

                if (IsBase64(text, i, stop))
                {
                    clean.Append(Secret);
                    i = stop;
                    continue;
                }

                stop = i;
                while (stop < end && IsHostSign(text[stop]))
                {
                    stop++;
                }

                if (IsAddress(text, i, stop, out var from, out var to))
                {
                    Secrets(text, i, from, clean);
                    clean.Append(Address);
                    i = to;
                    // The path behind a host can say as much as the host.
                    if (i == stop && i < end && (text[i] == '/' || text[i] == '?'))
                    {
                        i = end;
                    }

                    continue;
                }

                Secrets(text, i, stop, clean);
                i = stop;
            }
        }

        private static int EndOfAddress(string text, int from)
        {
            while (from < text.Length && !char.IsWhiteSpace(text[from]) && text[from] != '"' && text[from] != '\'' && text[from] != '<' && text[from] != '>')
            {
                from++;
            }

            return from;
        }

        // ------------------------------------------------------------------ addresses

        /// <summary>Is there an address in this run of letters, digits and . : - _ ?</summary>
        private static bool IsAddress(string text, int start, int end, out int from, out int to)
        {
            if (IsAddress6(text, start, end))
            {
                from = start;
                to = end;
                return true;
            }

            if (IsHost(text, start, end))
            {
                from = start;
                to = end;
                return true;
            }

            return FindAddress4(text, start, end, '.', out from, out to) || FindAddress4(text, start, end, '-', out from, out to);
        }

        /// <summary>Four numbers up to 255 with the same sign between them, with or without a port. Also 1-2-3-4, as some host names write it.</summary>
        private static bool FindAddress4(string text, int start, int end, char between, out int from, out int to)
        {
            for (var i = start; i < end; i++)
            {
                if (!IsDigit(text[i]) || (i > start && IsLetterOrDigit(text[i - 1])))
                {
                    continue;
                }

                var at = i;
                var parts = 0;
                while (parts < 4)
                {
                    var number = 0;
                    var digits = 0;
                    while (at < end && IsDigit(text[at]) && digits < 4)
                    {
                        number = number * 10 + (text[at++] - '0');
                        digits++;
                    }

                    if (digits == 0 || digits > 3 || number > 255)
                    {
                        break;
                    }

                    parts++;
                    if (parts < 4)
                    {
                        if (at >= end || text[at] != between)
                        {
                            break;
                        }

                        at++;
                    }
                }

                if (parts < 4 || (at < end && IsLetterOrDigit(text[at])))
                {
                    continue;
                }

                if (at + 1 < end && text[at] == ':' && IsDigit(text[at + 1]))
                {
                    at++;
                    while (at < end && IsDigit(text[at]))
                    {
                        at++;
                    }
                }

                from = i;
                to = at;
                return true;
            }

            from = to = 0;
            return false;
        }

        /// <summary>IPv6, or a network card's address: only hexadecimal numbers of up to four digits. 12:34:56 is a time.</summary>
        private static bool IsAddress6(string text, int start, int end)
        {
            var colons = 0;
            var digits = 0;
            var any = false;
            var gap = false;
            for (var i = start; i < end; i++)
            {
                var c = text[i];
                if (c == ':')
                {
                    colons++;
                    gap |= i > start && text[i - 1] == ':';
                    digits = 0;
                }
                else if (IsHex(c))
                {
                    any = true;
                    if (++digits > 4)
                    {
                        return false;
                    }
                }
                else if (c == '.' && colons >= 2)
                {
                    digits = 0; // ::ffff:1.2.3.4
                }
                else
                {
                    return false;
                }
            }

            return any && (gap || colons >= 5);
        }

        private static bool IsHost(string text, int start, int end)
        {
            var port = -1;
            var stop = end;
            for (var i = start; i < end; i++)
            {
                if (text[i] == ':')
                {
                    stop = i;
                    port = i + 1;
                    break;
                }
            }

            while (stop > start && text[stop - 1] == '.')
            {
                stop--; // the full stop of a sentence
            }

            var dot = stop > start ? text.LastIndexOf('.', stop - 1, stop - start) : -1;
            if (dot <= start || dot == stop - 1)
            {
                return false;
            }

            var lower = true;
            var upper = true;
            for (var i = dot + 1; i < stop; i++)
            {
                lower &= text[i] >= 'a' && text[i] <= 'z';
                upper &= text[i] >= 'A' && text[i] <= 'Z';
            }

            // "Game.Net" and "System.IO" are code. A host name is written in one kind of letters.
            if ((lower || (upper && stop - dot > 3)) && IsOneOf(text, dot + 1, stop, HostEnds))
            {
                return true;
            }

            var number = 0;
            while (port > 0 && port + number < end && IsDigit(text[port + number]))
            {
                number++;
            }

            return lower && number >= 2 && number <= 5 && port + number == end && !IsOneOf(text, dot + 1, stop, FileEnds);
        }

        // ------------------------------------------------------------------ long random strings

        private static void Secrets(string text, int start, int end, StringBuilder clean)
        {
            var i = start;
            while (i < end)
            {
                var stop = i;
                while (stop < end && (IsLetterOrDigit(text[stop]) || text[stop] == '_' || text[stop] == '-'))
                {
                    stop++;
                }

                if (stop == i)
                {
                    clean.Append(text[i++]);
                    continue;
                }

                if (IsRandom(text, i, stop))
                {
                    clean.Append(Secret);
                }
                else
                {
                    clean.Append(text, i, stop - i);
                }

                i = stop;
            }
        }

        /// <summary>
        /// Tokens and ids against names: a random text mixes digits or capitals all over, a name has few of them
        /// ("FishNetPredictedMotor", "SM_Chr_Hunter_Male_01_LOD0").
        /// </summary>
        private static bool IsRandom(string text, int start, int end)
        {
            if (end - start < ShortestSecret)
            {
                return false;
            }

            Count(text, start, end, out var digits, out var capitals, out var small, out var hex, out var longest);
            if (digits >= 3 && (hex || longest >= 12))
            {
                return true;
            }

            var letters = capitals + small;
            return longest >= 12 && capitals * 10 >= letters * 3 && capitals * 10 <= letters * 7;
        }

        private static bool IsBase64(string text, int start, int end)
        {
            if (end - start < 40)
            {
                return false;
            }

            var signs = false;
            for (var i = start; i < end; i++)
            {
                if (text[i] == '.' || text[i] == ':')
                {
                    return false; // looked at in pieces
                }

                signs |= text[i] == '+' || text[i] == '/' || text[i] == '=';
            }

            Count(text, start, end, out var digits, out var capitals, out var small, out _, out _);
            var letters = capitals + small;
            return signs && digits >= 2 && capitals * 10 >= letters * 3 && capitals * 10 <= letters * 7;
        }

        private static void Count(string text, int start, int end, out int digits, out int capitals, out int small, out bool hex, out int longest)
        {
            digits = capitals = small = longest = 0;
            hex = true;
            var run = 0;
            for (var i = start; i < end; i++)
            {
                var c = text[i];
                if (!IsLetterOrDigit(c))
                {
                    run = 0;
                    hex &= c == '-';
                    continue;
                }

                longest = Math.Max(longest, ++run);
                hex &= IsHex(c);
                if (IsDigit(c))
                {
                    digits++;
                }
                else if (c <= 'Z')
                {
                    capitals++;
                }
                else
                {
                    small++;
                }
            }
        }

        // ------------------------------------------------------------------ letters

        /// <summary>What ends a word. Also every letter outside ASCII: some languages write a whole report without a space.</summary>
        private static bool IsBreak(char c) =>
            c <= ' ' || c > '~' || c == '"' || c == '\'' || c == '<' || c == '>' || c == '(' || c == ')' || c == '[' || c == ']'
            || c == '{' || c == '}' || c == '|' || c == ',' || c == ';' || c == '`';

        private static bool IsHostSign(char c) => IsLetterOrDigit(c) || c == '.' || c == ':' || c == '-' || c == '_';

        private static bool IsLetterOrDigit(char c) => IsDigit(c) || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

        private static bool IsDigit(char c) => c >= '0' && c <= '9';

        private static bool IsHex(char c) => IsDigit(c) || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

        private static bool Same(string text, int start, int end, string word) =>
            end - start == word.Length && string.Compare(text, start, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0;

        private static bool IsOneOf(string text, int start, int end, string[] words)
        {
            foreach (var word in words)
            {
                if (Same(text, start, end, word))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
