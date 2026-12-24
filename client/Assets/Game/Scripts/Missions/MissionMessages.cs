using System;
using System.Collections.Generic;
using Game.Contracts.GameServer;
using Game.Net;
using UnityEngine;

namespace Game.Missions
{
    /// <summary>Client -> server: F went down at a station of a mission, or it was let go.</summary>
    public struct MissionRequest
    {
        /// <summary>False = the player let go, whatever it was working on.</summary>
        public bool Holds;

        /// <summary>The place in the catalog; which step it is, only the server says.</summary>
        public byte Mission;
    }

    /// <summary>How far one player is with one mission, as the server tells it.</summary>
    public struct MissionState : IEquatable<MissionState>
    {
        public byte Mission;

        /// <summary>The step to do now. 0 = not started.</summary>
        public byte Step;

        /// <summary>The bar fills up right now.</summary>
        public bool Runs;

        /// <summary>It was completed right now and the crate stands there. Said once.</summary>
        public bool IsFinished;

        /// <summary>Ticks of the step that are done.</summary>
        public int Progress;

        /// <summary>Seconds until it can be done again, 0 = now.</summary>
        public int WaitSeconds;

        public bool Equals(MissionState o) =>
            Mission == o.Mission && Step == o.Step && Runs == o.Runs && IsFinished == o.IsFinished && Progress == o.Progress && WaitSeconds == o.WaitSeconds;

        public override bool Equals(object obj) => obj is MissionState other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Mission, Step, Runs, IsFinished, Progress, WaitSeconds);
    }

    /// <summary>Server -> one client: the missions that changed.</summary>
    public sealed class MissionMessage
    {
        /// <summary>Everything the client knew is old: it has just come in.</summary>
        public bool Reset;

        public readonly List<MissionState> States = new List<MissionState>();

        public void Clear()
        {
            Reset = false;
            States.Clear();
        }
    }

    /// <summary>The byte layout, library-free. Reading never goes past the end and refuses what the writer does not write.</summary>
    public static class MissionCodec
    {
        private const byte RunsFlag = 1, ProgressFlag = 2, WaitFlag = 4, FinishedFlag = 8;

        public static void WriteRequest<TWriter>(ref TWriter w, in MissionRequest request) where TWriter : struct, IStateByteWriter
        {
            w.WriteByte((byte)(request.Holds ? 1 : 0));
            w.WriteByte(request.Mission);
        }

        public static bool ReadRequest<TReader>(ref TReader r, out MissionRequest request) where TReader : struct, IStateByteReader
        {
            request = default;
            if (r.Remaining < 2)
            {
                return false;
            }

            var holds = r.ReadByte();
            request.Holds = holds == 1;
            request.Mission = r.ReadByte();
            return holds <= 1;
        }

        public static void Write<TWriter>(ref TWriter w, MissionMessage m) where TWriter : struct, IStateByteWriter
        {
            w.WriteByte((byte)(m.Reset ? 1 : 0));
            w.WriteByte((byte)m.States.Count);
            foreach (var state in m.States)
            {
                w.WriteByte(state.Mission);
                w.WriteByte(state.Step);
                w.WriteByte((byte)((state.Runs ? RunsFlag : 0) | (state.Progress > 0 ? ProgressFlag : 0) |
                                   (state.WaitSeconds > 0 ? WaitFlag : 0) | (state.IsFinished ? FinishedFlag : 0)));
                if (state.Progress > 0) WriteUInt(ref w, (uint)state.Progress);
                if (state.WaitSeconds > 0) WriteUInt(ref w, (uint)state.WaitSeconds);
            }
        }

        public static bool Read<TReader>(ref TReader r, MissionMessage m) where TReader : struct, IStateByteReader
        {
            m.Clear();
            if (r.Remaining < 2)
            {
                return false;
            }

            var reset = r.ReadByte();
            var count = r.ReadByte();
            m.Reset = reset == 1;
            if (reset > 1)
            {
                return false;
            }

            for (var i = 0; i < count; i++)
            {
                if (r.Remaining < 3)
                {
                    return false;
                }

                var state = new MissionState { Mission = r.ReadByte(), Step = r.ReadByte() };
                var flags = r.ReadByte();
                state.Runs = (flags & RunsFlag) != 0;
                state.IsFinished = (flags & FinishedFlag) != 0;
                if (flags > 15 || (flags & ProgressFlag) != 0 && !ReadCount(ref r, out state.Progress) ||
                    (flags & WaitFlag) != 0 && !ReadCount(ref r, out state.WaitSeconds))
                {
                    return false;
                }

                m.States.Add(state);
            }

            return true;
        }

        private static void WriteUInt<TWriter>(ref TWriter w, uint value) where TWriter : struct, IStateByteWriter
        {
            while (value >= 0x80u)
            {
                w.WriteByte((byte)(value | 0x80u));
                value >>= 7;
            }

            w.WriteByte((byte)value);
        }

        // At most 21 bits: more than any progress or waiting time.
        private static bool ReadCount<TReader>(ref TReader r, out int value) where TReader : struct, IStateByteReader
        {
            value = 0;
            for (var shift = 0; shift < 21; shift += 7)
            {
                if (r.Remaining < 1)
                {
                    return false;
                }

                var b = r.ReadByte();
                value |= (b & 0x7F) << shift;
                if (b < 0x80)
                {
                    return value > 0;
                }
            }

            return false;
        }
    }

    /// <summary>A player as the missions see it, in one tick.</summary>
    public struct MissionPlayer
    {
        /// <summary>The character: its progress stays when the player dies or comes back over another connection.</summary>
        public Guid Who;

        public int EntityId;
        public bool IsAlive;
        public Vector3 Feet, Eye;

        /// <summary>The adapter's own, handed back with <see cref="IMissionWorld.GiveReward"/>.</summary>
        public object Body;
    }

    /// <summary>What the mission rules need from the rest of the server.</summary>
    public interface IMissionWorld
    {
        bool IsInSight(Vector3 eye, Vector3 place);

        /// <summary>
        /// Puts the crate beside the player and saves <paramref name="after"/> together with it, so that nobody is paid twice
        /// (ADR 039). False = there is no crate, nothing was saved and the mission is not over.
        /// </summary>
        /// <param name="isSaved">The same as the answer of <see cref="Save"/>.</param>
        bool GiveReward(in MissionPlayer player, MissionDefinition mission, MissionProgressDto after, out bool isSaved);

        /// <summary>Tells the API how far a character is now. False = nothing is saved here, or not by this API.</summary>
        bool Save(Guid who, MissionProgressDto progress);

        /// <summary>Waiting times are saved as a time of day, because server ticks start again with the server.</summary>
        DateTime UtcNow => DateTime.UtcNow;

        /// <summary>Normal zombies within <paramref name="metres"/> hear it, those with better ears from further away.</summary>
        void MakeNoise(in MissionPlayer player, Vector3 place, float metres);

        /// <summary>One guard somewhere near a place, where nobody sees it appear. False = not now.</summary>
        bool TryPlaceGuard(string zombieId, Vector3 place, float nearest, float farthest, out CrowdHandle guard);

        /// <summary>Whether that very guard still lives.</summary>
        bool Lives(CrowdHandle guard);

        /// <summary>Two different characters of the same party: a step that one of them does counts for the other too.</summary>
        bool AreTogether(Guid a, Guid b) => false;
    }

    /// <summary>The rules of the missions. Only in server builds and the editor, see <see cref="MissionServerFactory"/>.</summary>
    public interface IMissionServer
    {
        /// <param name="waitSeconds">Dev: this instead of every mission's own waiting time; negative = the normal rule.</param>
        void Begin(MissionPlaces places, IMissionWorld world, float waitSeconds = -1f);

        /// <summary>A character is played over a new connection: it gets to know everything again.</summary>
        /// <param name="saved">
        /// Its missions as the API has them. Null = this server knows better: the character never left it, or nothing is saved.
        /// </param>
        void Join(Guid who, IReadOnlyList<MissionProgressDto> saved = null);

        /// <summary>Nobody plays it any more. Its progress stays.</summary>
        void Leave(Guid who);

        void Receive(Guid who, in MissionRequest request);

        /// <summary>Once per server tick.</summary>
        void Tick(uint tick, IReadOnlyList<MissionPlayer> players);

        /// <summary>Fills what this character's client has to hear. False when there is nothing.</summary>
        bool Compose(Guid who, MissionMessage message);
    }

    public static class MissionServerFactory
    {
        public const string TypeName = "Game.Missions.Server.MissionServer, Game.Missions.Server";

        /// <summary>Null in client builds.</summary>
        public static IMissionServer Create()
        {
            var type = Type.GetType(TypeName, throwOnError: false);
            return type != null ? (IMissionServer)Activator.CreateInstance(type) : null;
        }
    }
}
