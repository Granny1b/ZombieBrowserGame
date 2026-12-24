using System;
using System.Collections.Generic;
using FishNet.Connection;
using FishNet.Managing.Server;
using FishNet.Transporting;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Server: cuts off a client that floods it, limits the connections of one address and the number of players (ADR 036). The
    /// rules are <see cref="FloodRule"/>, <see cref="AddressLimit"/> and <see cref="PlayerCap"/>, the numbers
    /// <see cref="GuardOptions"/>. Adds itself to the NetworkManager like the chat.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FishNetGuard : MonoBehaviour
    {
        private const string LogTag = "[Guard]";
        private const double CheckSeconds = 1d;
        private const double QuietSeconds = 10d; // who is refused asks again and again: the counters have the rest

        private readonly List<int> _tooMany = new List<int>();
        private readonly List<int> _cut = new List<int>();
        private FishNetSession _session;
        private ServerManager _server;
        private FishNetCountingMultipass _multipass;
        private GuardOptions _options;
        private FloodRule _flood;
        private AddressLimit _addresses;
        private Func<int, PlayerIdentity, JoinRefusal> _gate;
        private double _checkedAt;
        private int _floods;
        private int _addressRefusals;
        private int _full;
        private double _addressTold;
        private double _fullTold;

        /// <summary>Places on this server; 0 = no limit.</summary>
        public static int MaxPlayers { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            var session = FindFirstObjectByType<FishNetSession>();
            if (session != null && session.GetComponent<FishNetGuard>() == null)
            {
                session.gameObject.AddComponent<FishNetGuard>();
            }
        }

        private void Awake()
        {
            _session = GetComponent<FishNetSession>();
            _server = GetComponent<ServerManager>();
            _multipass = GetComponent<FishNetCountingMultipass>();
            _gate = AskForPlace;
#if UNITY_SERVER || UNITY_EDITOR || DEVELOPMENT_BUILD
            FloodBot.InstallIfAsked(gameObject);
#endif
        }

        private void OnEnable()
        {
            _session.ServerStarting += OnServerStarting;
            _server.OnRemoteConnectionState += OnRemoteState;
        }

        private void OnDisable()
        {
            _session.ServerStarting -= OnServerStarting;
            _server.OnRemoteConnectionState -= OnRemoteState;
            if (PlayerServices.JoinGate == _gate)
            {
                PlayerServices.JoinGate = null;
            }

            FishNetServerStats.RemovePart("guard");
        }

        private void OnServerStarting(ServerStartOptions options)
        {
            var warnings = new List<string>();
            _options = GuardOptions.Parse(Environment.GetCommandLineArgs(), Environment.GetEnvironmentVariable, warnings);
            foreach (var warning in warnings)
            {
                Debug.LogWarning($"{LogTag} {warning}");
            }

            _flood = new FloodRule(_options);
            _addresses = new AddressLimit(_options.PerAddress);
            _tooMany.Clear();
            _checkedAt = Time.realtimeSinceStartupAsDouble;
            _floods = _addressRefusals = _full = 0;
            _addressTold = _fullTold = double.NegativeInfinity;
            MaxPlayers = _options.MaxPlayers;
            PlayerServices.JoinGate = _gate;
            FishNetServerStats.AddPart("guard", j => j.Append("{\"maxPlayers\":").Append(_options.MaxPlayers)
                .Append(",\"floods\":").Append(_floods).Append(",\"tooManyFromOneAddress\":").Append(_addressRefusals)
                .Append(",\"full\":").Append(_full).Append('}'));
            Debug.Log($"{LogTag} limits: {_options}");
        }

        private JoinRefusal AskForPlace(int clientId, PlayerIdentity who)
        {
            var answer = PlayerCap.Ask(PlayerServices.Directory, who, _options.MaxPlayers);
            if (answer != JoinRefusal.None)
            {
                _full++;
                if (IsTimeToTell(ref _fullTold))
                {
                    Debug.Log($"{LogTag} client {clientId} not let in: all {_options.MaxPlayers} places are taken ({_full} times so far)");
                }
            }

            return answer;
        }

        private static bool IsTimeToTell(ref double told)
        {
            var now = Time.realtimeSinceStartupAsDouble;
            if (now - told < QuietSeconds)
            {
                return false;
            }

            told = now;
            return true;
        }

        private void OnRemoteState(NetworkConnection connection, RemoteConnectionStateArgs args)
        {
            if (_flood == null)
            {
                return;
            }

            _flood.Forget(connection.ClientId); // its number may have been somebody else's
            if (args.ConnectionState != RemoteConnectionState.Started)
            {
                _addresses.Remove(connection.ClientId);
            }
            else if (_options.PerAddress > 0 && !_addresses.Add(connection.ClientId, connection.GetAddress()))
            {
                _tooMany.Add(connection.ClientId); // not here: others are still being told about this connection
            }
        }

        private void Update()
        {
            if (_flood == null || !_server.Started)
            {
                return;
            }

            foreach (var clientId in _tooMany)
            {
                RefuseConnection(clientId);
            }

            _tooMany.Clear();
            var now = Time.realtimeSinceStartupAsDouble;
            var seconds = now - _checkedAt;
            if (seconds < CheckSeconds)
            {
                return;
            }

            _checkedAt = now;
            if (_flood.IsOn && _multipass != null)
            {
                LookForFloods((float)seconds);
            }
        }

        private void RefuseConnection(int clientId)
        {
            if (!_server.Clients.TryGetValue(clientId, out var connection) || !connection.IsActive)
            {
                return;
            }

            _addressRefusals++;
            if (IsTimeToTell(ref _addressTold))
            {
                Debug.Log($"{LogTag} client {clientId} refused: more than {_options.PerAddress} connections from its address " +
                          $"({_addressRefusals} times so far)");
            }

            // Not ServerFull, after which a client waits long: connections that were lost still count until they time out, and a
            // player whose body stands in the world may be the one that is refused. There is often room again in a second.
            _server.Broadcast(connection, new JoinRefusedBroadcast { Reason = (byte)JoinRefusal.NotReady }, requireAuthenticated: false,
                Channel.Reliable);
            connection.Disconnect(false);
        }

        private void LookForFloods(float seconds)
        {
            _cut.Clear();
            foreach (var pair in _multipass.PerClientTotals)
            {
                if (_flood.IsFlood(pair.Key, pair.Value, seconds, out var rates, out var over))
                {
                    _cut.Add(pair.Key);
                    Debug.Log($"{LogTag} client {pair.Key} cut off: {rates.PacketsInPerSecond:0} messages and " +
                              $"{rates.BytesInPerSecond / 1024f:0} KB a second, for {over} s");
                }
            }

            foreach (var clientId in _cut)
            {
                if (_server.Clients.TryGetValue(clientId, out var connection))
                {
                    _floods++;
                    connection.Disconnect(true);
                }
            }
        }
    }
}
