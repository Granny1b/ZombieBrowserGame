using System;

namespace Game.Chat
{
    /// <summary>How the client's lines reach the server.</summary>
    public interface IChatLink
    {
        /// <summary>The number the server knows this client by on this connection; -1 without one.</summary>
        int ClientId { get; }

        /// <summary>False: there is no connection. The message is a reused buffer.</summary>
        bool Send(ChatMessage message);
    }

    public struct ChatEntry
    {
        /// <summary>Not None: the game talks to this player only, and nothing but <see cref="At"/> is set.</summary>
        public ChatNotice Notice;

        public ChatChannel Channel;
        public int Writer;

        /// <summary>As it was when the line came: the id may belong to somebody else later. Null = not known yet.</summary>
        public string Name;

        public string Text;

        /// <summary>When it came, in the seconds given to <see cref="ClientChat.Apply"/>.</summary>
        public double At;
    }

    public enum ChatSendResult : byte
    {
        Sent = 0,
        Empty = 1,
        TooFast = 2,
        Offline = 3,
    }

    /// <summary>The client's copy of the chat, the only thing a screen reads. Keeps the last <see cref="Kept"/> lines.</summary>
    public sealed class ClientChat
    {
        public const int Kept = 50;

        public static readonly ClientChat Local = new ClientChat();

        private readonly ChatEntry[] _entries = new ChatEntry[Kept];
        private readonly ChatMessage _out = new ChatMessage();
        private ChatLimiter _limit;
        private int _partyLines;

        public IChatLink Link;

        /// <summary>Lines of this writer are the player's own; -1 = not connected.</summary>
        public int OwnId => Link?.ClientId ?? -1;

        public int Count { get; private set; }

        /// <summary>Changes with every new line and name.</summary>
        public int Version { get; private set; }

        /// <summary>The oldest is 0.</summary>
        public ref readonly ChatEntry this[int index]
        {
            get
            {
                if (index < 0 || index >= Count)
                {
                    throw new ArgumentOutOfRangeException(nameof(index));
                }

                return ref _entries[index];
            }
        }

        /// <summary>Sends a line, cut to the limit. It appears when the server sends it back.</summary>
        public ChatSendResult Send(ChatChannel channel, string text, double now)
        {
            var clean = (text ?? string.Empty).ToCharArray();
            var length = ChatText.Clean(clean, clean.Length);
            if (length > ChatRules.MaxCharacters)
            {
                length = ChatText.Clean(clean, ChatRules.MaxCharacters); // again: the cut may be right after a space
            }

            if (length == 0)
            {
                return ChatSendResult.Empty;
            }

            if (Link == null)
            {
                return ChatSendResult.Offline;
            }

            var limit = _limit;
            if (!limit.TryTake(now))
            {
                return ChatSendResult.TooFast;
            }

            _out.Channel = channel;
            _out.Length = length;
            Array.Copy(clean, _out.Text, length);
            if (!Link.Send(_out))
            {
                return ChatSendResult.Offline;
            }

            _limit = limit;
            return ChatSendResult.Sent;
        }

        /// <param name="name">The writer's name, null when it is not known yet (<see cref="FindNames"/>).</param>
        public void Apply(ChatMessage message, string name, double now)
        {
            if (message.Notice != ChatNotice.None)
            {
                Tell(message.Notice, now);
            }
            else if (ChatRules.IsKnown(message.Channel) && message.Length > 0)
            {
                Add(new ChatEntry { Channel = message.Channel, Writer = message.Writer, Name = name, Text = message.TextString(), At = now });
            }
        }

        /// <summary>
        /// A full chat forgets its oldest line. Party lines stay longer, up to half of the place: whoever writes to everybody
        /// all the time must not push them out.
        /// </summary>
        private void Add(in ChatEntry entry)
        {
            if (Count == Kept)
            {
                var oldest = 0;
                while (_partyLines <= Kept / 2 && IsParty(_entries[oldest]))
                {
                    oldest++;
                }

                _partyLines -= IsParty(_entries[oldest]) ? 1 : 0;
                Count--;
                Array.Copy(_entries, oldest + 1, _entries, oldest, Count - oldest);
            }

            _entries[Count++] = entry;
            _partyLines += IsParty(entry) ? 1 : 0;
            Version++;
        }

        private static bool IsParty(in ChatEntry entry) => entry.Notice == ChatNotice.None && entry.Channel == ChatChannel.Party;

        /// <summary>The game says something to this player only. The same thing again does not take another line.</summary>
        public void Tell(ChatNotice notice, double now)
        {
            if (Count > 0 && _entries[Count - 1].Notice == notice)
            {
                _entries[Count - 1].At = now;
                Version++;
            }
            else
            {
                Add(new ChatEntry { Notice = notice, Writer = -1, At = now });
            }
        }

        /// <summary>The names changed: fills in those that were missing, and leaves the others as they were.</summary>
        public void FindNames(Func<int, string> nameOf)
        {
            for (var i = 0; i < Count; i++)
            {
                ref var entry = ref _entries[i];
                if (entry.Notice == ChatNotice.None && entry.Name == null && nameOf(entry.Writer) is { } name)
                {
                    entry.Name = name;
                    Version++;
                }
            }
        }

        /// <summary>A new connection starts empty.</summary>
        public void Clear()
        {
            Array.Clear(_entries, 0, Kept);
            Count = _partyLines = 0;
            _limit = default;
            Version++;
        }
    }
}
