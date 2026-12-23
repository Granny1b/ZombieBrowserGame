using System;
using System.Text;
using Game.Net;

namespace Game.Admin
{
    /// <summary>
    /// The byte layout, free of the netcode library. Reading never goes past the end, never throws and refuses what the writer
    /// does not write: these bytes may come from anybody.
    /// </summary>
    public static class AdminCodec
    {
        /// <summary>Part of the content check at the join. Count up when the layout or the meaning of a byte changes.</summary>
        public const int Version = 2;

        public const int MaxReasonLength = 200;
        public const int MaxNameLength = 20;

        /// <summary>In the list: who has left and is here again as another character has both names.</summary>
        public const int MaxListNameLength = 2 * MaxNameLength + 8;
        public const int MaxPlayers = 255;

        [Flags]
        public enum Fields
        {
            None = 0,
            Player = 1,
            On = 2,
            Place = 4,
            Kind = 8,
            Count = 16,
            Sentence = 32, // minutes and reason
            World = 64,
        }

        private static readonly byte[] Buffer = new byte[MaxReasonLength * 3]; // main thread only; a UTF-16 unit is at most 3 bytes

        /// <summary>What a request carries. False for an action that does not exist.</summary>
        public static bool FieldsOf(AdminAction action, out Fields fields)
        {
            fields = action switch
            {
                AdminAction.Watch => Fields.On,
                AdminAction.GodMode => Fields.On,
                AdminAction.Heal => Fields.Player,
                AdminAction.TeleportToPlace => Fields.Place,
                AdminAction.TeleportToPlayer => Fields.Player,
                AdminAction.Bring => Fields.Player,
                AdminAction.SpawnZombies => Fields.Kind | Fields.Count,
                AdminAction.DropCrate => Fields.Kind,
                AdminAction.Kick => Fields.Player,
                AdminAction.Mute => Fields.Player | Fields.Sentence,
                AdminAction.Ban => Fields.Player | Fields.Sentence,
                AdminAction.Look => Fields.Player,
                AdminAction.World => Fields.World,
                _ => Fields.None,
            };
            return fields != Fields.None;
        }

        public static void WriteRequest<TWriter>(ref TWriter w, in AdminRequest request) where TWriter : struct, IStateByteWriter
        {
            w.WriteByte((byte)request.Action);
            WriteUInt16(ref w, request.Number);
            FieldsOf(request.Action, out var fields);
            if ((fields & Fields.Player) != 0) WriteGuid(ref w, request.Player);
            if ((fields & Fields.On) != 0) w.WriteByte((byte)(request.On ? 1 : 0));
            if ((fields & Fields.Place) != 0)
            {
                WriteInt32(ref w, BitConverter.SingleToInt32Bits(request.X));
                WriteInt32(ref w, BitConverter.SingleToInt32Bits(request.Z));
            }

            if ((fields & Fields.Kind) != 0) w.WriteByte(request.Kind);
            if ((fields & Fields.Count) != 0) w.WriteByte(request.Count);
            if ((fields & Fields.Sentence) != 0)
            {
                WriteInt32(ref w, request.Minutes);
                WriteText(ref w, request.Reason, MaxReasonLength);
            }

            if ((fields & Fields.World) != 0)
            {
                w.WriteByte((byte)request.World.Setting);
                w.WriteByte((byte)(request.World.Automatic ? 1 : 0));
                WriteUInt16(ref w, request.World.Value);
                w.WriteByte(request.World.Strength);
                WriteUInt16(ref w, request.World.Seconds);
            }
        }

        public static bool ReadRequest<TReader>(ref TReader r, out AdminRequest request) where TReader : struct, IStateByteReader
        {
            request = default;
            if (r.Remaining < 3)
            {
                return false;
            }

            request.Action = (AdminAction)r.ReadByte();
            request.Number = ReadUInt16(ref r);
            request.Reason = string.Empty;
            if (!FieldsOf(request.Action, out var fields))
            {
                return false;
            }

            if ((fields & Fields.Player) != 0 && !ReadGuid(ref r, out request.Player))
            {
                return false;
            }

            if ((fields & Fields.On) != 0)
            {
                if (r.Remaining < 1)
                {
                    return false;
                }

                var on = r.ReadByte();
                request.On = on == 1;
                if (on > 1)
                {
                    return false;
                }
            }

            if ((fields & Fields.Place) != 0)
            {
                if (r.Remaining < 8)
                {
                    return false;
                }

                request.X = BitConverter.Int32BitsToSingle(ReadInt32(ref r));
                request.Z = BitConverter.Int32BitsToSingle(ReadInt32(ref r));
                if (!float.IsFinite(request.X) || !float.IsFinite(request.Z))
                {
                    return false;
                }
            }

            if ((fields & Fields.Kind) != 0)
            {
                if (r.Remaining < 1)
                {
                    return false;
                }

                request.Kind = r.ReadByte();
            }

            if ((fields & Fields.Count) != 0)
            {
                if (r.Remaining < 1)
                {
                    return false;
                }

                request.Count = r.ReadByte();
            }

            if ((fields & Fields.Sentence) != 0)
            {
                if (r.Remaining < 4)
                {
                    return false;
                }

                request.Minutes = ReadInt32(ref r);
                return ReadText(ref r, MaxReasonLength, out request.Reason);
            }

            if ((fields & Fields.World) != 0)
            {
                if (r.Remaining < 7)
                {
                    return false;
                }

                request.World.Setting = (WorldSettingId)r.ReadByte();
                var automatic = r.ReadByte();
                request.World.Automatic = automatic == 1;
                request.World.Value = ReadUInt16(ref r);
                request.World.Strength = r.ReadByte();
                request.World.Seconds = ReadUInt16(ref r);
                return automatic <= 1;
            }

            return true;
        }

        private const byte GodModeFlag = 1, PlayersFlag = 2, NumbersFlag = 4;

        public static void Write<TWriter>(ref TWriter w, AdminMessage m) where TWriter : struct, IStateByteWriter
        {
            var hasNumbers = m.HasPlayers && m.NumbersOf != Guid.Empty;
            w.WriteByte((byte)((m.GodMode ? GodModeFlag : 0) | (m.HasPlayers ? PlayersFlag : 0) | (hasNumbers ? NumbersFlag : 0)));
            var answers = Math.Min(m.Answers.Count, byte.MaxValue);
            w.WriteByte((byte)answers);
            for (var i = 0; i < answers; i++)
            {
                WriteUInt16(ref w, m.Answers[i].Number);
                w.WriteByte((byte)m.Answers[i].Answer);
            }

            if (!m.HasPlayers)
            {
                return;
            }

            var players = Math.Min(m.Players.Count, MaxPlayers);
            w.WriteByte((byte)players);
            for (var i = 0; i < players; i++)
            {
                var player = m.Players[i];
                WriteGuid(ref w, player.Character);
                w.WriteByte((byte)player.Flags);
                w.WriteByte(player.Health);
                WriteUInt16(ref w, (ushort)player.X);
                WriteUInt16(ref w, (ushort)player.Z);
                WriteText(ref w, player.Name, MaxListNameLength);
            }

            if (hasNumbers)
            {
                WriteGuid(ref w, m.NumbersOf);
                WriteNumbers(ref w, m.Numbers);
            }
        }

        private const int NumbersBytes = 9 * 4 + 8;

        private static void WriteNumbers<TWriter>(ref TWriter w, in ShooterNumbers n) where TWriter : struct, IStateByteWriter
        {
            WriteInt32(ref w, n.Shots);
            WriteInt32(ref w, n.Refused);
            WriteInt32(ref w, n.WrongDirection);
            WriteInt32(ref w, n.NotFired);
            WriteInt32(ref w, n.LateView);
            WriteInt32(ref w, n.Throttled);
            WriteInt32(ref w, n.PlayerHits);
            WriteInt32(ref w, n.Headshots);
            WriteInt32(ref w, n.Kills);
            WriteInt32(ref w, (int)n.HitCentimetres);
            WriteInt32(ref w, (int)(n.HitCentimetres >> 32));
        }

        private static ShooterNumbers ReadNumbers<TReader>(ref TReader r) where TReader : struct, IStateByteReader => new ShooterNumbers
        {
            Shots = ReadInt32(ref r), Refused = ReadInt32(ref r), WrongDirection = ReadInt32(ref r), NotFired = ReadInt32(ref r),
            LateView = ReadInt32(ref r), Throttled = ReadInt32(ref r), PlayerHits = ReadInt32(ref r), Headshots = ReadInt32(ref r),
            Kills = ReadInt32(ref r), HitCentimetres = (uint)ReadInt32(ref r) | (long)ReadInt32(ref r) << 32,
        };

        /// <summary>False when the bytes are broken; the message is empty then.</summary>
        public static bool Read<TReader>(ref TReader r, AdminMessage m) where TReader : struct, IStateByteReader
        {
            m.Clear();
            if (TryRead(ref r, m))
            {
                return true;
            }

            m.Clear();
            return false;
        }

        private static bool TryRead<TReader>(ref TReader r, AdminMessage m) where TReader : struct, IStateByteReader
        {
            if (r.Remaining < 2)
            {
                return false;
            }

            var flags = r.ReadByte();
            m.GodMode = (flags & GodModeFlag) != 0;
            m.HasPlayers = (flags & PlayersFlag) != 0;
            var answers = r.ReadByte();
            var hasNumbers = (flags & NumbersFlag) != 0;
            if (flags > 7 || hasNumbers && !m.HasPlayers || r.Remaining < answers * 3)
            {
                return false;
            }

            for (var i = 0; i < answers; i++)
            {
                m.Answers.Add((ReadUInt16(ref r), (AdminAnswer)r.ReadByte()));
            }

            if (!m.HasPlayers)
            {
                return true;
            }

            if (r.Remaining < 1)
            {
                return false;
            }

            var players = r.ReadByte();
            for (var i = 0; i < players; i++)
            {
                var player = new AdminPlayerInfo();
                if (!ReadGuid(ref r, out player.Character) || r.Remaining < 6)
                {
                    return false;
                }

                player.Flags = (AdminPlayerFlags)r.ReadByte();
                player.Health = r.ReadByte();
                player.X = (short)ReadUInt16(ref r);
                player.Z = (short)ReadUInt16(ref r);
                if (!ReadText(ref r, MaxListNameLength, out player.Name))
                {
                    return false;
                }

                m.Players.Add(player);
            }

            if (hasNumbers)
            {
                if (!ReadGuid(ref r, out m.NumbersOf) || m.NumbersOf == Guid.Empty || r.Remaining < NumbersBytes)
                {
                    return false;
                }

                m.Numbers = ReadNumbers(ref r);
            }

            return true;
        }

        private static void WriteText<TWriter>(ref TWriter w, string text, int most) where TWriter : struct, IStateByteWriter
        {
            text ??= string.Empty;
            var length = Encoding.UTF8.GetBytes(text, 0, Math.Min(text.Length, most), Buffer, 0);
            WriteUInt16(ref w, (ushort)length);
            for (var i = 0; i < length; i++)
            {
                w.WriteByte(Buffer[i]);
            }
        }

        private static bool ReadText<TReader>(ref TReader r, int most, out string text) where TReader : struct, IStateByteReader
        {
            text = string.Empty;
            if (r.Remaining < 2)
            {
                return false;
            }

            var length = ReadUInt16(ref r);
            if (length > most * 3 || r.Remaining < length)
            {
                return false;
            }

            for (var i = 0; i < length; i++)
            {
                Buffer[i] = r.ReadByte();
            }

            text = Encoding.UTF8.GetString(Buffer, 0, length);
            return text.Length <= most;
        }

        private static void WriteGuid<TWriter>(ref TWriter w, Guid value) where TWriter : struct, IStateByteWriter
        {
            value.TryWriteBytes(Buffer);
            for (var i = 0; i < 16; i++)
            {
                w.WriteByte(Buffer[i]);
            }
        }

        private static bool ReadGuid<TReader>(ref TReader r, out Guid value) where TReader : struct, IStateByteReader
        {
            value = Guid.Empty;
            if (r.Remaining < 16)
            {
                return false;
            }

            for (var i = 0; i < 16; i++)
            {
                Buffer[i] = r.ReadByte();
            }

            value = new Guid(new ReadOnlySpan<byte>(Buffer, 0, 16));
            return true;
        }

        private static void WriteUInt16<TWriter>(ref TWriter w, ushort value) where TWriter : struct, IStateByteWriter
        {
            w.WriteByte((byte)value);
            w.WriteByte((byte)(value >> 8));
        }

        private static ushort ReadUInt16<TReader>(ref TReader r) where TReader : struct, IStateByteReader
        {
            var low = r.ReadByte();
            return (ushort)(low | r.ReadByte() << 8);
        }

        private static void WriteInt32<TWriter>(ref TWriter w, int value) where TWriter : struct, IStateByteWriter
        {
            WriteUInt16(ref w, (ushort)value);
            WriteUInt16(ref w, (ushort)(value >> 16));
        }

        private static int ReadInt32<TReader>(ref TReader r) where TReader : struct, IStateByteReader
        {
            var low = ReadUInt16(ref r);
            return low | ReadUInt16(ref r) << 16;
        }
    }
}
