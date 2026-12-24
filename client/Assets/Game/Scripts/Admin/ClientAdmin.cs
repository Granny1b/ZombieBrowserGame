using System;
using System.Collections.Generic;
using Game.Inventory;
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

        /// <summary>Counts up with every new list of players.</summary>
        public int Version { get; private set; }

        // The parts below come only as the answer to a request, so each is as old as that. Null = never asked, or not true any more.

        /// <summary>What one player carried when the admin looked.</summary>
        public AdminBag Bag { get; private set; }

        /// <summary>Which weapon numbers the server plays, and the published versions.</summary>
        public AdminVersions Versions { get; private set; }

        public AdminBans Bans { get; private set; }

        /// <summary>What came of the last wish to publish: the new version, or why not.</summary>
        public AdminReport Report { get; private set; }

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

            if (message.HasBag) Bag = new AdminBag(message);
            if (message.HasVersions) Versions = new AdminVersions(message);
            if (message.HasBans) Bans = new AdminBans(message);
            if (message.HasReport) Report = new AdminReport(message);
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
            (Bag, Versions, Bans, Report) = (null, null, null, null);
            Version++;
        }
    }

    // Each is made new when it arrives and never changes, so a page can keep it and compare.

    public sealed class AdminBag
    {
        public readonly Guid Of;

        /// <summary>Worn first, then the backpack. For the names: <c>ItemContent.Active.NameOf</c>.</summary>
        public readonly IReadOnlyList<CarriedItem> Items;

        internal AdminBag(AdminMessage message) => (Of, Items) = (message.BagOf, message.Bag.ToArray());
    }

    public sealed class AdminVersions
    {
        /// <summary>See the same names in <see cref="AdminMessage"/>.</summary>
        public readonly long Running, Asked, Newest;

        /// <summary>The newest first.</summary>
        public readonly IReadOnlyList<AdminVersion> List;

        internal AdminVersions(AdminMessage message) =>
            (Running, Asked, Newest, List) = (message.Running, message.Asked, message.Newest, message.Versions.ToArray());
    }

    public sealed class AdminBans
    {
        /// <summary>The last given first.</summary>
        public readonly IReadOnlyList<AdminBan> List;

        /// <summary>There are more than these.</summary>
        public readonly bool More;

        internal AdminBans(AdminMessage message) => (List, More) = (message.Bans.ToArray(), message.MoreBans);
    }

    public sealed class AdminReport
    {
        /// <summary>The request it is about.</summary>
        public readonly ushort Number;

        /// <summary>The version that was made; 0 = none.</summary>
        public readonly long Published;

        /// <summary>Why not, in plain words.</summary>
        public readonly IReadOnlyList<string> Problems;

        internal AdminReport(AdminMessage message) => (Number, Published, Problems) = (message.ReportOf, message.Published, message.Problems.ToArray());
    }
}
