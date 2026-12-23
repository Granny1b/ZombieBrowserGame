using System;
using System.Collections.Generic;

namespace Game.Chat.Server
{
    /// <summary>Who may write, and who reads it (ADR 016). No text is kept, and a line allocates nothing.</summary>
    public sealed class ChatServer : IChatServer
    {
        /// <summary>One more than a client allows itself: its lines may arrive closer together than they were sent.</summary>
        private const int Burst = ChatRules.Burst + 1;

        // Our own client holds itself to the limit, so whoever comes near this is not our client.
        private const int FloodBurst = 40;
        private const double FloodSeconds = 0.5d;

        private const double SecondsPerAnswer = 1d;
        private const int TidyAt = 128;

        private struct Writer
        {
            public ChatLimiter Limit;
            public ChatLimiter Refusals;
            public double NextAnswer;
        }

        // By account: a new connection or another character does not refill it (C7).
        private readonly Dictionary<Guid, Writer> _writers = new Dictionary<Guid, Writer>();
        private readonly List<Guid> _done = new List<Guid>();
        private ChatStats _stats;
        private int _tidyAt = TidyAt;

        public ChatStats Stats => _stats;

        internal int RememberedWriters => _writers.Count;

        public ChatNotice Receive(int clientId, ChatMessage message, IChatPeople people, double now, List<int> readers)
        {
            readers.Clear();
            if (!people.TryGetWriter(clientId, out var account, out var muted))
            {
                _stats.Broken++;
                return ChatNotice.None;
            }

            _writers.TryGetValue(account, out var writer);
            var notice = Judge(clientId, message, people, muted, now, ref writer, readers);
            if (notice != ChatNotice.None && notice != ChatNotice.Flooding)
            {
                if (now < writer.NextAnswer)
                {
                    notice = ChatNotice.None;
                }
                else
                {
                    writer.NextAnswer = now + SecondsPerAnswer;
                }
            }

            Tidy(now);
            _writers[account] = writer;
            return notice;
        }

        private ChatNotice Judge(int clientId, ChatMessage message, IChatPeople people, bool muted, double now, ref Writer writer, List<int> readers)
        {
            // First, so that every attempt costs one (C7).
            if (!writer.Limit.TryTake(now, Burst))
            {
                _stats.TooFast++;
                if (writer.Refusals.TryTake(now, FloodBurst, FloodSeconds))
                {
                    return ChatNotice.TooFast;
                }

                _stats.CutOff++;
                return ChatNotice.Flooding;
            }

            if (message == null || !ChatRules.IsKnown(message.Channel))
            {
                _stats.Broken++;
                return ChatNotice.None;
            }

            if (muted)
            {
                _stats.Muted++;
                return ChatNotice.Muted;
            }

            message.Length = ChatText.Clean(message.Text, message.Length);
            if (message.Length == 0 || message.Length > ChatRules.MaxCharacters)
            {
                _stats.Broken++;
                return ChatNotice.None;
            }

            if (message.Channel == ChatChannel.Party && !people.HasParty(clientId))
            {
                _stats.NotPossible++;
                return ChatNotice.NoParty;
            }

            var place = default(ChatPlace);
            if (message.Channel == ChatChannel.Near && !people.TryGetPlace(clientId, out place))
            {
                _stats.NotPossible++;
                return ChatNotice.NoBody;
            }

            people.AddReaders(readers);
            var kept = 0;
            for (var i = 0; i < readers.Count; i++)
            {
                var reader = readers[i];
                if (reader == clientId || Reads(reader, clientId, message.Channel, place, people))
                {
                    readers[kept++] = reader;
                }
            }

            readers.RemoveRange(kept, readers.Count - kept);
            message.Notice = ChatNotice.None;
            message.Writer = clientId;
            _stats.Lines++;
            return ChatNotice.None;
        }

        /// <summary>
        /// Who has blocked the writer, or was blocked by it, reads it only in the party. The writer is not told: that would
        /// tell who blocked whom (ADR 042).
        /// </summary>
        private static bool Reads(int reader, int writer, ChatChannel channel, in ChatPlace from, IChatPeople people)
        {
            switch (channel)
            {
                case ChatChannel.All:
                    return !people.AreApart(writer, reader);
                case ChatChannel.Party:
                    return people.AreTogether(writer, reader);
                case ChatChannel.Near:
                    if (people.AreApart(writer, reader) || !people.TryGetPlace(reader, out var place))
                    {
                        return false;
                    }

                    var x = place.X - from.X;
                    var y = place.Y - from.Y;
                    var z = place.Z - from.Z;
                    return x * x + y * y + z * z <= ChatRules.NearMetres * ChatRules.NearMetres;
                default:
                    return false;
            }
        }

        /// <summary>Forgets writers whose limit is full again: that is the same as never having written.</summary>
        private void Tidy(double now)
        {
            if (_writers.Count < _tidyAt)
            {
                return;
            }

            foreach (var entry in _writers)
            {
                if (entry.Value.Limit.IsFull(now) && entry.Value.Refusals.IsFull(now) && entry.Value.NextAnswer <= now)
                {
                    _done.Add(entry.Key);
                }
            }

            foreach (var account in _done)
            {
                _writers.Remove(account);
            }

            _done.Clear();
            _tidyAt = Math.Max(TidyAt, _writers.Count * 2); // not again for every line while all of them write
        }
    }
}
