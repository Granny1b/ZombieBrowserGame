using System;
using System.Collections.Generic;

namespace Game.Chat
{
    /// <summary>Where the feet are, in metres.</summary>
    public struct ChatPlace
    {
        public float X;
        public float Y;
        public float Z;
    }

    /// <summary>What the chat has to know about the players. Asked when a line arrives, never kept (ADR 016 C3).</summary>
    public interface IChatPeople
    {
        /// <summary>False: the server does not know this client (yet), so it cannot write.</summary>
        bool TryGetWriter(int clientId, out Guid account, out bool muted);

        bool HasParty(int clientId);

        bool AreTogether(int clientId, int otherClientId);

        /// <summary>One of them has blocked the other, and neither is an admin (ADR 042).</summary>
        bool AreApart(int clientId, int otherClientId);

        /// <summary>False without a living body.</summary>
        bool TryGetPlace(int clientId, out ChatPlace place);

        /// <summary>Adds everybody who can be sent something.</summary>
        void AddReaders(List<int> clientIds);
    }

    /// <summary>For the log: counts, never a text.</summary>
    public struct ChatStats
    {
        public int Lines;
        public int TooFast;
        public int Muted;

        /// <summary>No party, or no body for Near.</summary>
        public int NotPossible;

        /// <summary>Unreadable, too long, empty, or an unknown channel or client. Our own client sends none of that.</summary>
        public int Broken;

        /// <summary>Cut off for flooding.</summary>
        public int CutOff;
    }

    public interface IChatServer
    {
        ChatStats Stats { get; }

        /// <summary>
        /// Decides about one message of a client. With readers, <paramref name="message"/> is the line to send to them,
        /// cleaned and with its writer. Without, the result is the answer for the writer, or None for silence, or
        /// <see cref="ChatNotice.Flooding"/>: cut the connection.
        /// </summary>
        /// <param name="message">Null when it could not be read.</param>
        /// <param name="now">Seconds of any steady clock.</param>
        ChatNotice Receive(int clientId, ChatMessage message, IChatPeople people, double now, List<int> readers);
    }

    /// <summary>By name, because client builds do not have the rules.</summary>
    public static class ChatServerFactory
    {
        public const string TypeName = "Game.Chat.Server.ChatServer, Game.Chat.Server";

        /// <summary>Null in client builds.</summary>
        public static IChatServer Create()
        {
            var type = Type.GetType(TypeName, throwOnError: false);
            return type != null ? (IChatServer)Activator.CreateInstance(type) : null;
        }
    }
}
