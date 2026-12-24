using System;
using System.Text;
using Game.Inventory;
using Game.Net;
using Game.Weapons;

namespace Game.Admin
{
    /// <summary>
    /// The byte layout, free of the netcode library. Reading never goes past the end, never throws and refuses what the writer
    /// does not write: these bytes may come from anybody.
    /// </summary>
    public static class AdminCodec
    {
        /// <summary>Part of the content check at the join. Count up when the layout or the meaning of a byte changes.</summary>
        public const int Version = 3;

        public const int MaxReasonLength = 200;
        public const int MaxNameLength = 20;

        /// <summary>In the list: who has left and is here again as another character has both names.</summary>
        public const int MaxListNameLength = 2 * MaxNameLength + 8;
        public const int MaxPlayers = 255;

        /// <summary>Of one line in <see cref="AdminMessage.Problems"/>. No text here is longer than the shared buffer.</summary>
        public const int MaxProblemLength = 200;

        /// <summary>In the list of bans: a few names of one account, and enough of the reason to know what it was.</summary>
        public const int MaxBanNamesLength = 3 * MaxNameLength + 10, MaxBanReasonLength = 100;

        public const int MaxBans = 100;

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
            Seen = 128,
            Version = 256,
            Seconds = 512,
            Metres = 1024,
            Item = 2048, // and how many
            Text = 4096,
            Account = 8192,
            Changes = 16384,
        }

        private const Fields NoSuchAction = (Fields)(-1);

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
                AdminAction.Versions => Fields.None,
                AdminAction.Publish => Fields.Seen | Fields.Seconds | Fields.Changes,
                AdminAction.BackTo => Fields.Seen | Fields.Seconds | Fields.Version,
                AdminAction.Restart => Fields.Seconds,
                AdminAction.StopRestart => Fields.None,
                AdminAction.Say => Fields.Text,
                AdminAction.RemoveZombies => Fields.Metres,
                AdminAction.ItemCrate => Fields.Item,
                AdminAction.Bag => Fields.Player,
                AdminAction.Bans => Fields.None,
                AdminAction.EndBan => Fields.Account | Fields.On,
                _ => NoSuchAction,
            };
            if (fields != NoSuchAction)
            {
                return true;
            }

            fields = Fields.None;
            return false;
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

            if ((fields & Fields.Seen) != 0) WriteInt64(ref w, request.Seen);
            if ((fields & Fields.Version) != 0) WriteInt64(ref w, request.Version);
            if ((fields & Fields.Seconds) != 0) w.WriteByte(request.Seconds);
            if ((fields & Fields.Metres) != 0) w.WriteByte(request.Metres);
            if ((fields & Fields.Item) != 0)
            {
                WriteUInt16(ref w, request.Item);
                WriteUInt16(ref w, request.Amount);
            }

            if ((fields & Fields.Text) != 0) WriteText(ref w, request.Text, AdminLimits.MessageLength);
            if ((fields & Fields.Account) != 0) WriteGuid(ref w, request.Account);
            if ((fields & Fields.Changes) != 0)
            {
                // Too many still arrive as too many: the server must never publish only a part of what somebody asked for.
                var changes = Math.Min(request.Changes?.Length ?? 0, byte.MaxValue);
                w.WriteByte((byte)changes);
                for (var i = 0; i < changes; i++)
                {
                    WriteUInt16(ref w, (ushort)request.Changes[i].Weapon);
                    w.WriteByte(request.Changes[i].Number);
                    WriteInt32(ref w, request.Changes[i].Value);
                }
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
            request.Reason = request.Text = string.Empty;
            request.Changes = Array.Empty<WeaponChange>();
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
                if (!ReadText(ref r, MaxReasonLength, out request.Reason))
                {
                    return false;
                }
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
                if (automatic > 1)
                {
                    return false;
                }
            }

            if ((fields & Fields.Seen) != 0 && !ReadInt64(ref r, out request.Seen) ||
                (fields & Fields.Version) != 0 && !ReadInt64(ref r, out request.Version) ||
                (fields & Fields.Seconds) != 0 && !ReadByte(ref r, out request.Seconds) ||
                (fields & Fields.Metres) != 0 && !ReadByte(ref r, out request.Metres))
            {
                return false;
            }

            if ((fields & Fields.Item) != 0)
            {
                if (r.Remaining < 4)
                {
                    return false;
                }

                request.Item = ReadUInt16(ref r);
                request.Amount = ReadUInt16(ref r);
            }

            if ((fields & Fields.Text) != 0 && !ReadText(ref r, AdminLimits.MessageLength, out request.Text) ||
                (fields & Fields.Account) != 0 && !ReadGuid(ref r, out request.Account))
            {
                return false;
            }

            return (fields & Fields.Changes) == 0 || ReadChanges(ref r, out request.Changes);
        }

        private const int ChangeBytes = 7;

        private static bool ReadChanges<TReader>(ref TReader r, out WeaponChange[] changes) where TReader : struct, IStateByteReader
        {
            changes = Array.Empty<WeaponChange>();
            if (!ReadByte(ref r, out var count) || r.Remaining < count * ChangeBytes)
            {
                return false;
            }

            changes = new WeaponChange[count];
            for (var i = 0; i < count; i++)
            {
                var weapon = ReadUInt16(ref r);
                var number = r.ReadByte();
                changes[i] = new WeaponChange(weapon, number, ReadInt32(ref r));
            }

            return true;
        }

        private const byte GodModeFlag = 1, PlayersFlag = 2, NumbersFlag = 4, BagFlag = 8, VersionsFlag = 16, BansFlag = 32, ReportFlag = 64;
        private const byte AllFlags = 127;

        public static void Write<TWriter>(ref TWriter w, AdminMessage m) where TWriter : struct, IStateByteWriter
        {
            var hasNumbers = m.HasPlayers && m.NumbersOf != Guid.Empty;
            w.WriteByte((byte)((m.GodMode ? GodModeFlag : 0) | (m.HasPlayers ? PlayersFlag : 0) | (hasNumbers ? NumbersFlag : 0) |
                               (m.HasBag ? BagFlag : 0) | (m.HasVersions ? VersionsFlag : 0) | (m.HasBans ? BansFlag : 0) |
                               (m.HasReport ? ReportFlag : 0)));
            var answers = Math.Min(m.Answers.Count, byte.MaxValue);
            w.WriteByte((byte)answers);
            for (var i = 0; i < answers; i++)
            {
                WriteUInt16(ref w, m.Answers[i].Number);
                w.WriteByte((byte)m.Answers[i].Answer);
            }

            if (m.HasPlayers) WritePlayers(ref w, m, hasNumbers);
            if (m.HasBag) WriteBag(ref w, m);
            if (m.HasVersions) WriteVersions(ref w, m);
            if (m.HasBans) WriteBans(ref w, m);
            if (m.HasReport) WriteReport(ref w, m);
        }

        private static void WritePlayers<TWriter>(ref TWriter w, AdminMessage m, bool hasNumbers) where TWriter : struct, IStateByteWriter
        {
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
            if (flags > AllFlags || hasNumbers && !m.HasPlayers || r.Remaining < answers * 3)
            {
                return false;
            }

            for (var i = 0; i < answers; i++)
            {
                m.Answers.Add((ReadUInt16(ref r), (AdminAnswer)r.ReadByte()));
            }

            m.HasBag = (flags & BagFlag) != 0;
            m.HasVersions = (flags & VersionsFlag) != 0;
            m.HasBans = (flags & BansFlag) != 0;
            m.HasReport = (flags & ReportFlag) != 0;
            return (!m.HasPlayers || ReadPlayers(ref r, m, hasNumbers)) && (!m.HasBag || ReadBag(ref r, m)) &&
                   (!m.HasVersions || ReadVersions(ref r, m)) && (!m.HasBans || ReadBans(ref r, m)) && (!m.HasReport || ReadReport(ref r, m));
        }

        private static bool ReadPlayers<TReader>(ref TReader r, AdminMessage m, bool hasNumbers) where TReader : struct, IStateByteReader
        {
            if (!ReadByte(ref r, out var players))
            {
                return false;
            }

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

        // ------------------------------------------------------------------ what somebody carries

        private const int ItemBytes = 10 + WeaponParts.Places;

        private static void WriteBag<TWriter>(ref TWriter w, AdminMessage m) where TWriter : struct, IStateByteWriter
        {
            WriteGuid(ref w, m.BagOf);
            var items = Math.Min(m.Bag.Count, byte.MaxValue);
            w.WriteByte((byte)items);
            for (var i = 0; i < items; i++)
            {
                var item = m.Bag[i];
                w.WriteByte((byte)item.Place);
                w.WriteByte((byte)item.Slot);
                WriteUInt16(ref w, Short(item.Item));
                WriteUInt16(ref w, Short(item.Amount));
                WriteUInt16(ref w, Short(item.Rounds));
                WriteUInt16(ref w, Short(item.Condition));
                for (var place = 0; place < WeaponParts.Places; place++)
                {
                    w.WriteByte((byte)item.Parts[place]);
                }
            }
        }

        private static ushort Short(int value) => (ushort)Math.Clamp(value, 0, ushort.MaxValue);

        private static bool ReadBag<TReader>(ref TReader r, AdminMessage m) where TReader : struct, IStateByteReader
        {
            if (!ReadGuid(ref r, out m.BagOf) || !ReadByte(ref r, out var items) || r.Remaining < items * ItemBytes)
            {
                return false;
            }

            for (var i = 0; i < items; i++)
            {
                var place = (InventoryPlace)r.ReadByte();
                if (place > InventoryPlace.Backpack)
                {
                    return false;
                }

                int slot = r.ReadByte(), item = ReadUInt16(ref r), amount = ReadUInt16(ref r), rounds = ReadUInt16(ref r), condition = ReadUInt16(ref r);
                var parts = 0UL;
                for (var part = 0; part < WeaponParts.Places; part++)
                {
                    parts |= (ulong)r.ReadByte() << 8 * part;
                }

                m.Bag.Add(new CarriedItem(place, slot, item, amount, rounds, condition, new WeaponParts(parts)));
            }

            return true;
        }

        // ------------------------------------------------------------------ versions, bans, what came of a publish

        private static void WriteVersions<TWriter>(ref TWriter w, AdminMessage m) where TWriter : struct, IStateByteWriter
        {
            WriteInt64(ref w, m.Running);
            WriteInt64(ref w, m.Asked);
            WriteInt64(ref w, m.Newest);
            var versions = Math.Min(m.Versions.Count, AdminLimits.Versions);
            w.WriteByte((byte)versions);
            for (var i = 0; i < versions; i++)
            {
                WriteInt64(ref w, m.Versions[i].Id);
                WriteInt64(ref w, m.Versions[i].PublishedAt);
            }
        }

        private static bool ReadVersions<TReader>(ref TReader r, AdminMessage m) where TReader : struct, IStateByteReader
        {
            if (!ReadInt64(ref r, out m.Running) || !ReadInt64(ref r, out m.Asked) || !ReadInt64(ref r, out m.Newest) ||
                !ReadByte(ref r, out var versions) || versions > AdminLimits.Versions)
            {
                return false;
            }

            for (var i = 0; i < versions; i++)
            {
                var version = new AdminVersion();
                if (!ReadInt64(ref r, out version.Id) || !ReadInt64(ref r, out version.PublishedAt))
                {
                    return false;
                }

                m.Versions.Add(version);
            }

            return true;
        }

        private static void WriteBans<TWriter>(ref TWriter w, AdminMessage m) where TWriter : struct, IStateByteWriter
        {
            w.WriteByte((byte)(m.MoreBans || m.Bans.Count > MaxBans ? 1 : 0));
            var bans = Math.Min(m.Bans.Count, MaxBans);
            w.WriteByte((byte)bans);
            for (var i = 0; i < bans; i++)
            {
                var ban = m.Bans[i];
                WriteGuid(ref w, ban.Account);
                w.WriteByte((byte)(ban.IsMute ? 1 : 0));
                WriteInt64(ref w, ban.Until);
                WriteInt64(ref w, ban.GivenAt);
                WriteText(ref w, ban.Names, MaxBanNamesLength);
                WriteText(ref w, ban.Reason, MaxBanReasonLength);
            }
        }

        private static bool ReadBans<TReader>(ref TReader r, AdminMessage m) where TReader : struct, IStateByteReader
        {
            if (!ReadBool(ref r, out m.MoreBans) || !ReadByte(ref r, out var bans) || bans > MaxBans)
            {
                return false;
            }

            for (var i = 0; i < bans; i++)
            {
                var ban = new AdminBan();
                if (!ReadGuid(ref r, out ban.Account) || !ReadBool(ref r, out ban.IsMute) || !ReadInt64(ref r, out ban.Until) ||
                    !ReadInt64(ref r, out ban.GivenAt) || !ReadText(ref r, MaxBanNamesLength, out ban.Names) ||
                    !ReadText(ref r, MaxBanReasonLength, out ban.Reason))
                {
                    return false;
                }

                m.Bans.Add(ban);
            }

            return true;
        }

        private static void WriteReport<TWriter>(ref TWriter w, AdminMessage m) where TWriter : struct, IStateByteWriter
        {
            WriteUInt16(ref w, m.ReportOf);
            WriteInt64(ref w, m.Published);
            var problems = Math.Min(m.Problems.Count, AdminLimits.Problems);
            w.WriteByte((byte)problems);
            for (var i = 0; i < problems; i++)
            {
                WriteText(ref w, m.Problems[i], MaxProblemLength);
            }
        }

        private static bool ReadReport<TReader>(ref TReader r, AdminMessage m) where TReader : struct, IStateByteReader
        {
            if (r.Remaining < 2)
            {
                return false;
            }

            m.ReportOf = ReadUInt16(ref r);
            if (!ReadInt64(ref r, out m.Published) || !ReadByte(ref r, out var problems) || problems > AdminLimits.Problems)
            {
                return false;
            }

            for (var i = 0; i < problems; i++)
            {
                if (!ReadText(ref r, MaxProblemLength, out var problem))
                {
                    return false;
                }

                m.Problems.Add(problem);
            }

            return true;
        }

        // ------------------------------------------------------------------ the line for everybody

        public static void WriteNews<TWriter>(ref TWriter w, in ServerNews news) where TWriter : struct, IStateByteWriter
        {
            w.WriteByte((byte)news.Kind);
            if (news.Kind == ServerNewsKind.Message) WriteText(ref w, news.Text, AdminLimits.MessageLength);
            if (news.Kind == ServerNewsKind.Restart || news.Kind == ServerNewsKind.RestartForWeapons) w.WriteByte(news.Seconds);
        }

        /// <summary>False when the bytes are broken.</summary>
        public static bool ReadNews<TReader>(ref TReader r, out ServerNews news) where TReader : struct, IStateByteReader
        {
            news = new ServerNews { Text = string.Empty };
            if (!ReadByte(ref r, out var kind))
            {
                return false;
            }

            news.Kind = (ServerNewsKind)kind;
            return news.Kind switch
            {
                ServerNewsKind.Message => ReadText(ref r, AdminLimits.MessageLength, out news.Text) && news.Text.Length > 0,
                ServerNewsKind.Restart or ServerNewsKind.RestartForWeapons => ReadByte(ref r, out news.Seconds),
                ServerNewsKind.RestartStopped => true,
                _ => false,
            };
        }

        // ------------------------------------------------------------------ the pieces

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

        private static void WriteInt64<TWriter>(ref TWriter w, long value) where TWriter : struct, IStateByteWriter
        {
            WriteInt32(ref w, (int)value);
            WriteInt32(ref w, (int)(value >> 32));
        }

        private static bool ReadInt64<TReader>(ref TReader r, out long value) where TReader : struct, IStateByteReader
        {
            value = 0;
            if (r.Remaining < 8)
            {
                return false;
            }

            value = (uint)ReadInt32(ref r) | (long)ReadInt32(ref r) << 32;
            return true;
        }

        private static bool ReadByte<TReader>(ref TReader r, out byte value) where TReader : struct, IStateByteReader
        {
            value = 0;
            if (r.Remaining < 1)
            {
                return false;
            }

            value = r.ReadByte();
            return true;
        }

        private static bool ReadBool<TReader>(ref TReader r, out bool value) where TReader : struct, IStateByteReader
        {
            var read = ReadByte(ref r, out var on);
            value = on == 1;
            return read && on <= 1;
        }
    }
}
