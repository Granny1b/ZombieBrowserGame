using System;
using System.Collections.Generic;
using Game.Net;

namespace Game.Admin
{
    public interface IAdminLink
    {
        void Send(in AdminRequest request);
    }

    /// <summary>Client: what the panel knows and how it asks. The server decides everything. Main thread only.</summary>
    public sealed class ClientAdmin
    {
        public static readonly ClientAdmin Local = new ClientAdmin();

        private readonly List<AdminPlayerInfo> _players = new List<AdminPlayerInfo>();
        private ushort _number = (ushort)Environment.TickCount; // not from 1: a late answer may still come for the page before this one

        /// <summary>The netcode adapter; null = not connected to anything.</summary>
        public IAdminLink Link { get; set; }

        public bool GodMode { get; private set; }

        /// <summary>The newest list; empty until the panel has asked for it.</summary>
        public IReadOnlyList<AdminPlayerInfo> Players => _players;

        /// <summary>Whose <see cref="Numbers"/> came with the newest list; empty = nobody's.</summary>
        public Guid NumbersOf { get; private set; }

        public ShooterNumbers Numbers { get; private set; }

        /// <summary>Counts up with every new list.</summary>
        public int Version { get; private set; }

        /// <summary>The number of a request and what came of it.</summary>
        public event Action<ushort, AdminAnswer> Answered;

        /// <returns>The number its answer will have.</returns>
        public ushort Send(AdminRequest request)
        {
            request.Number = ++_number;
            Link?.Send(request);
            return request.Number;
        }

        public void Apply(AdminMessage message)
        {
            GodMode = message.GodMode;
            if (message.HasPlayers)
            {
                _players.Clear();
                _players.AddRange(message.Players);
                (NumbersOf, Numbers) = (message.NumbersOf, message.Numbers);
                Version++;
            }

            foreach (var (number, answer) in message.Answers)
            {
                Answered?.Invoke(number, answer);
            }
        }

        /// <summary>Another connection, or not an admin any more: nothing of this is true now.</summary>
        public void Clear()
        {
            GodMode = false;
            NumbersOf = Guid.Empty;
            _players.Clear();
            Version++;
        }
    }
}
