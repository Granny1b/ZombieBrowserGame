using System;
using System.Collections.Generic;
using System.Globalization;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Managing.Client;
using FishNet.Managing.Server;
using FishNet.Transporting;
using FishNet.Transporting.Multipass;
using FishNet.Transporting.Tugboat;
using Game.Core;
using Game.Net.Combat;
using UnityEngine;
using BayouTransport = FishNet.Transporting.Bayou.Bayou;

namespace Game.Net.FishNet
{
    /// <summary>
    /// <see cref="INetworkSession"/>, <see cref="INetworkClock"/> and <see cref="INetStats"/> on top of FishNet.
    /// Lives on the NetworkManager object next to a <see cref="Multipass"/> with two transports:
    /// Bayou (WebSocket, <see cref="ServerStartOptions.Port"/>, browsers, the proxy and bots) and
    /// Tugboat (UDP, <see cref="ServerStartOptions.UdpPort"/>, desktop clients).
    /// Traffic numbers come from <see cref="FishNetCountingMultipass"/>; the server stats line is written by
    /// <see cref="FishNetServerStats"/>. Also wires up the remote-player state stream (<see cref="FishNetPlayerStates"/>):
    /// the server sends it after every tick, the client handles the broadcast, acknowledges first states and reports
    /// despawned players, the server handles the acknowledgements and the reports.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FishNetSession : MonoBehaviour, INetworkSession, INetworkClock, INetStats
    {
        private const string LogTag = "[Net]";

        private NetworkManager _networkManager;
        private ClientManager _clientManager;
        private ServerManager _serverManager;
        private Multipass _multipass;
        private FishNetCountingMultipass _counting;
        private BayouTransport _bayou;
        private Tugboat _tugboat;
        private Transport _clientTransport;

        private bool _sendingPlayerStates;
        private bool _broadcastRegistered;
        private bool _ackBroadcastRegistered;
        private bool _clientStopRequested;
        private bool _clientReachedStarted;
        private readonly TrafficRateMeter _clientTraffic = new TrafficRateMeter();
        private readonly TrafficRateMeter _serverTraffic = new TrafficRateMeter();
        private readonly PredictionErrorStats _prediction = new PredictionErrorStats();

        public NetRole Role
        {
            get
            {
                var server = ServerState == NetConnectionState.Started;
                var client = ClientState == NetConnectionState.Started;
                return server && client ? NetRole.Host : server ? NetRole.Server : client ? NetRole.Client : NetRole.None;
            }
        }

        public NetConnectionState ServerState { get; private set; }
        public NetConnectionState ClientState { get; private set; }
        public DisconnectReason LastDisconnectReason { get; private set; }
        public NetEndpoint? ClientEndpoint { get; private set; }

        /// <summary>Options of the last <see cref="StartServer"/> call (defaults before that).</summary>
        public ServerStartOptions ServerOptions { get; private set; } = new ServerStartOptions();
        public int ConnectedClientCount => _serverManager != null && _serverManager.Started
            ? _serverManager.Clients.Count
            : 0;

        public event Action<NetConnectionState> ClientStateChanged;
        public event Action<NetConnectionState> ServerStateChanged;

        /// <summary>In <see cref="StartServer"/>, after the ports are set and before anybody can connect: the last moment to set up the transports.</summary>
        public event Action<ServerStartOptions> ServerStarting;

        /// <summary>
        /// Server, once per tick: after every player moved and the damage and items of the tick are done, before any player
        /// state is sent or recorded. The place to move a player by hand: what is sent and what shots rewind to stay the same.
        /// </summary>
        public static event Action<uint> ServerBeforeStates
        {
            add => BeforeStates.Add(value);
            remove => BeforeStates.Remove(value);
        }

        private static readonly List<Action<uint>> BeforeStates = new List<Action<uint>>();
        private static readonly HashSet<Action<uint>> BrokenBeforeStates = new HashSet<Action<uint>>(); // told once each

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            BeforeStates.Clear();
            BrokenBeforeStates.Clear();
        }

        // INetworkClock
        public NetTick Tick => new NetTick(_networkManager != null ? _networkManager.TimeManager.Tick : 0u);
        public int TickRate => _networkManager != null ? _networkManager.TimeManager.TickRate : NetworkTimings.ServerTickRate;
        public double TickDelta => _networkManager != null ? _networkManager.TimeManager.TickDelta : NetworkTimings.ServerTickInterval;

        // INetStats
        public long RoundTripMs => ClientState == NetConnectionState.Started ? _networkManager.TimeManager.RoundTripTime : 0;
        public float PacketLossPercent => _clientTransport is Tugboat tugboat ? tugboat.GetPacketLoss(false) : -1f;
        public string TransportName => _clientTransport is Tugboat ? "UDP" : "WebSocket";
        public NetTrafficRates ClientTraffic => ClientState == NetConnectionState.Started ? _clientTraffic.Rates : default;
        public NetTrafficRates ServerTraffic => ServerState == NetConnectionState.Started ? _serverTraffic.Rates : default;
        public PredictionErrorStats Prediction => _prediction;

        private void Awake()
        {
            _networkManager = GetComponent<NetworkManager>();
            _multipass = GetComponent<Multipass>();
            _counting = _multipass as FishNetCountingMultipass;
            _bayou = GetComponent<BayouTransport>();
            _tugboat = GetComponent<Tugboat>();
            // Taken from the object, not from NetworkManager's properties: those are only set in its own Awake,
            // which may run after ours.
            _clientManager = GetComponent<ClientManager>();
            _serverManager = GetComponent<ServerManager>();
            if (_networkManager == null || _multipass == null || _bayou == null || _tugboat == null ||
                _clientManager == null || _serverManager == null)
            {
                Debug.LogError($"{LogTag} {nameof(FishNetSession)} needs NetworkManager, Client/ServerManager, Multipass, Bayou and Tugboat " +
                               "on the same object. Regenerate the scene (Tools → Setup → Create Grey-Box Scene).");
                enabled = false;
                return;
            }

            NetServices.Register(this, this, this);
        }

        private void OnEnable()
        {
            if (_clientManager == null || _serverManager == null)
            {
                return;
            }

            _clientManager.OnClientConnectionState += OnClientConnectionState;
            _serverManager.OnServerConnectionState += OnServerConnectionState;
            _serverManager.OnRemoteConnectionState += OnRemoteConnectionState;
        }

        private void Start()
        {
            // In Start, not OnEnable: the ClientManager needs its NetworkManager (set in NetworkManager.Awake).
            if (_clientManager != null)
            {
                _clientManager.RegisterBroadcast<PlayerStatesBroadcast>(OnPlayerStates);
                _clientManager.RegisterBroadcast<KillFeedBroadcast>(FishNetCombatOutput.OnKillFeed);
                _broadcastRegistered = true;
            }

            if (_serverManager != null)
            {
                _serverManager.RegisterBroadcast<PlayerStatesAckBroadcast>(OnPlayerStatesAck, requireAuthentication: true);
                _serverManager.RegisterBroadcast<PlayerStatesStopBroadcast>(OnPlayerStatesStop, requireAuthentication: true);
                _ackBroadcastRegistered = true;
            }
        }

        private void OnPlayerStates(PlayerStatesBroadcast message, Channel channel) =>
            FishNetPlayerStates.OnReceived(_clientManager, message);

        private void OnPlayerStatesAck(NetworkConnection connection, PlayerStatesAckBroadcast message, Channel channel) =>
            FishNetPlayerStates.OnAcknowledged(connection, message);

        private void OnPlayerStatesStop(NetworkConnection connection, PlayerStatesStopBroadcast message, Channel channel) =>
            FishNetPlayerStates.OnStoppedDrawing(connection, message);

        private void OnDisable()
        {
            if (_clientManager == null || _serverManager == null)
            {
                return;
            }

            _clientManager.OnClientConnectionState -= OnClientConnectionState;
            _serverManager.OnServerConnectionState -= OnServerConnectionState;
            _serverManager.OnRemoteConnectionState -= OnRemoteConnectionState;
            SetSendingPlayerStates(false);
        }

        private void OnDestroy()
        {
            if (_broadcastRegistered && _clientManager != null)
            {
                _clientManager.UnregisterBroadcast<PlayerStatesBroadcast>(OnPlayerStates);
                _clientManager.UnregisterBroadcast<KillFeedBroadcast>(FishNetCombatOutput.OnKillFeed);
            }

            if (_ackBroadcastRegistered && _serverManager != null)
            {
                _serverManager.UnregisterBroadcast<PlayerStatesAckBroadcast>(OnPlayerStatesAck);
                _serverManager.UnregisterBroadcast<PlayerStatesStopBroadcast>(OnPlayerStatesStop);
            }

            NetServices.Unregister(this);
        }

        // ------------------------------------------------------------------ INetworkSession

        public bool StartServer(ServerStartOptions options)
        {
            options ??= new ServerStartOptions();
            // Per-transport ports. ServerManager.StartConnection(port) would put the same port on both transports.
            _bayou.SetPort(options.Port);
            _tugboat.SetPort(options.UdpPort);
            ServerOptions = options;

            Debug.Log($"{LogTag} starting server {options.ServerId}: WebSocket port {options.Port}, UDP port {options.UdpPort} " +
                      $"({GameInfo.Describe()}, tick rate {_networkManager.TimeManager.TickRate})");
            ServerStarting?.Invoke(options);
            var started = _serverManager.StartConnection();
            if (!started)
            {
                Debug.LogError($"{LogTag} server failed to start.");
            }

            return started;
        }

        public bool StartClient(NetEndpoint endpoint)
        {
            if (endpoint.Transport == NetTransportKind.Udp)
            {
                if (Application.platform == RuntimePlatform.WebGLPlayer)
                {
                    Debug.LogError($"{LogTag} browsers cannot use UDP ({endpoint}); use a ws:// or wss:// address.");
                    return false;
                }

                _tugboat.SetClientAddress(endpoint.Host);
                _tugboat.SetPort(endpoint.Port);
                _clientTransport = _tugboat;
            }
            else
            {
                // Bayou reads these when the client starts. SetPort also changes its server port: harmless, because
                // a host's server is already listening (the port is read at server start) and on the same port.
                _bayou.SetUseWSS(endpoint.Secure);
                _bayou.SetClientAddress(endpoint.Host);
                _bayou.SetPort(endpoint.Port);
                _bayou.SetClientPath(endpoint.Path);
                _clientTransport = _bayou;
            }

            _multipass.SetClientTransport(_clientTransport);
            ClientEndpoint = endpoint;
            _clientStopRequested = false;
            _clientReachedStarted = false;

            Debug.Log($"{LogTag} connecting to {endpoint} ({TransportName})");
            // No-argument overload: the address/port overloads would set them on every Multipass transport.
            return _clientManager.StartConnection();
        }

        public bool StartHost(ServerStartOptions options)
        {
            options ??= new ServerStartOptions();
            return StartServer(options) &&
                   StartClient(new NetEndpoint(NetTransportKind.WebSocket, false, "localhost", options.Port, "/"));
        }

        public void StopClient()
        {
            _clientStopRequested = true;
            _clientManager.StopConnection();
        }

        public void StopServer() => _serverManager.StopConnection(true);

        // ------------------------------------------------------------------ FishNet events

        private void OnClientConnectionState(ClientConnectionStateArgs args)
        {
            var state = Map(args.ConnectionState);
            if (state == ClientState)
            {
                return;
            }

            ClientState = state;
            if (state == NetConnectionState.Started)
            {
                _clientReachedStarted = true;
                LastDisconnectReason = DisconnectReason.None;
                _prediction.Reset();
                FishNetRemoteView.Reset(); // the new server's ticks may start again at 0
                if (_counting != null)
                {
                    _clientTraffic.Restart(_counting.ClientTotals, Time.unscaledTime);
                }
            }
            else if (state == NetConnectionState.Stopped)
            {
                LastDisconnectReason = _clientStopRequested ? DisconnectReason.LocalStop
                    : _clientReachedStarted ? DisconnectReason.ConnectionLost
                    : DisconnectReason.ConnectFailed;
                NetServices.LocalPlayer = null;
            }

            var detail = state == NetConnectionState.Stopped ? $" ({LastDisconnectReason})" : string.Empty;
            Debug.Log($"{LogTag} client {state}{detail}: {ClientEndpoint}");
            ClientStateChanged?.Invoke(state);
        }

        private void OnServerConnectionState(ServerConnectionStateArgs args)
        {
            // Multipass reports each transport; the server counts as started while any transport is.
            var transport = args.TransportIndex >= 0 && args.TransportIndex < _multipass.Transports.Count
                ? _multipass.Transports[args.TransportIndex].GetType().Name
                : args.TransportIndex.ToString(CultureInfo.InvariantCulture);
            Debug.Log($"{LogTag} server transport {transport}: {args.ConnectionState}");

            var state = _serverManager.IsAnyServerStarted() ? NetConnectionState.Started : Map(args.ConnectionState);
            if (state == ServerState)
            {
                return;
            }

            ServerState = state;
            if (state == NetConnectionState.Started || state == NetConnectionState.Stopped)
            {
                // FishNet's tick clock restarts at 0 with every server start in this process; recorded hitbox
                // poses from a previous server would be newer than the new ticks (and are stale anyway).
                NetServices.HitValidation?.Reset();
                NetServices.Damage?.Reset();
                SetSendingPlayerStates(state == NetConnectionState.Started);
            }

            ServerStateChanged?.Invoke(state);
        }

        /// <summary>
        /// Server: send the player states after every tick. Subscribed when the server starts, before any player spawns,
        /// so it runs before the players' own post-tick; it reads <see cref="FishNetPredictedMotor.State"/>, which is
        /// final once the tick was simulated, so the order does not change what is sent.
        /// </summary>
        private void SetSendingPlayerStates(bool send)
        {
            var timeManager = _networkManager != null ? _networkManager.TimeManager : null;
            if (send == _sendingPlayerStates || timeManager == null)
            {
                return;
            }

            if (send)
            {
                timeManager.OnPostTick += RunCombat; // before the states: a death is known in the tick it happened
                timeManager.OnPostTick += SendPlayerStates;
            }
            else
            {
                timeManager.OnPostTick -= RunCombat;
                timeManager.OnPostTick -= SendPlayerStates;
            }

            _sendingPlayerStates = send;
        }

        private void SendPlayerStates() => FishNetPlayerStates.Send(_serverManager, _networkManager.TimeManager.Tick);

        /// <summary>
        /// Server, after every tick (ADR 005 W7, W9): every projectile in flight flies its chord of this tick, then the
        /// damage service applies the tick's hits in one deterministic batch (same-tick trades) and reports damage and
        /// deaths through <see cref="FishNetCombatOutput"/>. Runs before the players' own post-tick recorded this tick's
        /// poses; projectiles rewind to older view times only, so they never need them.
        /// </summary>
        private void RunCombat()
        {
            var tick = (uint)_networkManager.TimeManager.Tick;
            NetServices.HitValidation?.Tick(tick);
            CrowdServices.Server?.Tick(tick); // zombies (ADR 006): their damage, their step, their attacks on players
            var damage = NetServices.Damage;
            if (damage != null)
            {
                Drown(tick, damage);
                _combatOutput ??= new FishNetCombatOutput(_serverManager);
                damage.Flush(tick, _combatOutput);
            }

            FishNetInventory.ServerTick(tick); // after the deaths of this tick (ADR 007)
            for (var i = 0; i < BeforeStates.Count; i++)
            {
                var feature = BeforeStates[i];
                try
                {
                    feature(tick);
                }
                catch (Exception wrong)
                {
                    // A feature's mistake must stop neither the other features nor the player states of everybody.
                    if (BrokenBeforeStates.Add(feature))
                    {
                        Debug.LogException(wrong);
                    }
                }
            }
        }

        private FishNetCombatOutput _combatOutput;
        private readonly Drowning _drowning = new Drowning();

        /// <summary>Maps with water (<see cref="MapInfo.DrownHeight"/>): a player that stays under it dies.</summary>
        private void Drown(uint tick, IDamageService damage)
        {
            var map = MapInfo.Active;
            if (map == null)
            {
                return;
            }

            var players = FishNetPredictedMotor.Spawned;
            for (var i = 0; i < players.Count; i++)
            {
                var player = players[i];
                if (!player.IsSpawned || player.Combat == null || player.Combat.ServerDead)
                {
                    _drowning.Forget(player.ObjectId);
                }
                else if (_drowning.Step(player.ObjectId, player.State.Position.y, map.DrownHeight))
                {
                    damage.OnHit(new ShotHit
                    {
                        AttackerId = -1, AttackerClientId = KillFeed.WaterClientId, VictimId = player.ObjectId,
                        Region = HitboxRegion.Torso, Kind = ShotKind.Melee, InputTick = tick, ShotServerTick = tick,
                        WeaponIndex = -1, AmmoKey = -1, Origin = player.State.Position, VictimFeet = player.State.Position,
                    }, new WeaponSettings
                    {
                        DamageCentiHp = damage.Rules.MaxHealthCentiHp, HeadPermille = 1000, TorsoPermille = 1000,
                        LegsPermille = 1000, AmmoDamagePermille = 1000, PelletCount = 1,
                        ArmorPenetrationPermille = 1000, // no vest helps against water
                    });
                }
            }
        }

        private void OnRemoteConnectionState(NetworkConnection connection, RemoteConnectionStateArgs args)
        {
            if (args.ConnectionState == RemoteConnectionState.Started)
            {
                Debug.Log($"{LogTag} client {connection.ClientId} connected from {connection.GetAddress()} " +
                          $"via {TransportNameAt(args.TransportIndex)} ({_serverManager.Clients.Count} connected)");
            }
            else
            {
                // FishNet despawns the objects the client owned (its player) right after this.
                Debug.Log($"{LogTag} client {connection.ClientId} disconnected " +
                          $"({Math.Max(0, _serverManager.Clients.Count - 1)} left)");
            }
        }

        // ------------------------------------------------------------------ traffic rates

        private void Update()
        {
            if (_counting == null)
            {
                return;
            }

            var now = Time.unscaledTime;
            _clientTraffic.Update(_counting.ClientTotals, now);
            _serverTraffic.Update(_counting.ServerTotals, now);
        }

        private string TransportNameAt(int index) =>
            index >= 0 && index < _multipass.Transports.Count
                ? (_multipass.Transports[index] is Tugboat ? "UDP" : "WebSocket")
                : "?";

        private static NetConnectionState Map(LocalConnectionState state)
        {
            switch (state)
            {
                case LocalConnectionState.Starting: return NetConnectionState.Starting;
                case LocalConnectionState.Started: return NetConnectionState.Started;
                case LocalConnectionState.Stopping: return NetConnectionState.Stopping;
                default: return NetConnectionState.Stopped;
            }
        }
    }
}
