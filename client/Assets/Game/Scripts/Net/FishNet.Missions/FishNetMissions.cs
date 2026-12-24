using System;
using System.Collections.Generic;
using FishNet.Connection;
using FishNet.Managing.Client;
using FishNet.Managing.Server;
using FishNet.Managing.Timing;
using FishNet.Transporting;
using Game.Contracts.GameServer;
using Game.Inventory;
using Game.Missions;
using UnityEngine;
using UnityEngine.Scripting;

// Nothing references this assembly: it installs itself, so the linker has to be told to keep it.
[assembly: AlwaysLinkAssembly]

namespace Game.Net.FishNet.Missions
{
    /// <summary>
    /// The only place where missions meet FishNet (ADR 013). Adds itself to the NetworkManager at start, like the items and the
    /// zombies. Server: runs <see cref="IMissionServer"/> once per tick and sends every client its own news. Client: feeds
    /// them to <see cref="ClientMissions.Local"/> and sends its requests. A map without mission places changes nothing.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FishNetMissions : MonoBehaviour, IMissionLink, IMissionWorld
    {
        private const string LogTag = "[Missions]";

        private readonly MissionMessage _message = new MissionMessage();
        private readonly List<MissionPlayer> _players = new List<MissionPlayer>(32);

        /// <summary>Server: the character each client plays, as the missions know it.</summary>
        private readonly Dictionary<int, Guid> _characters = new Dictionary<int, Guid>();

        private ClientManager _client;
        private ServerManager _serverManager;
        private TimeManager _time;
        private MissionCatalog _catalog;
        private MissionPlaces _places;
        private MissionLaunchOptions _options;
        private IMissionServer _server;
        private bool _registered;
        private bool _warnedCorrupt;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            var session = FindFirstObjectByType<FishNetSession>();
            if (session != null && session.GetComponent<FishNetMissions>() == null)
            {
                session.gameObject.AddComponent<FishNetMissions>();
            }
        }

        private void Awake()
        {
            _client = GetComponent<ClientManager>();
            _serverManager = GetComponent<ServerManager>();
            _time = GetComponent<TimeManager>();
            _catalog = MissionCatalog.Load();
            SharedContent.Set("missions", _catalog != null ? _catalog.ComputeHash() : 0u);
            if (_catalog == null || _client == null || _serverManager == null || _time == null)
            {
                Debug.LogError($"{LogTag} no mission catalog or NetworkManager; missions are off (Tools > Setup > Create Mission Content).");
                enabled = false;
                return;
            }

            var warnings = new List<string>();
            _options = MissionLaunchOptions.Parse(Environment.GetCommandLineArgs(), warnings);
            foreach (var warning in warnings)
            {
                Debug.LogWarning($"{LogTag} {warning}");
            }

            _places = MissionPlaces.OfScene(_catalog);
            ClientMissions.Local.Begin(_places);
            ClientMissions.Local.Link = this;
        }

        private void OnEnable()
        {
            if (_places == null)
            {
                return;
            }

            _client.OnClientConnectionState += OnClientState;
            _serverManager.OnServerConnectionState += OnServerState;
            _serverManager.OnRemoteConnectionState += OnRemoteState;
        }

        private void Start()
        {
            // In Start: the managers need their NetworkManager.
            _client.RegisterBroadcast<MissionBroadcast>(OnMessage);
            _serverManager.RegisterBroadcast<MissionRequestBroadcast>(OnRequest, requireAuthentication: true);
            _registered = true;
#if !UNITY_WEBGL || UNITY_EDITOR
            if (BotAim.IsBot && _options.BotMission.Length > 0)
            {
                BotAim.Errand = new BotMissioner(ClientMissions.Local, _options.BotMission);
            }
#endif
        }

        private void OnDisable()
        {
            if (_places == null)
            {
                return;
            }

            _client.OnClientConnectionState -= OnClientState;
            _serverManager.OnServerConnectionState -= OnServerState;
            _serverManager.OnRemoteConnectionState -= OnRemoteState;
            StopServer();
        }

        private void OnDestroy()
        {
            if (_registered && _client != null && _serverManager != null)
            {
                _client.UnregisterBroadcast<MissionBroadcast>(OnMessage);
                _serverManager.UnregisterBroadcast<MissionRequestBroadcast>(OnRequest);
            }

            if (ReferenceEquals(ClientMissions.Local.Link, this))
            {
                ClientMissions.Local.Link = null;
                ClientMissions.Local.Begin(null);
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
                StartServer();
            }
        }

        private void StartServer()
        {
            if (_options.Off || _places.Available == 0)
            {
                Debug.Log($"{LogTag} server: no missions {(_options.Off ? "(-missions off)" : "on this map")}");
                return;
            }

            _server = MissionServerFactory.Create();
            if (_server == null)
            {
                Debug.LogError($"{LogTag} this build has no mission server.");
                return;
            }

            _characters.Clear();
            _server.Begin(_places, this, _options.WaitSeconds);
            _time.OnPostTick += ServerTick;
            Debug.Log($"{LogTag} server: {_places.Available} of {_places.Count} missions on this map, definitions " +
                      $"{StableHash.Format(_catalog.ComputeHash())}" +
                      (_options.WaitSeconds >= 0f ? $", TEST again after {_options.WaitSeconds} s" : string.Empty));
        }

        private void StopServer()
        {
            if (_server != null)
            {
                _time.OnPostTick -= ServerTick;
                _server = null;
            }
        }

        private void OnRemoteState(NetworkConnection connection, RemoteConnectionStateArgs args)
        {
            if (args.ConnectionState == RemoteConnectionState.Stopped)
            {
                Forget(connection.ClientId);
            }
        }

        private void Forget(int clientId)
        {
            // Another connection may have taken the character over already.
            if (_characters.Remove(clientId, out var who) && !_characters.ContainsValue(who))
            {
                _server?.Leave(who);
            }
        }

        private void OnRequest(NetworkConnection connection, MissionRequestBroadcast message, Channel channel)
        {
            if (_server != null && message.Valid && _characters.TryGetValue(connection.ClientId, out var who))
            {
                _server.Receive(who, message.Request);
            }
        }

        private void ServerTick()
        {
            _players.Clear();
            var motors = FishNetPredictedMotor.Spawned;
            for (var i = 0; i < motors.Count; i++)
            {
                var motor = motors[i];
                if (!motor.IsSpawned || !motor.Owner.IsValid)
                {
                    continue; // a body whose player left does nothing
                }

                var who = Know(motor.Owner.ClientId);
                var state = motor.State;
                _players.Add(new MissionPlayer
                {
                    Who = who, EntityId = motor.ObjectId, IsAlive = motor.Combat == null || !motor.Combat.ServerDead,
                    Feet = state.Position, Eye = HitboxLayout.Eye(state.Position, state.Posture), Body = motor,
                });
            }

            _server.Tick(_time.Tick, _players);
            foreach (var connection in _serverManager.Clients.Values)
            {
                if (!connection.IsActive || !connection.IsAuthenticated || !_characters.TryGetValue(connection.ClientId, out var who) ||
                    !_server.Compose(who, _message))
                {
                    continue;
                }

                if (connection.IsLocalClient)
                {
                    ClientMissions.Local.Apply(_message, Time.unscaledTime);
                }
                else
                {
                    _serverManager.Broadcast(connection, new MissionBroadcast { Message = _message }, requireAuthenticated: true, Channel.Reliable);
                }
            }
        }

        /// <summary>Whose progress counts for a client: its character, which is a new one every time where nothing is saved.</summary>
        private Guid Know(int clientId)
        {
            var playing = PlayerServices.Directory.TryGetClient(clientId, out var player) ? player.Character : Guid.Empty;
            var isKnown = _characters.TryGetValue(clientId, out var who);
            if (isKnown && (playing == Guid.Empty || playing == who))
            {
                return who;
            }

            if (isKnown)
            {
                Forget(clientId);
            }

            who = playing != Guid.Empty ? playing : Guid.NewGuid();
            _characters[clientId] = who;
            var saved = playing != Guid.Empty ? FishNetInventory.Server?.TakeMissions(clientId) : null;
            if (saved != null && saved.Length > 0)
            {
                Debug.Log($"{LogTag} client {clientId} comes with {saved.Length} saved mission(s)");
            }

            _server.Join(who, saved);
            return who;
        }

        bool IMissionWorld.IsInSight(Vector3 eye, Vector3 place) => MissionReach.IsInSight(eye, place);

        bool IMissionWorld.GiveReward(in MissionPlayer player, MissionDefinition mission, MissionProgressDto after, out bool isSaved)
        {
            isSaved = false;
            var items = new List<(string, int)>();
            foreach (var reward in mission.Rewards)
            {
                items.Add((reward.ItemId, reward.Amount));
            }

            return FishNetInventory.Server != null &&
                   FishNetInventory.Server.DropCrate((FishNetPredictedMotor)player.Body, items, after, out isSaved);
        }

        bool IMissionWorld.Save(Guid who, MissionProgressDto progress) =>
            FishNetInventory.Server != null && FishNetInventory.Server.SaveMission(who, progress);

        bool IMissionWorld.TryPlaceGuard(string zombieId, Vector3 place, float nearest, float farthest, out CrowdHandle guard)
        {
            guard = default;
            return CrowdServices.Server != null && CrowdServices.Server.TrySpawnGuard(zombieId, place, nearest, farthest, out guard);
        }

        bool IMissionWorld.Lives(CrowdHandle guard) => CrowdServices.Server != null && CrowdServices.Server.Lives(guard);

        void IMissionWorld.MakeNoise(in MissionPlayer player, Vector3 place, float metres) =>
            CrowdServices.Server?.MakeNoise(player.EntityId, place, metres);

        bool IMissionWorld.AreTogether(Guid a, Guid b)
        {
            var players = PlayerServices.Directory;
            return players.TryGetCharacter(a, out var one) && players.TryGetCharacter(b, out var other) && players.AreTogether(one, other);
        }

        // ------------------------------------------------------------------ client

        private void OnClientState(ClientConnectionStateArgs args) => ClientMissions.Local.Clear(); // a new connection knows nothing

        private void OnMessage(MissionBroadcast broadcast, Channel channel)
        {
            if (broadcast.Message != null)
            {
                ClientMissions.Local.Apply(broadcast.Message, Time.unscaledTime);
            }
            else if (!_warnedCorrupt)
            {
                _warnedCorrupt = true;
                Debug.LogError($"{LogTag} a mission message could not be read; are server and client the same version?");
            }
        }

        void IMissionLink.Send(in MissionRequest request)
        {
            if (_client != null && _client.Started)
            {
                _client.Broadcast(new MissionRequestBroadcast { Request = request, Valid = true }, Channel.Reliable);
            }
        }
    }
}
