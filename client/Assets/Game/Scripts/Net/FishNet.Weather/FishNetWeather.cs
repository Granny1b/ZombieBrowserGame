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
    /// <see cref="ClientWeather.Local"/>. The same for the clock of the world (ADR 048), <see cref="ClientDay.Local"/>.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FishNetWeather : MonoBehaviour
    {
        private const string LogTag = "[Weather]";

        private readonly Dictionary<int, ushort> _sent = new Dictionary<int, ushort>(); // by client: the revision it has
        private readonly Dictionary<int, ushort> _sentDay = new Dictionary<int, ushort>();
        private readonly List<IWorldSetting> _settings = new List<IWorldSetting>();
        private ServerManager _serverManager;
        private ClientManager _client;
        private TimeManager _time;
        private WeatherCatalog _catalog;
        private IWeatherServer _service;
        private IDayServer _day;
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
            ClientDay.Local.Reset();
            _settings.Add(ClientWeather.Local);
            _settings.Add(ClientWeather.Local.Profiles(MapInfo.Active != null ? MapInfo.Active.MapId : string.Empty));
            _settings.AddRange(ClientDay.Local.Settings);
            _settings.ForEach(WorldSettings.Add);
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
            _client.RegisterBroadcast<DayBroadcast>(OnDay);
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
                _client.UnregisterBroadcast<DayBroadcast>(OnDay);
            }

            ClientWeather.Local.Reset();
            ClientWeather.Local.Clock = () => 0d;
            ClientDay.Local.Reset();
            _settings.ForEach(WorldSettings.Remove);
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

            var dayWarnings = new List<string>();
            var dayOptions = DayLaunchOptions.Parse(Environment.GetCommandLineArgs(), dayWarnings, Environment.GetEnvironmentVariable);
            foreach (var warning in dayWarnings)
            {
                Debug.LogWarning($"[Day] {warning}");
            }

            var map = _catalog != null && MapInfo.Active != null ? MapInfo.Active.MapId : null;
            var plans = map != null ? _catalog.PlansOf(map) : new List<WeatherPlan>();
            _service = WeatherServerFactory.Create(_catalog, plans, options, BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0));
            _day = DayServerFactory.Create(map != null ? _catalog.DayOf(map) : null, dayOptions, () => (DateTime.UtcNow - DateTime.UnixEpoch).TotalMinutes);
            if (_service == null || _day == null)
            {
                (_service, _day) = (null, null);
                Debug.LogError($"{LogTag} this build has no weather service; it is always clear.");
                return;
            }

            _sent.Clear();
            _sentDay.Clear();
            FishNetSession.ServerBeforeStates += ServerTick;
            FishNetServerStats.AddPart("weather", _service.AppendJson);
            FishNetServerStats.AddPart("day", _day.AppendJson);
            foreach (var control in ServerControls())
            {
                WorldSettings.Add(control);
            }

            Debug.Log($"{LogTag} server: {_service.Mode switch { WeatherMode.Off => "off, always clear", WeatherMode.Auto => $"by the plans of {map}", _ => $"{options.Kind}, held" }}");
            Debug.Log($"[Day] server: {_day.Mode switch { WeatherMode.Off => "off, always the map's own evening", WeatherMode.Auto => $"light for {dayOptions.LightMinutes} min, night for {dayOptions.NightMinutes} min", _ => $"it stands still at {DayState.Words(dayOptions.Minutes)}" }}");
        }

        private IEnumerable<IWorldControl> ServerControls()
        {
            yield return _service;
            yield return _service.Profiles;
            foreach (var control in _day.Controls)
            {
                yield return control;
            }
        }

        private void StopServer()
        {
            if (_service == null)
            {
                return;
            }

            FishNetSession.ServerBeforeStates -= ServerTick;
            FishNetServerStats.RemovePart("weather");
            FishNetServerStats.RemovePart("day");
            foreach (var control in ServerControls())
            {
                WorldSettings.Remove(control);
            }

            (_service, _day) = (null, null);
            _sent.Clear();
            _sentDay.Clear();
        }

        private void ServerTick(uint tick)
        {
            _service.Tick(tick);
            _day.Tick(tick);
            var state = _service.State;
            var day = _day.State;
            if (state.Revision == 0 && day.Revision == 0)
            {
                return; // off: nobody hears anything
            }

            foreach (var pair in _serverManager.Clients)
            {
                var connection = pair.Value;
                if (connection == null || !connection.IsActive || !connection.IsAuthenticated)
                {
                    continue;
                }

                if (IsNews(_sent, pair.Key, state.Revision))
                {
                    if (connection.IsLocalClient) ClientWeather.Local.Apply(state); // a host
                    else _serverManager.Broadcast(connection, new WeatherBroadcast { State = state, Valid = true }, requireAuthenticated: true, Channel.Reliable);
                }

                if (IsNews(_sentDay, pair.Key, day.Revision))
                {
                    if (connection.IsLocalClient) ClientDay.Local.Apply(day);
                    else _serverManager.Broadcast(connection, new DayBroadcast { State = day, Valid = true }, requireAuthenticated: true, Channel.Reliable);
                }
            }
        }

        /// <summary>Whether this client has not heard it yet, and from now on it has.</summary>
        private static bool IsNews(Dictionary<int, ushort> sent, int client, ushort revision)
        {
            if (revision == 0 || sent.TryGetValue(client, out var has) && has == revision)
            {
                return false;
            }

            sent[client] = revision;
            return true;
        }

        /// <summary>A client id can come back for somebody else, who has not heard anything.</summary>
        private void OnRemoteState(NetworkConnection connection, RemoteConnectionStateArgs args)
        {
            _sent.Remove(connection.ClientId);
            _sentDay.Remove(connection.ClientId);
        }

        // ------------------------------------------------------------------ client

        private static void OnClientState(ClientConnectionStateArgs args)
        {
            if (args.ConnectionState == LocalConnectionState.Stopped)
            {
                ClientWeather.Local.Reset();
                ClientDay.Local.Reset();
            }
        }

        private void OnDay(DayBroadcast message, Channel channel)
        {
            if (message.Valid)
            {
                ClientDay.Local.Apply(message.State);
                if (Application.isBatchMode)
                {
                    Debug.Log($"[Bot] day {message.State.Revision}: {DayState.Words(ClientDay.Local.Minutes)} at tick {ClientDay.Local.Tick:0.0}");
                }
            }
            else
            {
                WarnCorrupt();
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
            else
            {
                WarnCorrupt();
            }
        }

        private void WarnCorrupt()
        {
            if (!_warnedCorrupt)
            {
                _warnedCorrupt = true;
                Debug.LogError($"{LogTag} a weather message could not be read; are server and client the same version?");
            }
        }
    }
}
