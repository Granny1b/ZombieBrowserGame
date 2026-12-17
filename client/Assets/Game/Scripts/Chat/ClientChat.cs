using System;

namespace Game.Chat
{
    /// <summary>How the client's lines reach the server.</summary>
    public interface IChatLink
    {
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
        private int _first;

        public IChatLink Link;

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

                return ref _entries[(_first + index) % Kept];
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
                Add(new ChatEntry { Notice = message.Notice, Writer = -1, At = now });
            }
            else if (ChatRules.IsKnown(message.Channel) && message.Length > 0)
            {
                Add(new ChatEntry { Channel = message.Channel, Writer = message.Writer, Name = name, Text = message.TextString(), At = now });
            }
        }

        private void Add(in ChatEntry entry)
        {
            _entries[(_first + Count) % Kept] = entry;
            if (Count < Kept)
            {
                Count++;
            }
            else
            {
                _first = (_first + 1) % Kept;
            }

            Version++;
        }

        /// <summary>The names changed: fills in those that were missing, and leaves the others as they were.</summary>
        public void FindNames(Func<int, string> nameOf)
        {
            for (var i = 0; i < Count; i++)
            {
                ref var entry = ref _entries[(_first + i) % Kept];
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
            _first = Count = 0;
            _limit = default;
            Version++;
        }
    }
}
