using System;
using System.Collections.Generic;
using Game.Inventory;
using Game.Net;
using Game.Weapons;
using UnityEngine;

namespace Game.Admin
{
    /// <summary>What an admin can ask for. On the wire as a byte: append only.</summary>
    public enum AdminAction : byte
    {
        None = 0,

        /// <summary>The panel is open: send the list of players from now on (<see cref="AdminRequest.On"/>).</summary>
        Watch = 1,

        /// <summary>For the admin itself only.</summary>
        GodMode = 2,

        Heal = 3,
        TeleportToPlace = 4,
        TeleportToPlayer = 5,
        Bring = 6,
        SpawnZombies = 7,
        DropCrate = 8,
        Kick = 9,

        /// <summary>No chat for <see cref="AdminRequest.Minutes"/>; 0 ends it.</summary>
        Mute = 10,

        /// <summary>No game for <see cref="AdminRequest.Minutes"/>; 0 ends it.</summary>
        Ban = 11,

        /// <summary>The panel shows this player: its numbers come with the list from now on (ADR 042). Empty = nobody's.</summary>
        Look = 12,

        /// <summary>Changes something about the world of this server, e.g. its weather (ADR 044): <see cref="AdminRequest.World"/>.</summary>
        World = 13,

        /// <summary>Which weapon numbers the server plays, and the newest published versions (ADR 045).</summary>
        Versions = 14,

        /// <summary>
        /// Publishes the running numbers with <see cref="AdminRequest.Changes"/>, then the server starts again in
        /// <see cref="AdminRequest.Seconds"/>.
        /// </summary>
        Publish = 15,

        /// <summary>The same with the numbers of an older <see cref="AdminRequest.Version"/>.</summary>
        BackTo = 16,

        /// <summary>The server starts again in <see cref="AdminRequest.Seconds"/>.</summary>
        Restart = 17,

        /// <summary>Ends the countdown, also another admin's.</summary>
        StopRestart = 18,

        /// <summary>One line for everybody, on the screen and not in the chat.</summary>
        Say = 19,

        /// <summary>Those within <see cref="AdminRequest.Metres"/> of the admin; guards of missions stay.</summary>
        RemoveZombies = 20,

        /// <summary>A crate with one kind of thing: <see cref="AdminRequest.Item"/>, <see cref="AdminRequest.Amount"/>.</summary>
        ItemCrate = 21,

        /// <summary>What the player carries, once.</summary>
        Bag = 22,

        /// <summary>The bans and mutes that still last, also of players who are not here.</summary>
        Bans = 23,

        /// <summary>Ends one of them: <see cref="AdminRequest.Account"/>, and <see cref="AdminRequest.On"/> = the ban, else the mute.</summary>
        EndBan = 24,
    }

    /// <summary>What the page must know to offer only what the rules allow.</summary>
    public static class AdminLimits
    {
        /// <summary>Changed numbers in one request.</summary>
        public const int Changes = 200;

        /// <summary>Slots that a crate with one kind of thing may fill.</summary>
        public const int CrateStacks = 20;

        public const int RemoveMetres = 100;
        public const int MessageLength = 160;
        public const int Versions = 10;
        public const int Problems = 10;

        /// <summary>Every one is a <see cref="ServerRestart.IsChoice"/>.</summary>
        public static readonly IReadOnlyList<int> RestartSeconds = new[] { 10, 30, 60 };
    }

    /// <summary>Client -> server. Which fields count depends on the action (<see cref="AdminCodec.FieldsOf"/>); the others are not sent.</summary>
    public struct AdminRequest
    {
        /// <summary>The answer carries it again. The client counts; nothing depends on it.</summary>
        public ushort Number;

        public AdminAction Action;

        /// <summary>The character it is about. Never a client id: those are soon somebody else's.</summary>
        public Guid Player;

        public bool On;
        public float X, Z;

        /// <summary>Which zombie type or crate, by its place in the catalog.</summary>
        public byte Kind;

        public byte Count;
        public int Minutes;
        public string Reason;
        public WorldSettingRequest World;

        /// <summary>The version of the weapon numbers that the page showed. Other numbers in between = the request is refused.</summary>
        public long Seen;

        public long Version;
        public byte Seconds;
        public byte Metres;

        /// <summary>Its place in the item catalog.</summary>
        public ushort Item;

        public ushort Amount;
        public string Text;

        /// <summary>From the list of bans only: such a player may never have been on this server.</summary>
        public Guid Account;

        /// <summary>At most <see cref="AdminLimits.Changes"/>.</summary>
        public WeaponChange[] Changes;
    }

    /// <summary>On the wire as a byte: append only.</summary>
    public enum AdminAnswer : byte
    {
        Done = 0,

        /// <summary>The request makes no sense, e.g. there is no such crate.</summary>
        Wrong = 1,

        /// <summary>The other player is not in the game any more.</summary>
        Gone = 2,

        /// <summary>One of the two is dead.</summary>
        Dead = 3,

        /// <summary>Nobody can stand there.</summary>
        NoRoom = 4,

        /// <summary>That is another admin.</summary>
        OtherAdmin = 5,

        /// <summary>Enough of them for now.</summary>
        TooMany = 6,

        /// <summary>This server has no accounts.</summary>
        NoAccounts = 7,

        /// <summary>The account service did not answer.</summary>
        NoAnswer = 8,

        /// <summary>The account service said no.</summary>
        Refused = 9,

        /// <summary>This server runs without zombies.</summary>
        NoZombies = 10,

        /// <summary>Done, but not for all of them: no room, or enough zombies on the map.</summary>
        Some = 11,

        /// <summary>The account service does this only to who is or was in this run of the server, and to no admin.</summary>
        NotThisRun = 12,

        /// <summary>This server runs without what should be changed.</summary>
        Off = 13,

        /// <summary>There was nothing to do: no zombies near, no countdown to stop.</summary>
        Nothing = 14,

        /// <summary>The server is set to a fixed version, so a new one would never be played.</summary>
        NotLatest = 15,

        /// <summary>The server does not play the newest version, or no longer the one that the page showed.</summary>
        Outdated = 16,

        /// <summary>The numbers break a rule of the game; the words come with it (<see cref="AdminMessage.Problems"/>).</summary>
        BadNumbers = 17,

        /// <summary>Another admin is publishing right now.</summary>
        Busy = 18,

        /// <summary>A countdown runs already.</summary>
        RestartPlanned = 19,

        /// <summary>Nothing would start this server again.</summary>
        NoRestart = 20,

        /// <summary>It is ending already.</summary>
        Ending = 21,

        /// <summary>The API is away: what is not stored yet would be lost.</summary>
        NotSaving = 22,

        /// <summary>The server started only a moment ago.</summary>
        TooSoon = 23,

        /// <summary>Published, but the countdown could not start: the numbers come with the next restart.</summary>
        Later = 24,

        /// <summary>The API is older than this server and cannot do it.</summary>
        OldApi = 25,
    }

    [Flags]
    public enum AdminPlayerFlags : byte
    {
        None = 0,
        Alive = 1,
        GodMode = 2,
        Admin = 4,
        Muted = 8,

        /// <summary>Its client has gone; the body may still stand there.</summary>
        Left = 16,

        /// <summary>The one who reads this.</summary>
        Self = 32,

        /// <summary>The server found its numbers odd in the last ten minutes: worth a look, no proof (ADR 042).</summary>
        Odd = 64,
    }

    /// <summary>One line of the list of players.</summary>
    public struct AdminPlayerInfo : IEquatable<AdminPlayerInfo>
    {
        public Guid Character;
        public string Name;
        public AdminPlayerFlags Flags;

        /// <summary>Whole metres.</summary>
        public short X, Z;

        /// <summary>Percent of full health.</summary>
        public byte Health;

        public bool Has(AdminPlayerFlags flag) => (Flags & flag) != 0;

        public bool Equals(AdminPlayerInfo o) =>
            Character == o.Character && Flags == o.Flags && X == o.X && Z == o.Z && Health == o.Health && string.Equals(Name, o.Name, StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is AdminPlayerInfo other && Equals(other);

        public override int GetHashCode() => Character.GetHashCode();
    }

    /// <summary>One published version of the weapon numbers.</summary>
    public struct AdminVersion
    {
        public long Id;

        /// <summary>Unix seconds; 0 = not known.</summary>
        public long PublishedAt;
    }

    /// <summary>One ban or mute that still lasts.</summary>
    public struct AdminBan
    {
        public Guid Account;
        public bool IsMute;

        /// <summary>Of its characters; empty when it has none. Never the account's name.</summary>
        public string Names;

        public string Reason;

        /// <summary>Unix seconds; 0 = not known.</summary>
        public long Until, GivenAt;
    }

    /// <summary>
    /// Server -> one admin. The god mode is always in it; every other part only when there is something to say about it. A part
    /// that is there replaces what the client knew.
    /// </summary>
    public sealed class AdminMessage
    {
        public bool GodMode;
        public readonly List<(ushort Number, AdminAnswer Answer)> Answers = new List<(ushort, AdminAnswer)>();

        /// <summary><see cref="Players"/> is the whole new list. False = nothing is said about them.</summary>
        public bool HasPlayers;

        public readonly List<AdminPlayerInfo> Players = new List<AdminPlayerInfo>();

        /// <summary>Only with the list: whose <see cref="Numbers"/> these are; empty = there are none.</summary>
        public Guid NumbersOf;

        public ShooterNumbers Numbers;

        /// <summary><see cref="Bag"/> is what <see cref="BagOf"/> carried when the admin asked.</summary>
        public bool HasBag;

        public Guid BagOf;
        public readonly List<CarriedItem> Bag = new List<CarriedItem>();

        /// <summary><see cref="Running"/>, <see cref="Asked"/>, <see cref="Newest"/> and <see cref="Versions"/> are new.</summary>
        public bool HasVersions;

        /// <summary>The version in play; 0 = the numbers of the build.</summary>
        public long Running;

        /// <summary>What the server was told to play (<see cref="RunningWeapons.Asked"/>).</summary>
        public long Asked;

        /// <summary>The newest published version; 0 = nothing is published, -1 = the API did not say.</summary>
        public long Newest;

        /// <summary>The newest first, at most <see cref="AdminLimits.Versions"/>.</summary>
        public readonly List<AdminVersion> Versions = new List<AdminVersion>();

        public bool HasBans;

        /// <summary>There are more than <see cref="Bans"/> shows.</summary>
        public bool MoreBans;

        public readonly List<AdminBan> Bans = new List<AdminBan>();

        /// <summary>More about the answer to the request <see cref="ReportOf"/>.</summary>
        public bool HasReport;

        public ushort ReportOf;

        /// <summary>The version that was made; 0 = none.</summary>
        public long Published;

        /// <summary>Why not, in plain words.</summary>
        public readonly List<string> Problems = new List<string>();

        public void Clear()
        {
            GodMode = HasPlayers = HasBag = HasVersions = HasBans = MoreBans = HasReport = false;
            NumbersOf = BagOf = Guid.Empty;
            Numbers = default;
            Running = Asked = Newest = Published = 0;
            ReportOf = 0;
            Answers.Clear();
            Players.Clear();
            Bag.Clear();
            Versions.Clear();
            Bans.Clear();
            Problems.Clear();
        }
    }

    /// <summary>On the wire as a byte: append only.</summary>
    public enum ServerNewsKind : byte
    {
        None = 0,

        /// <summary>An admin's line for everybody.</summary>
        Message = 1,

        /// <summary>The server ends in <see cref="ServerNews.Seconds"/> and starts again.</summary>
        Restart = 2,

        /// <summary>The same, and it comes back with other weapon numbers.</summary>
        RestartForWeapons = 3,

        /// <summary>The countdown was stopped.</summary>
        RestartStopped = 4,
    }

    /// <summary>Server -> everybody: one line on the screen (ADR 045). Whoever comes in during a countdown gets that one again.</summary>
    public struct ServerNews
    {
        public ServerNewsKind Kind;

        /// <summary>Until the server ends.</summary>
        public byte Seconds;

        /// <summary>Written by a person: show it as plain text, without rich text.</summary>
        public string Text;
    }

    /// <summary>A player's body as the admin rules see it.</summary>
    public struct AdminBody
    {
        public Vector3 Feet;
        public float Yaw;
        public int HealthPercent;
        public bool IsAlive;
    }
}
