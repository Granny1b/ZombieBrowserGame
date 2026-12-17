using System;
using System.Collections.Generic;
using System.Text;
using Game.Net;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Social
{
    [Flags]
    public enum PartyFlags : byte
    {
        None = 0,

        /// <summary>It lies there dead.</summary>
        Dead = 1,

        /// <summary>Its connection is gone; the body still stands there.</summary>
        Lost = 2,

        /// <summary>They fought until a moment ago: the two can still hurt each other.</summary>
        NotProtected = 4,

        /// <summary>Not in the party any more. Comes with the seconds that are left, and never with a place.</summary>
        Split = 8,
    }

    /// <summary>What the server tells one player about one other: a member of its party, or somebody who was one until now.</summary>
    public struct PartyEntry
    {
        public PartyFlags Flags;

        /// <summary>The character's name.</summary>
        public string Name;

        /// <summary>Whole percent, at least 1 while it lives.</summary>
        public byte Health;

        /// <summary>The feet, to a decimetre.</summary>
        public Vector3 Place;

        /// <summary>Only with <see cref="PartyFlags.Split"/>: so long the two cannot hurt each other yet.</summary>
        public byte SecondsLeft;

        public bool Is(PartyFlags flag) => (Flags & flag) != 0;
    }

    /// <summary>
    /// The bytes of the party message, free of the netcode library: count u8, then per entry the flags u8, for a split the
    /// seconds u8, else the health u8 and x, y, z as i16 decimetres, and the name as UTF-8 after its length u8.
    /// </summary>
    public static class PartyCodec
    {
        /// <summary>Raise it when the bytes change.</summary>
        public const uint Version = 1;

        /// <summary>More entries than this are left out.</summary>
        public const int MaxEntries = 16;

        /// <summary>Longer names are cut.</summary>
        public const int MaxNameLength = 20;

        private const int MaxNameBytes = MaxNameLength * 3; // a UTF-16 unit is at most 3 bytes
        private const PartyFlags Known = PartyFlags.Dead | PartyFlags.Lost | PartyFlags.NotProtected | PartyFlags.Split;

        private static readonly byte[] NameBytes = new byte[MaxNameBytes]; // main thread only

        public static void Write<TWriter>(ref TWriter writer, List<PartyEntry> entries) where TWriter : struct, IStateByteWriter
        {
            var count = Math.Min(entries.Count, MaxEntries);
            writer.WriteByte((byte)count);
            for (var i = 0; i < count; i++)
            {
                var entry = entries[i];
                writer.WriteByte((byte)entry.Flags);
                if (entry.Is(PartyFlags.Split))
                {
                    writer.WriteByte(entry.SecondsLeft);
                }
                else
                {
                    writer.WriteByte(entry.Health);
                    WriteDecimetres(ref writer, entry.Place.x);
                    WriteDecimetres(ref writer, entry.Place.y);
                    WriteDecimetres(ref writer, entry.Place.z);
                }

                var name = entry.Name ?? string.Empty;
                var length = Encoding.UTF8.GetBytes(name, 0, Math.Min(name.Length, MaxNameLength), NameBytes, 0);
                writer.WriteByte((byte)length);
                for (var b = 0; b < length; b++)
                {
                    writer.WriteByte(NameBytes[b]);
                }
            }
        }

        /// <summary>False when the bytes are broken; <paramref name="entries"/> is empty then.</summary>
        public static bool Read<TReader>(ref TReader reader, List<PartyEntry> entries) where TReader : struct, IStateByteReader
        {
            entries.Clear();
            if (TryRead(ref reader, entries))
            {
                return true;
            }

            entries.Clear();
            return false;
        }

        private static bool TryRead<TReader>(ref TReader reader, List<PartyEntry> entries) where TReader : struct, IStateByteReader
        {
            if (reader.Remaining < 1)
            {
                return false;
            }

            var count = reader.ReadByte();
            if (count > MaxEntries)
            {
                return false;
            }

            for (var i = 0; i < count; i++)
            {
                if (reader.Remaining < 1)
                {
                    return false;
                }

                var entry = new PartyEntry { Flags = (PartyFlags)reader.ReadByte() };
                var split = entry.Is(PartyFlags.Split);
                if ((entry.Flags & ~Known) != 0 || reader.Remaining < (split ? 2 : 8))
                {
                    return false;
                }

                if (split)
                {
                    entry.SecondsLeft = reader.ReadByte();
                }
                else
                {
                    entry.Health = reader.ReadByte();
                    entry.Place = new Vector3(ReadDecimetres(ref reader), ReadDecimetres(ref reader), ReadDecimetres(ref reader));
                }

                var length = reader.ReadByte();
                if (length > MaxNameBytes || reader.Remaining < length)
                {
                    return false;
                }

                for (var b = 0; b < length; b++)
                {
                    NameBytes[b] = reader.ReadByte();
                }

                entry.Name = Encoding.UTF8.GetString(NameBytes, 0, length);
                entries.Add(entry);
            }

            return true;
        }

        private static void WriteDecimetres<TWriter>(ref TWriter writer, float metres) where TWriter : struct, IStateByteWriter
        {
            var value = (short)Mathf.Clamp(Mathf.RoundToInt(metres * 10f), short.MinValue, short.MaxValue);
            writer.WriteByte((byte)value);
            writer.WriteByte((byte)(value >> 8));
        }

        private static float ReadDecimetres<TReader>(ref TReader reader) where TReader : struct, IStateByteReader
        {
            var low = reader.ReadByte();
            return (short)(low | reader.ReadByte() << 8) / 10f;
        }
    }

    /// <summary>The bodies in the world, as the party rules need them. The netcode adapter answers.</summary>
    public interface IPartyBodies
    {
        /// <summary>False when there is no such body.</summary>
        bool TryGet(int entityId, out Vector3 feet, out bool isDead, out int healthPercent);
    }

    /// <summary>The rules of the parties in the world. Only in server builds and the editor, see <see cref="PartyServerFactory"/>.</summary>
    public interface IPartyServer : IDamageRule
    {
        /// <summary>From now on it follows who is in which party.</summary>
        void Begin(PlayerDirectory players);

        void End();

        /// <summary>Once per server tick.</summary>
        void Tick(uint tick);

        /// <summary>
        /// Everything <paramref name="reader"/> has to know. True = send it: there is something, or there was something the last
        /// time (then the list is empty).
        /// </summary>
        bool Compose(PlayerRecord reader, IPartyBodies bodies, List<PartyEntry> into);
    }

    public static class PartyServerFactory
    {
        public const string TypeName = "Game.Social.Server.PartyServer, Game.Social.Server";

        /// <summary>Null in client builds.</summary>
        public static IPartyServer Create()
        {
            var type = Type.GetType(TypeName, throwOnError: false);
            return type != null ? (IPartyServer)Activator.CreateInstance(type) : null;
        }
    }
}
