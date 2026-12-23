using System;
using System.Text;
using UnityEngine;

namespace Game.Core
{
    /// <summary>
    /// The last lines of this client's log, for a bug report (ADR 041). They are in memory only. Each line is cleaned before it
    /// is kept, so what must not leave this computer is not in here to begin with. A line that comes again and again counts up
    /// and does not push the others out.
    /// </summary>
    public sealed class LogRing
    {
        public const int Lines = 200;

        private const int LongestLine = 400;
        private const int LongestRead = 2000; // so much of a message is looked at
        private const int StackLines = 4;
        private const int LooksBack = 8; // errors of every frame come in turns

        private struct Line
        {
            public float At;
            public LogType Type;
            public int Print;
            public string Text;
            public int Times;
        }

        private readonly Func<string, string> _clean;
        private readonly Line[] _lines = new Line[Lines];
        private int _next;
        private int _count;

        /// <param name="clean">Takes addresses and secrets out of a text.</param>
        public LogRing(Func<string, string> clean) => _clean = clean ?? throw new ArgumentNullException(nameof(clean));

        /// <summary>Null on servers and bots.</summary>
        public static LogRing Active { get; private set; }

        /// <summary>From now on every line of the log is kept, until the next call.</summary>
        public static void Listen(LogRing ring)
        {
            Application.logMessageReceived -= OnMessage;
            Active = ring;
            if (ring != null)
            {
                Application.logMessageReceived += OnMessage;
            }
        }

        private static void OnMessage(string message, string stack, LogType type) =>
            Active?.Add(message, stack, type, Time.realtimeSinceStartup);

        public void Add(string message, string stack, LogType type, float at)
        {
            message ??= string.Empty;
            var print = message.GetHashCode() ^ message.Length;
            for (var back = 1; back <= Math.Min(LooksBack, _count); back++)
            {
                ref var before = ref _lines[(_next - back + Lines) % Lines];
                if (before.Print == print && before.Type == type)
                {
                    before.Times++;
                    return;
                }
            }

            var text = Short(message);
            if (type == LogType.Exception || type == LogType.Error || type == LogType.Assert)
            {
                text += Top(stack);
            }

            _lines[_next] = new Line { At = at, Type = type, Print = print, Text = text, Times = 1 };
            _next = (_next + 1) % Lines;
            _count = Math.Min(_count + 1, Lines);
        }

        /// <summary>The newest lines that fit, the oldest first.</summary>
        public string Text(int most)
        {
            var from = _count;
            var texts = new string[_count];
            var length = 0;
            for (var back = 1; back <= _count; back++)
            {
                var line = _lines[(_next - back + Lines) % Lines];
                var text = FormattableString.Invariant($"{line.At:0.0} {Sign(line.Type)}{line.Text}{(line.Times > 1 ? $" (x{line.Times})" : string.Empty)}\n");
                if (length + text.Length > most)
                {
                    break;
                }

                length += text.Length;
                texts[--from] = text;
            }

            return string.Concat(new ArraySegment<string>(texts, from, _count - from));
        }

        private static string Sign(LogType type) =>
            type == LogType.Log ? string.Empty : type == LogType.Warning ? "WARNING " : type == LogType.Exception ? "EXCEPTION " : "ERROR ";

        /// <summary>
        /// Clean first and cut then: half a secret would not look like one any more. What is too long to look at ends at a
        /// space for the same reason.
        /// </summary>
        private string Short(string text)
        {
            if (text.Length > LongestRead)
            {
                var end = LongestRead;
                while (end > 0 && !char.IsWhiteSpace(text[end]))
                {
                    end--;
                }

                text = text.Substring(0, end);
            }

            text = OneLine(_clean(text)).Trim();
            return text.Length <= LongestLine ? text : text.Substring(0, char.IsHighSurrogate(text[LongestLine - 1]) ? LongestLine - 1 : LongestLine) + "...";
        }

        private string Top(string stack)
        {
            var text = new StringBuilder();
            var from = 0;
            for (var i = 0; i < StackLines && !string.IsNullOrEmpty(stack) && from < stack.Length; i++)
            {
                var end = stack.IndexOf('\n', from);
                end = end < 0 ? stack.Length : end;
                var line = Short(stack.Substring(from, end - from));
                text.Append(line.Length > 0 ? "\n    " + line : string.Empty);
                from = end + 1;
            }

            return text.ToString();
        }

        private static string OneLine(string text)
        {
            var plain = new StringBuilder(text.Length);
            foreach (var c in text)
            {
                plain.Append(char.IsControl(c) ? ' ' : c);
            }

            return plain.ToString();
        }
    }
}
