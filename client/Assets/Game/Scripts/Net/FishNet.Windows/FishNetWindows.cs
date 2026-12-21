using System;
using System.Collections.Generic;
using FishNet.Connection;
using FishNet.Managing.Client;
using FishNet.Managing.Server;
using FishNet.Transporting;
using Game.Core;
using Game.Net.Combat;
using Game.Windows;
using UnityEngine;
using UnityEngine.Scripting;

// Nothing references this assembly: it installs itself, so the linker has to be told to keep it.
[assembly: AlwaysLinkAssembly]

namespace Game.Net.FishNet.Windows
{
    /// <summary>
    /// The only place where the breakable windows meet FishNet (ADR 024 W10). Adds itself to the NetworkManager like
    /// <c>FishNetSurvival</c>. Sets the join hash part <c>windows</c>. Server: makes the window service, gives it every
    /// attack's air (<see cref="ShotPasses.Sink"/>), ticks it in <see cref="FishNetSession.ServerBeforeStates"/>, sends each
    /// authenticated client the broken bits when they changed or it has none yet, and adds <c>windows</c> to the server stats.
    /// Client: keeps <see cref="WindowClient"/> and, where something is drawn, <see cref="WindowViews"/>.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FishNetWindows : MonoBehaviour
    {
        private const string LogTag = "[Windows]";

        private struct Sent
        {
            public int Version;
            public ulong Broken;
        }

        private readonly Dictionary<int, Sent> _sent = new Dictionary<int, Sent>();
        private readonly List<Vector3> _players = new List<Vector3>(64);

        private ServerManager _serverManager;
        private ClientManager _client;
        private BreakableWindow[] _windows = Array.Empty<BreakableWindow>();
        private WindowCatalog _catalog;
        private WindowClient _windowClient;
        private WindowViews _views;
        private IWindowServer _service;
        private bool _registered;
        private bool _warnedCorrupt;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            var session = FindFirstObjectByType<FishNetSession>();
            if (session != null && session.GetComponent<FishNetWindows>() == null)
            {
                session.gameObject.AddComponent<FishNetWindows>();
            }
        }

        private void Awake()
        {
            _serverManager = GetComponent<ServerManager>();
            _client = GetComponent<ClientManager>();
            _catalog = WindowCatalog.Load();
            try
            {
                _windows = WindowSet.Collect();
            }
            catch (InvalidOperationException e)
            {
                Debug.LogError($"{LogTag} {e.Message} The windows are off.");
                _windows = Array.Empty<BreakableWindow>();
            }

            // The windows' places, kinds and boxes and the message bytes: a server and a page of other maps refuse each other.
            SharedContent.Set("windows", WindowSet.Hash(_windows, _catalog));
            if (_serverManager == null || _client == null)
            {
                Debug.LogError($"{LogTag} no NetworkManager; the windows never break.");
                enabled = false;
                return;
            }

            if (_windows.Length > 0 && _catalog == null)
            {
                Debug.LogError($"{LogTag} the map has {_windows.Length} windows but this build has no window catalog; they never break.");
            }
        }

        private void OnEnable()
        {
            if (_serverManager == null || _client == null)
            {
                return;
            }

            _serverManager.OnServerConnectionState += OnServerState;
            _serverManager.OnRemoteConnectionState += OnRemoteState;
            _client.OnClientConnectionState += OnClientState;
        }

        private void Start()
        {
            if (_client == null || _windows.Length == 0)
            {
                return;
            }

            if (!GameInfo.IsDedicatedServer && !Application.isBatchMode)
            {
                _views = WindowViews.Create(_windows, _catalog);
            }

            _windowClient = new WindowClient(_windows, _views) { OwnsColliders = _service == null };
            _client.RegisterBroadcast<WindowBroadcast>(OnWindows);
            _registered = true;
        }

        private void OnDisable()
        {
            if (_serverManager == null || _client == null)
            {
                return;
            }

            _serverManager.OnServerConnectionState -= OnServerState;
            _serverManager.OnRemoteConnectionState -= OnRemoteState;
            _client.OnClientConnectionState -= OnClientState;
            StopServer();
        }

        private void OnDestroy()
        {
            if (_registered && _client != null)
            {
                _client.UnregisterBroadcast<WindowBroadcast>(OnWindows);
            }

            if (_views != null)
            {
                Destroy(_views.gameObject);
            }
        }

        // ------------------------------------------------------------------ server

        private void OnServerState(ServerConnectionStateArgs args)
        {
            if (!_serverManager.IsAnyServerStarted())
            {
                StopServer();
            }
            else if (args.ConnectionState == LocalConnectionState.Started)
            {
                StartServer();
            }
        }

        private void StartServer()
        {
            if (_service != null || _windows.Length == 0 || _catalog == null)
            {
                return; // Multipass reports every transport
            }

            var warnings = new List<string>();
            var options = WindowLaunchOptions.Parse(Environment.GetCommandLineArgs(), warnings);
            foreach (var warning in warnings)
            {
                Debug.LogWarning($"{LogTag} {warning}");
            }

            try
            {
                _service = WindowServerFactory.Create(_windows, _catalog, options, () => Time.realtimeSinceStartupAsDouble, MakeNoise);
            }
            catch (Exception e)
            {
                Debug.LogError($"{LogTag} {e.GetBaseException().Message} The windows never break.");
                return;
            }

            if (_service == null)
            {
                Debug.LogError($"{LogTag} this build has no window service; the windows never break.");
                return;
            }

            if (_windowClient != null)
            {
                _windowClient.OwnsColliders = false; // a host: the service switches them
            }

            _sent.Clear();
            ShotPasses.Sink = _service;
            FishNetSession.ServerBeforeStates += ServerTick;
            FishNetServerStats.AddPart("windows", _service.AppendJson);
            var rules = _catalog.Rules;
            Debug.Log($"{LogTag} server: {_windows.Length} breakable window(s)" + (options.Off
                ? ", OFF (-windows off): nothing breaks"
                : options.RepairSeconds > 0f
                    ? $", TEST repair after {options.RepairSeconds:0.#} s even with players near"
                    : $", whole again after {rules.RepairSeconds / 60f:0.#} min with nobody within {rules.KeepAwayM:0} m"));
        }

        private void StopServer()
        {
            if (_service == null)
            {
                return;
            }

            FishNetSession.ServerBeforeStates -= ServerTick;
            FishNetServerStats.RemovePart("windows");
            if (ReferenceEquals(ShotPasses.Sink, _service))
            {
                ShotPasses.Sink = null;
            }

            _service.End();
            _service = null;
            _sent.Clear();
            if (_windowClient != null)
            {
                _windowClient.OwnsColliders = true;
                _windowClient.Reset();
            }
        }

        private static void MakeNoise(int entityId, Vector3 place, float metres) => CrowdServices.Server?.MakeNoise(entityId, place, metres);

        private void ServerTick(uint tick)
        {
            _players.Clear();
            var motors = FishNetPredictedMotor.Spawned;
            for (var i = 0; i < motors.Count; i++)
            {
                var motor = motors[i];
                if (motor != null && motor.IsSpawned && (motor.Combat == null || !motor.Combat.ServerDead))
                {
                    _players.Add(motor.State.Position);
                }
            }

            _service.Tick(tick, _players);
            Send();
        }

        /// <summary>To every authenticated client whose last message is older than the state; once per tick at most.</summary>
        private void Send()
        {
            var version = _service.Version;
            var broken = _service.Broken;
            foreach (var pair in _serverManager.Clients)
            {
                var connection = pair.Value;
                if (connection == null || !connection.IsActive || !connection.IsAuthenticated)
                {
                    continue;
                }

                var known = _sent.TryGetValue(pair.Key, out var last);
                if (known && last.Version == version)
                {
                    continue;
                }

                // Fresh = broke since this client's last message; a new client sees the state as it is, without shatters.
                var fresh = known ? broken & ~last.Broken : 0UL;
                _sent[pair.Key] = new Sent { Version = version, Broken = broken };
                if (connection.IsLocalClient)
                {
                    Apply(_windows.Length, broken, fresh); // a host's own view
                }
                else
                {
                    _serverManager.Broadcast(connection,
                        new WindowBroadcast { Count = _windows.Length, Broken = broken, Fresh = fresh, Valid = true },
                        requireAuthenticated: true, Channel.Reliable);
                }
            }

        }

        /// <summary>A client id can come back for somebody else: what was sent to the old one says nothing.</summary>
        private void OnRemoteState(NetworkConnection connection, RemoteConnectionStateArgs args) => _sent.Remove(connection.ClientId);

        // ------------------------------------------------------------------ client

        private void OnClientState(ClientConnectionStateArgs args)
        {
            if (args.ConnectionState == LocalConnectionState.Stopped)
            {
                _windowClient?.Reset(); // offline: as in the scene; the next connection gets the state anew
            }
        }

        private void OnWindows(WindowBroadcast message, Channel channel)
        {
            if (!message.Valid || !Apply(message.Count, message.Broken, message.Fresh))
            {
                if (!_warnedCorrupt)
                {
                    _warnedCorrupt = true;
                    Debug.LogError($"{LogTag} a window message could not be read; are server and client the same version?");
                }
            }
        }

        private bool Apply(int count, ulong broken, ulong fresh) => _windowClient == null || _windowClient.Apply(count, broken, fresh);
    }
}
