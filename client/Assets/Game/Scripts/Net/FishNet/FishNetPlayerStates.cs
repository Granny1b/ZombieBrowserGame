using System;
using System.Collections.Generic;
using FishNet.Broadcast;
using FishNet.CodeGenerating;
using FishNet.Connection;
using FishNet.Managing.Client;
using FishNet.Managing.Server;
using FishNet.Managing.Transporting;
using FishNet.Serializing;
using FishNet.Transporting;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Server to one client, every tick: where players it observes (except its own) stand after <see cref="Tick"/>,
    /// quantized (<see cref="PoseQuantization"/>). One message per client and tick instead of one RPC per player, split
    /// only when the entries do not fit one datagram or one 16-bit offset range (<see cref="FishNetPlayerStates.Send"/>).
    /// A broadcast always carries its length, so FishNet skips it as a whole when nobody handles it, and the client
    /// skips the entries of players it has not spawned (yet) or has despawned. An unreliable ObserversRpc for an object
    /// the client cannot find instead discards the rest of the datagram (FishNet Packets.GetPacketLength: unreliable
    /// RPCs have no length, ManagedObjects.SkipDataLength then clears the reader), which on Tugboat (UDP) would drop
    /// every other player's state behind it whenever a spawn arrives late or a datagram arrives after a despawn.
    /// </summary>
    [UseGlobalCustomSerializer]
    public struct PlayerStatesBroadcast : IBroadcast
    {
        public uint Tick;

        /// <summary>Reused buffers (send: the sender's, receive: <see cref="FishNetPlayerStates"/>'); read it at once.</summary>
        public List<QuantizedPose> States;
    }

    /// <summary>
    /// Client to server, reliable: this client now keeps the states of these players from <see cref="Tick"/> on (the
    /// first state it stored after spawning each of them, or an earlier one that arrived late). Lag compensation only
    /// lets this client's shots hit a player from the acknowledged tick on (<see cref="SentStateLog.OnAcknowledged"/>):
    /// states sent before the client had spawned the player were skipped, and the player was hidden there. It goes on
    /// the reliable channel like the shots, so the server always reads it before any shot whose view time needs it.
    /// </summary>
    [UseGlobalCustomSerializer]
    public struct PlayerStatesAckBroadcast : IBroadcast
    {
        public uint Tick;

        /// <summary>Reused buffers, like <see cref="PlayerStatesBroadcast.States"/>.</summary>
        public List<int> ObjectIds;
    }

    /// <summary>
    /// Client to server, reliable: this client despawned the player <see cref="ObjectId"/> (it left the client's
    /// interest) and draws it nowhere any more. The client draws a few ticks behind the newest state, so it never drew
    /// the last states it was sent; without this report a later shot (claimed miss) at such a view time could still
    /// hit the player there. The server forgets the client's acknowledgements of the player
    /// (<see cref="SentStateLog.OnStoppedDrawing"/>). On the reliable channel like the shots: every shot fired while the
    /// player was still drawn reaches the server before it.
    /// </summary>
    [UseGlobalCustomSerializer]
    public struct PlayerStatesStopBroadcast : IBroadcast
    {
        public int ObjectId;
    }

    /// <summary>
    /// Custom serializers. States: 4 bytes tick, packed count, the first entry's feet as packed grid coordinates (the
    /// origin), then per player the object id (2 bytes: FishNet object ids are below <c>ushort.MaxValue</c>,
    /// NetworkObject.UNSET_OBJECTID_VALUE), the feet offset from the origin (x and z 2 bytes each, y packed: 1 byte
    /// within 0.5 m, at most 3) and yaw (2 bytes): 9 bytes on level ground, at most <see cref="MaxEntryBytes"/>.
    /// Reads into one reused list, so receiving allocates nothing.
    /// </summary>
    internal static class PlayerStatesBroadcastSerializers
    {
        /// <summary>Object id + x + y (packed, at most 3) + z + yaw.</summary>
        public const int MaxEntryBytes = 11;

        private const int MinEntryBytes = 9;

        /// <summary>
        /// Upper bound of everything in a states message but the entries: FishNet's broadcast header (packet id 2, key 2,
        /// packed length up to 5), tick 4, packed count up to 3, origin 3 x up to 4 (grid values up to 2^24).
        /// </summary>
        public const int MaxHeaderBytes = 2 + 2 + 5 + 4 + 3 + 3 * 4;

        public static void WritePlayerStatesBroadcast(this Writer writer, PlayerStatesBroadcast value)
        {
            writer.WriteTickUnpacked(value.Tick);
            var count = value.States?.Count ?? 0;
            writer.WriteUnsignedPackedWhole((ulong)count);
            if (count == 0)
            {
                return;
            }

            var origin = value.States[0].Feet;
            writer.WriteSignedPackedWhole(origin.x);
            writer.WriteSignedPackedWhole(origin.y);
            writer.WriteSignedPackedWhole(origin.z);
            for (var i = 0; i < count; i++)
            {
                var entry = value.States[i];
                writer.WriteUInt16Unpacked((ushort)entry.ObjectId);
                // FishNetPlayerStates.Send only puts entries in one message whose offsets fit (PoseQuantization.TakeChunk).
                writer.WriteInt16Unpacked(Offset(entry.Feet.x, origin.x));
                writer.WriteSignedPackedWhole(Offset(entry.Feet.y, origin.y));
                writer.WriteInt16Unpacked(Offset(entry.Feet.z, origin.z));
                writer.WriteUInt16Unpacked(entry.Yaw);
            }
        }

        private static short Offset(int value, int origin) =>
            (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, (long)value - origin));

        public static PlayerStatesBroadcast ReadPlayerStatesBroadcast(this Reader reader)
        {
            var states = FishNetPlayerStates.ReceiveBuffer;
            states.Clear();
            var tick = reader.ReadTickUnpacked();
            var count = (long)reader.ReadUnsignedPackedWhole();
            if (count > 0)
            {
                var origin = new UnityEngine.Vector3Int(ReadGrid(reader), ReadGrid(reader), ReadGrid(reader));
                if (count * MinEntryBytes > reader.Remaining)
                {
                    // Corrupt: read nothing more than is there.
                    count = reader.Remaining / MaxEntryBytes;
                }

                for (var i = 0; i < count; i++)
                {
                    var objectId = reader.ReadUInt16Unpacked();
                    var x = origin.x + reader.ReadInt16Unpacked();
                    var y = origin.y + (int)reader.ReadSignedPackedWhole();
                    var z = origin.z + reader.ReadInt16Unpacked();
                    states.Add(new QuantizedPose
                    {
                        ObjectId = objectId,
                        Feet = new UnityEngine.Vector3Int(x, y, z),
                        Yaw = reader.ReadUInt16Unpacked(),
                    });
                }
            }

            return new PlayerStatesBroadcast { Tick = tick, States = states };
        }

        private static int ReadGrid(Reader reader)
        {
            var value = reader.ReadSignedPackedWhole();
            return (int)Math.Max(-PoseQuantization.MaxGrid, Math.Min(PoseQuantization.MaxGrid, value));
        }

        public static void WritePlayerStatesAckBroadcast(this Writer writer, PlayerStatesAckBroadcast value)
        {
            writer.WriteTickUnpacked(value.Tick);
            var count = value.ObjectIds?.Count ?? 0;
            writer.WriteUnsignedPackedWhole((ulong)count);
            for (var i = 0; i < count; i++)
            {
                writer.WriteUInt16Unpacked((ushort)value.ObjectIds[i]);
            }
        }

        public static PlayerStatesAckBroadcast ReadPlayerStatesAckBroadcast(this Reader reader)
        {
            var ids = FishNetPlayerStates.AckReceiveBuffer;
            ids.Clear();
            var tick = reader.ReadTickUnpacked();
            var count = (long)reader.ReadUnsignedPackedWhole();
            count = Math.Min(count, reader.Remaining / 2);
            for (var i = 0; i < count; i++)
            {
                ids.Add(reader.ReadUInt16Unpacked());
            }

            return new PlayerStatesAckBroadcast { Tick = tick, ObjectIds = ids };
        }

        public static void WritePlayerStatesStopBroadcast(this Writer writer, PlayerStatesStopBroadcast value) =>
            writer.WriteUInt16Unpacked((ushort)value.ObjectId);

        public static PlayerStatesStopBroadcast ReadPlayerStatesStopBroadcast(this Reader reader) =>
            new PlayerStatesStopBroadcast { ObjectId = reader.ReadUInt16Unpacked() };
    }

    /// <summary>
    /// Remote-player state stream (ADR 001 M6). Server: after every tick, sends each client the players it observes
    /// (<see cref="PlayerStatesBroadcast"/>) and logs per player which ticks went to which client
    /// (<see cref="FishNetPredictedMotor.SentStates"/>, used by lag compensation). Client: hands each state to the
    /// player's <see cref="FishNetPredictedMotor"/>, which draws it interpolated at <see cref="FishNetRemoteView"/>, and
    /// acknowledges the first state it keeps of each player (<see cref="PlayerStatesAckBroadcast"/>) and reports when
    /// it despawns one (<see cref="PlayerStatesStopBroadcast"/>).
    /// Wired up by <see cref="FishNetSession"/>.
    /// </summary>
    public static class FishNetPlayerStates
    {
        /// <summary>Every this many ticks the per-player send logs forget clients that left long ago.</summary>
        private const uint PruneIntervalTicks = 64;

        private static readonly List<QuantizedPose> SendBuffer = new List<QuantizedPose>(32);
        private static readonly List<QuantizedPose> ChunkBuffer = new List<QuantizedPose>(32);
        private static readonly List<int> AckSendBuffer = new List<int>(8);

        internal static readonly List<QuantizedPose> ReceiveBuffer = new List<QuantizedPose>(32);
        internal static readonly List<int> AckReceiveBuffer = new List<int>(8);

        /// <summary>
        /// Most entries in one states message so it never exceeds <paramref name="mtu"/> (FishNet would otherwise send
        /// it split, and split messages go reliable and ordered: one lost datagram would hold back all later states).
        /// </summary>
        public static int MaxEntriesPerMessage(int mtu) =>
            Math.Max(1, (mtu - TransportManager.UNPACKED_TICK_LENGTH - PlayerStatesBroadcastSerializers.MaxHeaderBytes) /
                        PlayerStatesBroadcastSerializers.MaxEntryBytes);

        /// <summary>
        /// Server, after tick <paramref name="tick"/> was simulated: sends every remote client the states of the players
        /// it observes, except its own (it predicts that one). A host's local client gets nothing: it shows the live
        /// server state. The feet and yaw are quantized exactly as <see cref="FishNetPredictedMotor"/> records them for
        /// lag compensation.
        /// </summary>
        public static void Send(ServerManager server, uint tick)
        {
            var players = FishNetPredictedMotor.Spawned;
            if (players.Count == 0)
            {
                return;
            }

            var maxEntries = MaxEntriesPerMessage(
                server.NetworkManager.TransportManager.GetLowestMTU((byte)Channel.Unreliable));
            foreach (var connection in server.Clients.Values)
            {
                if (!connection.IsActive || !connection.IsAuthenticated || connection.IsLocalClient)
                {
                    continue;
                }

                SendBuffer.Clear();
                for (var i = 0; i < players.Count; i++)
                {
                    var player = players[i];
                    if (!player.IsSpawned || player.Owner == connection || !player.Observers.Contains(connection))
                    {
                        continue;
                    }

                    SendBuffer.Add(player.QuantizedState);
                    player.SentStates.OnSent(connection.ClientId, tick);
                }

                while (PoseQuantization.TakeChunk(SendBuffer, ChunkBuffer, maxEntries) > 0)
                {
                    server.Broadcast(connection, new PlayerStatesBroadcast { Tick = tick, States = ChunkBuffer },
                        requireAuthenticated: true, channel: Channel.Unreliable);
                }
            }

            if (tick % PruneIntervalTicks == 0u && tick > PruneIntervalTicks)
            {
                for (var i = 0; i < players.Count; i++)
                {
                    players[i].SentStates.Prune(tick - PruneIntervalTicks);
                }
            }

            SendBuffer.Clear();
            ChunkBuffer.Clear();
        }

        /// <summary>
        /// Client: a state message arrived. Players this client has not spawned (yet) are skipped. Players whose first
        /// (or an earlier) state this is are acknowledged to the server.
        /// </summary>
        public static void OnReceived(ClientManager client, PlayerStatesBroadcast message)
        {
            var states = message.States;
            if (states == null)
            {
                return;
            }

            var any = false;
            AckSendBuffer.Clear();
            for (var i = 0; i < states.Count; i++)
            {
                var entry = states[i];
                if (!FishNetPredictedMotor.TryGetSpawned(entry.ObjectId, out var player) ||
                    !player.AddRemoteState(message.Tick, PoseQuantization.FromGrid(entry.Feet),
                        PoseQuantization.UnpackYaw(entry.Yaw), out var earliest))
                {
                    continue;
                }

                any = true;
                if (earliest)
                {
                    AckSendBuffer.Add(entry.ObjectId);
                }
            }

            if (AckSendBuffer.Count > 0 && client != null && client.Started)
            {
                client.Broadcast(new PlayerStatesAckBroadcast { Tick = message.Tick, ObjectIds = AckSendBuffer },
                    Channel.Reliable);
            }

            AckSendBuffer.Clear();
            if (any)
            {
                FishNetRemoteView.OnStateReceived(message.Tick);
            }
        }

        /// <summary>Server: a client acknowledged the first states it keeps (<see cref="PlayerStatesAckBroadcast"/>).</summary>
        public static void OnAcknowledged(NetworkConnection connection, PlayerStatesAckBroadcast message)
        {
            var ids = message.ObjectIds;
            if (ids == null || connection == null)
            {
                return;
            }

            for (var i = 0; i < ids.Count; i++)
            {
                if (FishNetPredictedMotor.TryGetSpawned(ids[i], out var player) && player.IsSpawned)
                {
                    player.SentStates.OnAcknowledged(connection.ClientId, message.Tick);
                }
            }
        }

        /// <summary>
        /// Client: it despawned a remote player whose states it had acknowledged; tell the server it draws it nowhere
        /// any more (<see cref="PlayerStatesStopBroadcast"/>). Nothing is sent while the client is stopping.
        /// </summary>
        public static void SendStoppedDrawing(ClientManager client, int objectId)
        {
            if (client != null && client.Started)
            {
                client.Broadcast(new PlayerStatesStopBroadcast { ObjectId = objectId }, Channel.Reliable);
            }
        }

        /// <summary>Server: a client despawned a player (<see cref="PlayerStatesStopBroadcast"/>).</summary>
        public static void OnStoppedDrawing(NetworkConnection connection, PlayerStatesStopBroadcast message)
        {
            if (connection != null && FishNetPredictedMotor.TryGetSpawned(message.ObjectId, out var player) &&
                player.IsSpawned)
            {
                player.SentStates.OnStoppedDrawing(connection.ClientId);
            }
        }
    }
}
