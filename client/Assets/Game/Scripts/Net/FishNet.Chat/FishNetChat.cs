using System;
using System.Collections.Generic;
using FishNet.Connection;
using FishNet.Managing.Client;
using FishNet.Managing.Logging;
using FishNet.Managing.Server;
using FishNet.Transporting;
using Game.Chat;
using UnityEngine;

namespace Game.Net.FishNet.Chat
{
    /// <summary>
    /// The only place where the chat meets FishNet and the player directory (ADR 016). Adds itself to the NetworkManager at
    /// start, like the zombies. Server: gives every message to the <see cref="IChatServer"/> when it arrives and sends the
    /// line to its readers; there is nothing to do in a tick. Client: feeds <see cref="ClientChat.Local"/>.
    /// What players write must never reach a log.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FishNetChat : MonoBehaviour, IChatLink
    {
        private const string LogTag = "[Chat]";
        private const double SecondsPerReport = 60d;

        private readonly List<int> _readers = new List<int>();
        private readonly HashSet<NetworkConnection> _connections = new HashSet<NetworkConnection>();
        private readonly ChatMessage _answer = new ChatMessage();
        private ClientManager _client;
        private ServerManager _serverManager;
        private IChatPeople _people;
        private IChatServer _server;
        private bool _registered;
        private bool _warnedCorrupt;
        private ChatStats _reported;
        private double _reportedAt;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            var session = FindFirstObjectByType<FishNetSession>();
            if (session != null && session.GetComponent<FishNetChat>() == null)
            {
                session.gameObject.AddComponent<FishNetChat>();
            }
        }

        private void Awake()
        {
            _client = GetComponent<ClientManager>();
            _serverManager = GetComponent<ServerManager>();
            _people = new ChatPeople(PlayerServices.Directory);
            SharedContent.Set("chat", ChatRules.Version);
            ClientChat.Local.Clear();
            ClientChat.Local.Link = this;
        }

        private void OnEnable()
        {
            _serverManager.OnServerConnectionState += OnServerState;
            _client.OnClientConnectionState += OnClientState;
            ClientPlayers.Changed += OnNames;
        }

        private void Start()
        {
            _client.RegisterBroadcast<ChatLineBroadcast>(OnLine); // in Start: the managers need their NetworkManager
            _serverManager.RegisterBroadcast<ChatSendBroadcast>(OnSend, requireAuthentication: true);
            _registered = true;
            if (ChatBot.TryParse(Environment.GetCommandLineArgs(), out var seconds))
            {
                gameObject.AddComponent<ChatBot>().Begin(_client, seconds);
            }
        }

        private void OnDisable()
        {
            _serverManager.OnServerConnectionState -= OnServerState;
            _client.OnClientConnectionState -= OnClientState;
            ClientPlayers.Changed -= OnNames;
            StopServer();
        }

        private void OnDestroy()
        {
            if (_registered && _client != null && _serverManager != null)
            {
                _client.UnregisterBroadcast<ChatLineBroadcast>(OnLine);
                _serverManager.UnregisterBroadcast<ChatSendBroadcast>(OnSend);
            }

            if (ReferenceEquals(ClientChat.Local.Link, this))
            {
                ClientChat.Local.Link = null;
            }
        }

        // ------------------------------------------------------------------ server

        private void OnServerState(ServerConnectionStateArgs args)
        {
            if (!_serverManager.IsAnyServerStarted())
            {
                StopServer();
            }
            else if (_server == null && args.ConnectionState == LocalConnectionState.Started)
            {
                _server = ChatServerFactory.Create();
                _reported = default;
                _reportedAt = Time.realtimeSinceStartupAsDouble;
                if (_server == null)
                {
                    Debug.LogError($"{LogTag} this build has no chat server; nobody can write.");
                }
            }
        }

        private void StopServer()
        {
            if (_server != null)
            {
                Report(Time.realtimeSinceStartupAsDouble);
                _server = null;
            }
        }

        private void OnSend(NetworkConnection connection, ChatSendBroadcast message, Channel channel)
        {
            if (_server == null || !connection.IsActive) // what was still in the buffer of somebody we just cut off
            {
                return;
            }

            var now = Time.realtimeSinceStartupAsDouble;
            var answer = _server.Receive(connection.ClientId, message.Message, _people, now, _readers);
            if (_readers.Count > 0)
            {
                SendLine(message.Message);
            }
            else if (answer == ChatNotice.Flooding)
            {
                // Logged here: a server build leaves out what FishNet says below an error.
                Debug.LogWarning($"{LogTag} client {connection.ClientId} floods the chat and is cut off.");
                connection.Kick(KickReason.ExploitAttempt, LoggingType.Off);
            }
            else if (answer != ChatNotice.None)
            {
                _answer.Notice = answer;
                Send(connection, _answer);
            }

            if (now - _reportedAt >= SecondsPerReport)
            {
                Report(now);
            }
        }

        private void SendLine(ChatMessage line)
        {
            _connections.Clear();
            for (var i = 0; i < _readers.Count; i++)
            {
                if (!_serverManager.Clients.TryGetValue(_readers[i], out var reader) || !reader.IsActive || !reader.IsAuthenticated)
                {
                    continue;
                }

                if (reader.IsLocalClient)
                {
                    Show(line); // a host's own player
                }
                else
                {
                    _connections.Add(reader);
                }
            }

            if (_connections.Count > 0)
            {
                _serverManager.Broadcast(_connections, new ChatLineBroadcast { Message = line }, requireAuthenticated: true, Channel.Reliable);
                _connections.Clear();
            }
        }

        private void Send(NetworkConnection reader, ChatMessage message)
        {
            if (reader.IsLocalClient)
            {
                Show(message);
            }
            else if (reader.IsActive && reader.IsAuthenticated)
            {
                _serverManager.Broadcast(reader, new ChatLineBroadcast { Message = message }, requireAuthenticated: true, Channel.Reliable);
            }
        }

        /// <summary>Counts only (C8). With the next line or at the end, so there is no work and no log while nobody writes.</summary>
        private void Report(double now)
        {
            var all = _server.Stats;
            var last = _reported;
            _reported = all;
            var seconds = now - _reportedAt;
            _reportedAt = now;
            if (all.Lines + all.TooFast + all.Muted + all.NotPossible + all.Broken >
                last.Lines + last.TooFast + last.Muted + last.NotPossible + last.Broken)
            {
                Debug.Log($"{LogTag} last {seconds:0} s: {all.Lines - last.Lines} lines, refused: {all.TooFast - last.TooFast} too fast, " +
                          $"{all.Muted - last.Muted} muted, {all.NotPossible - last.NotPossible} without party or body, " +
                          $"{all.Broken - last.Broken} broken; cut off: {all.CutOff - last.CutOff}");
            }
        }

        // ------------------------------------------------------------------ client

        private void OnClientState(ClientConnectionStateArgs args)
        {
            if (args.ConnectionState == LocalConnectionState.Started)
            {
                ClientChat.Local.Clear();
            }
        }

        private void OnNames() => ClientChat.Local.FindNames(ClientPlayers.NameOf);

        private void OnLine(ChatLineBroadcast message, Channel channel)
        {
            if (message.Message != null)
            {
                Show(message.Message);
            }
            else if (!_warnedCorrupt)
            {
                _warnedCorrupt = true;
                Debug.LogError($"{LogTag} a line could not be read; are server and client the same version?");
            }
        }

        private static void Show(ChatMessage message) =>
            ClientChat.Local.Apply(message, ClientPlayers.NameOf(message.Writer), Time.unscaledTimeAsDouble);

        int IChatLink.ClientId => IsIn ? _client.Connection.ClientId : -1;

        private bool IsIn => _client != null && _client.Started && _client.Connection.IsAuthenticated;

        bool IChatLink.Send(ChatMessage message)
        {
            // Not before the server has let this client in: FishNet takes that for an attack and cuts the connection.
            if (!IsIn)
            {
                return false;
            }

            _client.Broadcast(new ChatSendBroadcast { Message = message }, Channel.Reliable);
            return true;
        }
    }
}
