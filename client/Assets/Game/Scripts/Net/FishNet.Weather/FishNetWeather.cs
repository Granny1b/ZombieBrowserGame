using System;
using System.Collections.Generic;
using FishNet.Connection;
using FishNet.Managing.Client;
using FishNet.Managing.Server;
using FishNet.Managing.Timing;
using FishNet.Transporting;
using Game.Weather;
using UnityEngine;
using UnityEngine.Scripting;

// Nothing references this assembly: it installs itself, so the linker has to be told to keep it.
[assembly: AlwaysLinkAssembly]

namespace Game.Net.FishNet.Weather
{
    /// <summary>
    /// The only place where the weather meets FishNet (ADR 044 W2). Adds itself to the NetworkManager like
    /// <c>FishNetWindows</c>. Sets the join hash part <c>weather</c>. Server: makes the weather service, ticks it, tells every
    /// client once and then only when something changed, and hands it to the admin panel's server. Client: keeps
    /// <see cref="ClientWeather.Local"/>.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FishNetWeather : MonoBehaviour
    {
        private const string LogTag = "[Weather]";

        private readonly Dictionary<int, ushort> _sent = new Dictionary<int, ushort>(); // by client: the revision it has
        private ServerManager _serverManager;
        private ClientManager _client;
        private TimeManager _time;
        private WeatherCatalog _catalog;
        private IWeatherServer _service;
        private bool _registered;
        private bool _warnedCorrupt;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            var session = FindFirstObjectByType<FishNetSession>();
            if (session != null && session.GetComponent<FishNetWeather>() == null)
            {
                session.gameObject.AddComponent<FishNetWeather>();
            }
        }

        private void Awake()
        {
            _serverManager = GetComponent<ServerManager>();
            _client = GetComponent<ClientManager>();
            _time = GetComponent<TimeManager>();
            _catalog = WeatherCatalog.Load();
            SharedContent.Set("weather", WeatherCatalog.Hash(_catalog));
            if (_serverManager == null || _client == null || _time == null)
            {
                Debug.LogError($"{LogTag} no NetworkManager; it is always clear.");
                enabled = false;
                return;
            }

            ClientWeather.Local.Catalog = _catalog;
            ClientWeather.Local.Clock = () => _time.Tick + _time.GetTickPercentAsDouble();
            ClientWeather.Local.Reset();
            WorldSettings.Add((IWorldSetting)ClientWeather.Local);
        }

        private void OnEnable()
        {
            if (_time == null)
            {
                return;
            }

            _serverManager.OnServerConnectionState += OnServerState;
            _serverManager.OnRemoteConnectionState += OnRemoteState;
            _client.OnClientConnectionState += OnClientState;
        }

        private void Start()
        {
            // In Start: the manager needs its NetworkManager.
            _client.RegisterBroadcast<WeatherBroadcast>(OnWeather);
            _registered = true;
        }

        private void OnDisable()
        {
            if (_time == null || _serverManager == null || _client == null)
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
                _client.UnregisterBroadcast<WeatherBroadcast>(OnWeather);
            }

            ClientWeather.Local.Reset();
            ClientWeather.Local.Clock = () => 0d;
            WorldSettings.Remove((IWorldSetting)ClientWeather.Local);
        }

        // ------------------------------------------------------------------ server

        private void OnServerState(ServerConnectionStateArgs args)
        {
            if (!_serverManager.IsAnyServerStarted())
            {
                StopServer();
            }
            else if (_service == null && args.ConnectionState == LocalConnectionState.Started)
            {
                StartServer(); // Multipass reports every transport
            }
        }

        private void StartServer()
        {
            var warnings = new List<string>();
            var options = WeatherLaunchOptions.Parse(Environment.GetCommandLineArgs(), warnings, Environment.GetEnvironmentVariable);
            foreach (var warning in warnings)
            {
                Debug.LogWarning($"{LogTag} {warning}");
            }

            var plan = _catalog != null && MapInfo.Active != null ? _catalog.PlanOf(MapInfo.Active.MapId) : null;
            _service = WeatherServerFactory.Create(_catalog, plan, options, BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0));
            if (_service == null)
            {
                Debug.LogError($"{LogTag} this build has no weather service; it is always clear.");
                return;
            }

            _sent.Clear();
            FishNetSession.ServerBeforeStates += ServerTick;
            FishNetServerStats.AddPart("weather", _service.AppendJson);
            WorldSettings.Add((IWorldControl)_service);
            Debug.Log($"{LogTag} server: {_service.Mode switch { WeatherMode.Off => "off, always clear", WeatherMode.Auto => $"by the plan of {plan.MapId}", _ => $"{options.Kind}, held" }}");
        }

        private void StopServer()
        {
            if (_service == null)
            {
                return;
            }

            FishNetSession.ServerBeforeStates -= ServerTick;
            FishNetServerStats.RemovePart("weather");
            WorldSettings.Remove((IWorldControl)_service);
            _service = null;
            _sent.Clear();
        }

        private void ServerTick(uint tick)
        {
            _service.Tick(tick);
            var state = _service.State;
            if (state.Revision == 0)
            {
                return; // off: nobody hears anything
            }

            foreach (var pair in _serverManager.Clients)
            {
                var connection = pair.Value;
                if (connection == null || !connection.IsActive || !connection.IsAuthenticated ||
                    _sent.TryGetValue(pair.Key, out var has) && has == state.Revision)
                {
                    continue;
                }

                _sent[pair.Key] = state.Revision;
                if (connection.IsLocalClient)
                {
                    ClientWeather.Local.Apply(state); // a host
                }
                else
                {
                    _serverManager.Broadcast(connection, new WeatherBroadcast { State = state, Valid = true }, requireAuthenticated: true, Channel.Reliable);
                }
            }
        }

        /// <summary>A client id can come back for somebody else, who has not heard anything.</summary>
        private void OnRemoteState(NetworkConnection connection, RemoteConnectionStateArgs args) => _sent.Remove(connection.ClientId);

        // ------------------------------------------------------------------ client

        private static void OnClientState(ClientConnectionStateArgs args)
        {
            if (args.ConnectionState == LocalConnectionState.Stopped)
            {
                ClientWeather.Local.Reset();
            }
        }

        private void OnWeather(WeatherBroadcast message, Channel channel)
        {
            if (message.Valid)
            {
                ClientWeather.Local.Apply(message.State);
                if (Application.isBatchMode)
                {
                    // Bots draw nothing: this line is how a test compares what several clients work out.
                    Debug.Log($"[Bot] weather {message.State.Revision}: {ClientWeather.Local.Now} at tick {ClientWeather.Local.Clock():0.0}, " +
                              $"{message.State.Progress(ClientWeather.Local.Clock()) * 100f:0} % there");
                }
            }
            else if (!_warnedCorrupt)
            {
                _warnedCorrupt = true;
                Debug.LogError($"{LogTag} a weather message could not be read; are server and client the same version?");
            }
        }
    }
}
