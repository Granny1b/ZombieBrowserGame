using System;
using System.Collections.Generic;
using Game.Net;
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

    /// <summary>Server -> one admin.</summary>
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

        public void Clear()
        {
            GodMode = HasPlayers = false;
            NumbersOf = Guid.Empty;
            Numbers = default;
            Answers.Clear();
            Players.Clear();
        }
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
