using System.Collections.Generic;
using FishNet.Broadcast;
using FishNet.CodeGenerating;
using FishNet.Managing.Server;
using FishNet.Serializing;
using FishNet.Transporting;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>One player's authoritative state in a <see cref="PlayerStatesBroadcast"/>.</summary>
    public struct PlayerStateEntry
    {
        public int ObjectId;
        public Vector3 Feet;

        /// <summary>Yaw packed into 16 bits (<see cref="FishNetPlayerStates.PackYaw"/>).</summary>
        public ushort PackedYaw;
    }

    /// <summary>
    /// Server to one client, every tick: where each player it observes (except its own) stands after
    /// <see cref="Tick"/>. One message per client and tick instead of one RPC per player: a broadcast always carries
    /// its length, so FishNet skips it as a whole when nobody handles it, and the client skips the entries of players
    /// it has not spawned (yet) or has despawned. An unreliable ObserversRpc for an object the client cannot find
    /// instead discards the rest of the datagram (FishNet Packets.GetPacketLength: unreliable RPCs have no length,
    /// ManagedObjects.SkipDataLength then clears the reader), which on Tugboat (UDP) would drop every other player's
    /// state behind it whenever a spawn arrives late or a datagram arrives after a despawn.
    /// </summary>
    [UseGlobalCustomSerializer]
    public struct PlayerStatesBroadcast : IBroadcast
    {
        public uint Tick;

        /// <summary>Reused buffers (send: the sender's, receive: <see cref="FishNetPlayerStates"/>'); read it at once.</summary>
        public List<PlayerStateEntry> States;
    }

    /// <summary>
    /// Custom serializer: 4 bytes tick, packed count, then per player the object id (2 bytes: FishNet object ids are
    /// below <c>ushort.MaxValue</c>, NetworkObject.UNSET_OBJECTID_VALUE), feet (12 bytes) and yaw (2 bytes), 16 bytes
    /// each. Reads into one reused list, so receiving allocates nothing.
    /// </summary>
    internal static class PlayerStatesBroadcastSerializers
    {
        /// <summary>Object id + feet + yaw.</summary>
        private const int EntryBytes = 16;

        public static void WritePlayerStatesBroadcast(this Writer writer, PlayerStatesBroadcast value)
        {
            writer.WriteTickUnpacked(value.Tick);
            var count = value.States?.Count ?? 0;
            writer.WriteUnsignedPackedWhole((ulong)count);
            for (var i = 0; i < count; i++)
            {
                var entry = value.States[i];
                writer.WriteUInt16Unpacked((ushort)entry.ObjectId);
                writer.WriteVector3Unpacked(entry.Feet);
                writer.WriteUInt16Unpacked(entry.PackedYaw);
            }
        }

        public static PlayerStatesBroadcast ReadPlayerStatesBroadcast(this Reader reader)
        {
            var states = FishNetPlayerStates.ReceiveBuffer;
            states.Clear();
            var tick = reader.ReadTickUnpacked();
            var count = (long)reader.ReadUnsignedPackedWhole();
            if (count * EntryBytes > reader.Remaining)
            {
                // Corrupt: read nothing more than is there.
                count = reader.Remaining / EntryBytes;
            }

            for (var i = 0; i < count; i++)
            {
                states.Add(new PlayerStateEntry
                {
                    ObjectId = reader.ReadUInt16Unpacked(),
                    Feet = reader.ReadVector3Unpacked(),
                    PackedYaw = reader.ReadUInt16Unpacked(),
                });
            }

            return new PlayerStatesBroadcast { Tick = tick, States = states };
        }
    }

    /// <summary>
    /// Remote-player state stream (ADR 001 M6). Server: after every tick, sends each client one
    /// <see cref="PlayerStatesBroadcast"/> with the players it observes and logs per player which ticks went to which
    /// client (<see cref="FishNetPredictedMotor.SentStates"/>, used by lag compensation). Client: hands each state to
    /// the player's <see cref="FishNetPredictedMotor"/>, which draws it interpolated at <see cref="FishNetRemoteView"/>.
    /// Wired up by <see cref="FishNetSession"/>.
    /// </summary>
    public static class FishNetPlayerStates
    {
        /// <summary>Every this many ticks the per-player send logs forget clients that left long ago.</summary>
        private const uint PruneIntervalTicks = 64;

        private static readonly List<PlayerStateEntry> SendBuffer = new List<PlayerStateEntry>(32);

        internal static readonly List<PlayerStateEntry> ReceiveBuffer = new List<PlayerStateEntry>(32);

        public static ushort PackYaw(float yaw) => (ushort)Mathf.RoundToInt(Mathf.Repeat(yaw, 360f) * (65536f / 360f));

        public static float UnpackYaw(ushort yaw) => yaw * (360f / 65536f);

        /// <summary>
        /// Server, after tick <paramref name="tick"/> was simulated: sends every remote client the states of the players
        /// it observes, except its own (it predicts that one). A host's local client gets nothing: it shows the live
        /// server state.
        /// </summary>
        public static void Send(ServerManager server, uint tick)
        {
            var players = FishNetPredictedMotor.Spawned;
            if (players.Count == 0)
            {
                return;
            }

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

                    var state = player.State;
                    SendBuffer.Add(new PlayerStateEntry
                    {
                        ObjectId = player.ObjectId,
                        Feet = state.Position,
                        PackedYaw = PackYaw(state.Yaw),
                    });
                    player.SentStates.OnSent(connection.ClientId, tick);
                }

                if (SendBuffer.Count > 0)
                {
                    server.Broadcast(connection, new PlayerStatesBroadcast { Tick = tick, States = SendBuffer },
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
        }

        /// <summary>Client: a state message arrived. Players this client has not spawned (yet) are skipped.</summary>
        public static void OnReceived(PlayerStatesBroadcast message, Channel channel)
        {
            var states = message.States;
            if (states == null)
            {
                return;
            }

            var any = false;
            for (var i = 0; i < states.Count; i++)
            {
                var entry = states[i];
                if (FishNetPredictedMotor.TryGetSpawned(entry.ObjectId, out var player) &&
                    player.AddRemoteState(message.Tick, entry.Feet, UnpackYaw(entry.PackedYaw)))
                {
                    any = true;
                }
            }

            if (any)
            {
                FishNetRemoteView.OnStateReceived(message.Tick);
            }
        }
    }
}
