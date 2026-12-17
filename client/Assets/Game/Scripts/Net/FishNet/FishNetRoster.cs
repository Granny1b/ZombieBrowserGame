using System.Collections.Generic;
using FishNet.Broadcast;
using FishNet.CodeGenerating;
using FishNet.Connection;
using FishNet.Managing.Client;
using FishNet.Managing.Server;
using FishNet.Serializing;
using FishNet.Transporting;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Server -> one client, reliable: what is new about who plays here (<see cref="RosterCodec"/>). Null after reading corrupt
    /// data.
    /// </summary>
    [UseGlobalCustomSerializer]
    public struct RosterBroadcast : IBroadcast
    {
        /// <summary>A reused list: use it at once.</summary>
        public List<RosterEntry> Entries;
    }

    internal static class RosterSerializers
    {
        private static readonly List<RosterEntry> Received = new List<RosterEntry>();

        private struct ByteWriter : IStateByteWriter
        {
            public Writer Writer;
            public void WriteByte(byte value) => Writer.WriteUInt8Unpacked(value);
        }

        private struct ByteReader : IStateByteReader
        {
            public Reader Reader;
            public int Remaining => Reader.Remaining;
            public byte ReadByte() => Reader.ReadUInt8Unpacked();
        }

        public static void WriteRosterBroadcast(this Writer writer, RosterBroadcast value)
        {
            var adapter = new ByteWriter { Writer = writer };
            RosterCodec.Write(ref adapter, value.Entries);
        }

        public static RosterBroadcast ReadRosterBroadcast(this Reader reader)
        {
            var adapter = new ByteReader { Reader = reader };
            return new RosterBroadcast { Entries = RosterCodec.Read(ref adapter, Received) ? Received : null };
        }
    }

    /// <summary>
    /// Tells every client who plays here: names, who is in its party, and whether it is an admin itself. Only when something
    /// changed. Adds itself to the NetworkManager like <see cref="FishNetInventory"/>.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FishNetRoster : MonoBehaviour
    {
        private readonly Roster _roster = new Roster();
        private readonly List<RosterEntry> _news = new List<RosterEntry>();
        private ServerManager _server;
        private ClientManager _client;
        private PlayerDirectory _players;
        private bool _isDirty;
        private bool _registered;
        private bool _warnedCorrupt;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            var session = FindFirstObjectByType<FishNetSession>();
            if (session != null && session.GetComponent<FishNetRoster>() == null)
            {
                session.gameObject.AddComponent<FishNetRoster>();
            }
        }

        private void Awake()
        {
            _server = GetComponent<ServerManager>();
            _client = GetComponent<ClientManager>();
            _players = PlayerServices.Directory;
            SharedContent.Set("roster", 1u); // raise it when the message changes
        }

        private void OnEnable()
        {
            _players.Joined += OnPlayer;
            _players.Changed += OnPlayer;
            _players.Gone += OnPlayer;
            _server.OnRemoteConnectionState += OnRemoteState;
            _server.OnServerConnectionState += OnServerState;
            _client.OnClientConnectionState += OnClientState;
            FishNetSession.ServerBeforeStates += SendNews;
        }

        private void Start()
        {
            _client.RegisterBroadcast<RosterBroadcast>(OnRoster);
            _registered = true;
        }

        private void OnDisable()
        {
            _players.Joined -= OnPlayer;
            _players.Changed -= OnPlayer;
            _players.Gone -= OnPlayer;
            _server.OnRemoteConnectionState -= OnRemoteState;
            _server.OnServerConnectionState -= OnServerState;
            _client.OnClientConnectionState -= OnClientState;
            FishNetSession.ServerBeforeStates -= SendNews;
        }

        private void OnDestroy()
        {
            if (_registered && _client != null)
            {
                _client.UnregisterBroadcast<RosterBroadcast>(OnRoster);
            }
        }

        // ------------------------------------------------------------------ server

        private void OnPlayer(PlayerRecord player) => _isDirty = true;

        private void OnRemoteState(NetworkConnection connection, RemoteConnectionStateArgs args)
        {
            if (args.ConnectionState == RemoteConnectionState.Stopped)
            {
                _roster.Forget(connection.ClientId);
            }
        }

        private void OnServerState(ServerConnectionStateArgs args)
        {
            if (!_server.IsAnyServerStarted())
            {
                _roster.Clear();
                _isDirty = false;
            }
        }

        private void SendNews(uint tick)
        {
            if (!_isDirty)
            {
                return;
            }

            _isDirty = false;
            var players = _players.All;
            for (var i = 0; i < players.Count; i++)
            {
                var reader = players[i];
                if (reader.ClientId < 0)
                {
                    continue;
                }

                if (!_server.Clients.TryGetValue(reader.ClientId, out var connection) || !connection.IsActive || !connection.IsAuthenticated)
                {
                    _isDirty = true; // not yet, or about to go
                }
                else if (_roster.Compose(_players, reader, _news))
                {
                    _server.Broadcast(connection, new RosterBroadcast { Entries = _news }, requireAuthenticated: true, Channel.Reliable);
                }
            }
        }

        // ------------------------------------------------------------------ client

        private void OnClientState(ClientConnectionStateArgs args) => ClientPlayers.Clear(); // a new connection knows nobody

        private void OnRoster(RosterBroadcast message, Channel channel)
        {
            if (message.Entries != null)
            {
                ClientPlayers.Apply(message.Entries);
            }
            else if (!_warnedCorrupt)
            {
                _warnedCorrupt = true;
                Debug.LogError("[Net] a roster message could not be read; are server and client the same version?");
            }
        }
    }
}
