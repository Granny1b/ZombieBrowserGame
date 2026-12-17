using System;

namespace Game.Chat
{
    /// <summary>Who reads a line (ADR 016 C2). Sent as a byte: append only.</summary>
    public enum ChatChannel : byte
    {
        /// <summary>Everybody on the server.</summary>
        All = 0,

        /// <summary>Living players within <see cref="ChatRules.NearMetres"/>.</summary>
        Near = 1,

        /// <summary>The writer's party.</summary>
        Party = 2,
    }

    /// <summary>The server's answer to a writer whose line went nowhere. Sent as a byte: append only.</summary>
    public enum ChatNotice : byte
    {
        None = 0,
        TooFast = 1,
        Muted = 2,
        NoParty = 3,

        /// <summary>Near needs a living body.</summary>
        NoBody = 4,

        /// <summary>Never sent: the server cuts the connection of a client that goes on far over the limit.</summary>
        Flooding = 5,

        /// <summary>Never sent: the client itself says that a line did not leave it.</summary>
        NotSent = 6,
    }

    public static class ChatRules
    {
        /// <summary>Raise it with every change of the wire or of what a client may send: it is a part of the join hash.</summary>
        public const uint Version = 1u;

        /// <summary>UTF-16 units, which is what a text field counts. Every kept character is one unit.</summary>
        public const int MaxCharacters = 120;

        /// <summary>A kept character is at most three bytes of UTF-8.</summary>
        public const int MaxBytes = MaxCharacters * 3;

        public const double SecondsPerLine = 1d;

        /// <summary>Lines in hand after a pause.</summary>
        public const int Burst = 5;

        public const float NearMetres = 60f;

        public const int Channels = 3;

        public static bool IsKnown(ChatChannel channel) => (int)channel < Channels;
    }

    /// <summary>One message in either direction, a reused buffer: use it at once.</summary>
    public sealed class ChatMessage
    {
        /// <summary>May be a channel this build does not know; ask <see cref="ChatRules.IsKnown"/>.</summary>
        public ChatChannel Channel;

        /// <summary>Server -> writer: not a line but an answer; nothing else counts then.</summary>
        public ChatNotice Notice;

        /// <summary>Server -> client: the client that wrote it. Never read from a client.</summary>
        public int Writer;

        /// <summary>The first <see cref="Length"/> characters count. Room for all that a readable message decodes to.</summary>
        public readonly char[] Text = new char[ChatRules.MaxBytes];

        public int Length;

        public void SetText(string text)
        {
            Length = Math.Min(text.Length, Text.Length);
            text.CopyTo(0, Text, 0, Length);
        }

        public string TextString() => new string(Text, 0, Length);
    }
}
