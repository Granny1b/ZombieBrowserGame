using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using FishNet.Connection;
using FishNet.Managing.Client;
using FishNet.Managing.Server;
using FishNet.Managing.Timing;
using FishNet.Transporting;
using Game.Core;
using Game.Net.Combat;
using Game.Zombies;
using UnityEngine;
using UnityEngine.Scripting;

// Nothing references this assembly: it installs itself, so the linker has to be told to keep it.
[assembly: AlwaysLinkAssembly]

namespace Game.Net.FishNet.Zombies
{
    /// <summary>
    /// The only place where zombies meet FishNet (ADR 006 Z6, Z10). Adds itself to the NetworkManager at start, so no scene
    /// or prefab mentions it. Server: runs <see cref="IZombieServer"/> once per tick (called by the session between the
    /// hit validation and the damage flush), keeps the test crowd of <see cref="ZombieLaunchOptions"/> alive and sends every
    /// client its own message. Client: feeds the messages to a <see cref="ZombieCrowd"/> at the view time all remote things
    /// share. A server without zombies changes nothing.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FishNetZombies : MonoBehaviour, ICrowdServer
    {
        private const string LogTag = "[Zombies]";
        private const float MinPlayerDistance = 12f;

        /// <summary>On a real map a zombie must not appear in front of somebody.</summary>
        private const float MinPlayerDistanceOnMap = 45f;

        /// <summary>A little longer than a dead zombie keeps its index (20 s as a corpse, then until no shot reaches back).</summary>
        private const float CorpsePlaceS = 24f;

        private readonly ZombieCrowd _crowd = new ZombieCrowd();
        private readonly ZombieMessage _message = new ZombieMessage();
        private readonly List<ZombiePrey> _prey = new List<ZombiePrey>(32);
        private readonly Dictionary<int, Vector3> _lastPositions = new Dictionary<int, Vector3>();
        private readonly Dictionary<int, ScopeSight> _sights = new Dictionary<int, ScopeSight>(); // of this tick, by client: who looks through a scope

        private ClientManager _client;
        private ServerManager _serverManager;
        private TimeManager _time;
        private IZombieServer _server;
        private ZombieLaunchOptions _options;
        private ZombieCatalog _catalog;
        private int _onlyType = -1; // -zombieType
        private ZombieViews _views;
        private bool _clientRegistered;
        private bool _warnedCorrupt;
        private ZombieRefill _refill;
        private uint _seed = 1u;
        private int _spawnsFailed;

        /// <summary>The map's painted zones (ADR 032); null = zombies appear at the map's own places, in proportion to their number.</summary>
        private ZombieZones _zones;
        private ZombieZones.Spawner _spawnInZone;
        private ZombieGuards _guards = new ZombieGuards();
        private uint _zonesAtTick; // when the stats line may list them again

        /// <summary>Crowd bytes to one client.</summary>
        private sealed class Traffic
        {
            public long Bytes;
            public long BytesAtSecond; // Bytes when the running second began
            public long BytesAtLine; // ... when the last stats line was written
        }

        private readonly Dictionary<int, Traffic> _traffic = new Dictionary<int, Traffic>();
        private readonly RecentTimes _bytesPerSecond = new RecentTimes(1024); // one sample per client and second
        private uint _lineTick;

        /// <summary>Tests and tools: the client's crowd of this process.</summary>
        public ZombieCrowd Crowd => _crowd;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            var session = FindFirstObjectByType<FishNetSession>();
            if (session != null && session.GetComponent<FishNetZombies>() == null)
            {
                session.gameObject.AddComponent<FishNetZombies>();
            }
        }

        private void Awake()
        {
            _client = GetComponent<ClientManager>();
            _serverManager = GetComponent<ServerManager>();
            _time = GetComponent<TimeManager>();
            _catalog = ZombieCatalog.Active;
            if (_catalog == null || _client == null || _serverManager == null || _time == null)
            {
                Debug.LogError($"{LogTag} no zombie catalog or NetworkManager; zombies are off (Tools > Setup > Create Zombie Content).");
                enabled = false;
                return;
            }

            _catalog.RegisterHitShapes();
            var warnings = new List<string>();
            SharedContent.Set("zombies", _catalog != null ? _catalog.ComputeHash() : 0u);
            SharedContent.Set("zombies.wire", ZombieCodec.WireVersion);
            _options = ZombieLaunchOptions.Parse(Environment.GetCommandLineArgs(), Environment.GetEnvironmentVariable, warnings);
#if UNITY_EDITOR
            if (_options.Count == 0)
            {
                _options.Count = UnityEditor.EditorPrefs.GetInt(EditorCountKey, 0); // Tools > Zombies
            }
#endif
            _onlyType = _options.Type != null ? _catalog.IndexOf(_options.Type) : -1;
            if (_options.Type != null && _onlyType < 0)
            {
                warnings.Add($"-zombieType '{_options.Type}' is not in the catalog; all types spawn");
            }

            foreach (var warning in warnings)
            {
                Debug.LogWarning($"{LogTag} {warning}");
            }
        }

        /// <summary>Editor only: how many zombies a server hosted in the editor spawns (menu Tools > Zombies).</summary>
        public const string EditorCountKey = "ZombieGrandZ.EditorZombies";

        private void OnEnable()
        {
            if (_catalog == null)
            {
                return;
            }

            _client.OnClientConnectionState += OnClientState;
            _serverManager.OnServerConnectionState += OnServerState;
            _serverManager.OnRemoteConnectionState += OnRemoteState;
        }

        private void Start()
        {
            _client.RegisterBroadcast<ZombieBroadcast>(OnMessage); // in Start: the ClientManager needs its NetworkManager
            _clientRegistered = true;
            if (!GameInfo.IsDedicatedServer && !Application.isBatchMode)
            {
                _views = new ZombieViews(_catalog);
                _crowd.Listener = _views;
            }

            CrowdServices.View = _crowd;
        }

        private void OnDisable()
        {
            if (_catalog == null)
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
            if (_clientRegistered && _client != null)
            {
                _client.UnregisterBroadcast<ZombieBroadcast>(OnMessage);
            }

            _crowd.Clear();
            _views?.Dispose();
            if (ReferenceEquals(CrowdServices.View, _crowd))
            {
                CrowdServices.View = null;
            }
        }

        // ------------------------------------------------------------------ server

        private void OnServerState(ServerConnectionStateArgs args)
        {
            if (!_serverManager.IsAnyServerStarted())
            {
                StopServer();
            }
            else if (_server == null && args.ConnectionState == LocalConnectionState.Started && _options.Count > 0)
            {
                StartServer();
            }
        }

        private void StartServer()
        {
            var validation = NetServices.HitValidation;
            _server = validation != null ? ZombieServerFactory.Create() : null;
            if (_server == null)
            {
                Debug.LogError($"{LogTag} this build has no zombie server; -zombies is ignored.");
                return;
            }

            _seed = (uint)Environment.TickCount | 1u;
            // Corpses keep their place for a while: room for twice the crowd, or for all that can die in that time.
            var corpses = Math.Max(_options.Count, Mathf.CeilToInt(_options.RefillPerS * CorpsePlaceS)) + 32;
            _server.Begin(_catalog.Definitions, _options.Count + corpses, _seed, _options.Rules);
            validation.ResultSink = new ShotResultRouter(NetServices.Damage, _server);
            CrowdServices.Server = this;
            _lastPositions.Clear();
            _prey.Clear();
            _refill = default;
            _traffic.Clear();
            _bytesPerSecond.Clear();
            _lineTick = 0u;
            _spawnsFailed = 0;
            _guards = new ZombieGuards();
            _zonesAtTick = 0u;
            _zones = LoadZones();
            var spawned = _zones != null ? FillZones(_time.Tick) : 0;
            for (var i = 0; _zones == null && i < _options.Count; i++)
            {
                if (SpawnOne(_time.Tick)) spawned++;
            }

            Debug.Log($"{LogTag} server: {spawned} of {_options.Count} zombies {(_zones != null ? $"in {_zones.Count} painted zones" : MapInfo.Active != null && MapInfo.Active.GroundPoints.Length > 0 ? "over the map" : $"within {_options.AreaM:0.#} m")}, {_options.RefillPerS:0.##} new ones per second at most, " +
                      $"at most {_options.Rules.MaxPerClient} per player ({_options.Rules.MaxEntersPerUpdate} new at a time), " +
                      $"definitions {StableHash.Format(_catalog.ComputeHash())}");
        }

        private void StopServer()
        {
            if (_server == null)
            {
                return;
            }

            var validation = NetServices.HitValidation;
            if (validation != null)
            {
                validation.ResultSink = NetServices.Damage;
            }

            if (ReferenceEquals(CrowdServices.Server, this))
            {
                CrowdServices.Server = null;
            }

            _server = null;
            _zones = null;
            _crowd.Clear(); // a host's
        }

        private void OnRemoteState(NetworkConnection connection, RemoteConnectionStateArgs args)
        {
            if (args.ConnectionState == RemoteConnectionState.Stopped)
            {
                _lastPositions.Remove(connection.ClientId);
                _traffic.Remove(connection.ClientId);
                _server?.ForgetClient(connection.ClientId);
            }
        }

        private float Random01()
        {
            _seed ^= _seed << 13;
            _seed ^= _seed >> 17;
            _seed ^= _seed << 5;
            return (_seed >> 8) / 16777216f;
        }

        private bool SpawnOne(uint tick)
        {
            var map = MapInfo.Active;
            var points = map != null ? map.GroundPoints : Array.Empty<Vector3>();
            var distance = points.Length > 0 ? MinPlayerDistanceOnMap : MinPlayerDistance;
            for (var attempt = 0; attempt < 12; attempt++)
            {
                // A map's points were checked when it was made; more of them where more zombies belong.
                var point = points.Length > 0 ? (int)(Random01() * points.Length) : -1;
                var at = point >= 0 ? points[point] : new Vector3((Random01() * 2f - 1f) * _options.AreaM, 0f, (Random01() * 2f - 1f) * _options.AreaM);
                if (MapInfo.IsSafe(at))
                {
                    continue;
                }

                // Open ground only: nothing solid where the body will stand.
                if (points.Length == 0 && Physics.CheckCapsule(at + Vector3.up * 0.6f, at + Vector3.up * 1.6f, 0.5f, GameLayers.LevelMask, QueryTriggerInteraction.Ignore))
                {
                    continue;
                }

                if (NoticedAt(at, distance, points.Length > 0))
                {
                    continue;
                }

                // The zone the point was made for: zones overlap.
                var tier = map == null ? 0 : point >= 0 && map.TryZoneOfPoint(point, out var zone) ? zone.Tier : map.TierAt(at);
                var type = _onlyType >= 0 ? _onlyType : ZombieSpawnRules.Pick(_catalog.Definitions, tier, Random01());
                if (_server.TrySpawn(type, at, Random01() * 360f, tick, out _))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Whether a player is too near to a place for a zombie to appear there, or would see it.</summary>
        private bool NoticedAt(Vector3 at, float distance, bool onMap)
        {
            foreach (var player in _prey)
            {
                if ((player.Feet - at).sqrMagnitude < distance * distance) return true;
            }

            if (!onMap)
            {
                return false;
            }

            foreach (var feet in _lastPositions.Values) // the dead too: they look on until they respawn
            {
                if ((feet - at).sqrMagnitude < distance * distance) return true;
            }

            foreach (var (client, feet) in _lastPositions)
            {
                _sights.TryGetValue(client, out var sight);
                if (ZombieSpawnRules.InView(feet, at, GameLayers.LevelMask, sight)) return true;
            }

            return false;
        }

        // ------------------------------------------------------------------ painted zones (ADR 032)

        private ZombieZones LoadZones()
        {
            var map = MapInfo.Active;
            var content = _options.UseZones && map != null ? FindFirstObjectByType<ZombieZoneContent>() : null;
            var layout = content != null ? content.Layout : null;
            if (layout == null)
            {
                return null;
            }

            if (layout.MapId != map.MapId)
            {
                Debug.LogError($"{LogTag} the painted zones are for the map '{layout.MapId}', this is '{map.MapId}': they are not used.");
                return null;
            }

            var zones = ZombieZones.Create(layout, _catalog.Definitions, _options.Count, _seed,
                at => !map.IsSafeAt(at) && _server.CanStand(at), out var dropped);
            if (zones == null)
            {
                Debug.LogError($"{LogTag} no painted zone has zombies and a place for them: they are not used.");
            }

            if (dropped > 0)
            {
                Debug.LogWarning($"{LogTag} {dropped} places of the painted zones are blocked or have no ground: the map changed after they were " +
                                 "checked. Zombies do not appear there. Tools > Zombie Spawn Editor > Check the places.");
            }

            return zones;
        }

        private int FillZones(uint tick)
        {
            var spawned = 0;
            for (var zone = 0; zone < _zones.Count; zone++)
            {
                for (var i = 0; i < _zones.Target(zone); i++)
                {
                    if (SpawnInZone(zone, tick, out _)) spawned++;
                }
            }

            return spawned;
        }

        private bool SpawnInZone(int zone, uint tick, out bool noticed)
        {
            noticed = false;
            for (var left = _zones.AttemptsIn(zone); left > 0; left--)
            {
                var at = _zones.NextPlace(zone);
                if (NoticedAt(at, MinPlayerDistanceOnMap, true))
                {
                    noticed = true;
                    continue;
                }

                if (_zones.ApartM(zone) > 0f && _server.AnyNear(at, _zones.ApartM(zone)))
                {
                    continue; // a lone one stays alone
                }

                var type = _onlyType >= 0 ? _onlyType : _zones.PickKind(zone);
                if (type < 0) type = ZombieSpawnRules.Pick(_catalog.Definitions, MapInfo.Active.TierAt(at), Random01());
                if (_server.TrySpawn(type, at, Random01() * 360f, tick, out var index))
                {
                    _server.SetZone(index, zone);
                    if (_zones.Lurks(zone)) _server.SetLurking(index);
                    noticed = false;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Once per tick: one more for the zone that <see cref="ZombieZones.Turn"/> chooses. The server's rate and total still count,
        /// with the zombies that belong to no zone.
        /// </summary>
        private void RefillZones(uint tick)
        {
            _server.CountZones(_zones.Alive);
            _zones.Pass();
            if (!_refill.Due(_server.Alive, _options.Count, _options.RefillPerS))
            {
                return;
            }

            _zones.Turn(tick, _spawnInZone ??= SpawnInZone, out var failures);
            _spawnsFailed += failures; // a zone that waits for players to leave is none
        }

        void ICrowdServer.Tick(uint tick)
        {
            var start = ZombieTimings.Now;
            _prey.Clear();
            _sights.Clear();
            var players = FishNetPredictedMotor.Spawned;
            for (var i = 0; i < players.Count; i++)
            {
                var player = players[i];
                if (!player.IsSpawned)
                {
                    continue;
                }

                var state = player.State;
                if (player.Owner.IsValid)
                {
                    _lastPositions[player.Owner.ClientId] = state.Position; // also while dead, and kept until the respawn
                    var sight = PlayerSightCondition.Of(player);
                    if (sight.IsOpen)
                    {
                        _sights[player.Owner.ClientId] = sight;
                    }
                }

                if (player.Combat == null || !player.Combat.ServerDead)
                {
                    // Everybody alive: new zombies keep their distance from the ones they ignore too.
                    _prey.Add(new ZombiePrey
                    {
                        EntityId = player.ObjectId, Feet = state.Position, Crouched = state.Posture == Posture.Crouch,
                        Sprinting = state.Sprinting,
                        Ignored = !DamageRules.IsPrey(player.ObjectId, state.Position),
                    });
                }
            }

            if (_zones != null)
            {
                RefillZones(tick);
            }
            else if (_refill.Due(_server.Alive, _options.Count, _options.RefillPerS) && !SpawnOne(tick))
            {
                _spawnsFailed++;
            }

            var timings = _server.Timings;
            var spawned = ZombieTimings.Now;
            _server.Step(tick, _prey, NetServices.HitValidation, NetServices.Damage); // starts the tick's times
            timings.Add(ZombiePhase.Spawn, ZombieTimings.Now - (spawned - start));
            var second = tick % NetworkTimings.ServerTickRate == 0u;
            var clock = ZombieTimings.Now;
            foreach (var connection in _serverManager.Clients.Values)
            {
                if (!connection.IsActive || !connection.IsAuthenticated ||
                    !_lastPositions.TryGetValue(connection.ClientId, out var position))
                {
                    continue;
                }

                _sights.TryGetValue(connection.ClientId, out var scope);
                var any = _server.Compose(connection.ClientId, position, tick, _message, scope);
                clock = timings.Add(ZombiePhase.Compose, clock);
                if (!any)
                {
                    continue;
                }

                if (connection.IsLocalClient)
                {
                    Receive(_message); // a host draws the tick it just simulated, like its remote players
                }
                else
                {
                    _serverManager.Broadcast(connection, new ZombieBroadcast { Message = _message }, requireAuthenticated: true, ChannelTo(connection));
                    Count(connection.ClientId, ZombieBroadcastSerializers.LastBytes);
                }

                clock = timings.Add(ZombiePhase.Send, clock);
            }

            if (second)
            {
                foreach (var traffic in _traffic.Values)
                {
                    _bytesPerSecond.Add(traffic.Bytes - traffic.BytesAtSecond);
                    traffic.BytesAtSecond = traffic.Bytes;
                }
            }

            timings.Add(ZombiePhase.Tick, start);
            timings.EndTick();
        }

        /// <summary>
        /// A browser's WebSocket is reliable and ordered whatever the channel says, so the crowd goes in the same frame as the
        /// player states and the reconcile, which are unreliable: one frame per tick instead of two (ADR 025). Over UDP the
        /// channel is real and a lost crowd message would never be made up for, so there it stays reliable.
        /// </summary>
        private Channel ChannelTo(NetworkConnection connection)
        {
            var transport = _serverManager.NetworkManager.TransportManager.GetTransport(connection.TransportIndex);
            return transport != null && transport.GetType() == FishNetPackages.BrowserTransport ? Channel.Unreliable : Channel.Reliable;
        }

        private void Count(int clientId, int bytes)
        {
            if (!_traffic.TryGetValue(clientId, out var traffic))
            {
                _traffic[clientId] = traffic = new Traffic();
            }

            traffic.Bytes += bytes;
        }

        void ICrowdServer.MakeNoise(int entityId, Vector3 place, float metres) => _server?.MakeNoise(entityId, place, metres);

        int ICrowdServer.Alive => _server?.Alive ?? 0;

        bool ICrowdServer.AnyNear(Vector3 place, float metres) => _server != null && _server.AnyNear(place, metres);

        float ICrowdServer.NearestTo(Vector3 place) => _server?.NearestTo(place) ?? float.PositiveInfinity;

        int ICrowdServer.RemoveNear(Vector3 place, float metres) => _server?.RemoveNear(place, metres, _time.Tick) ?? 0;

        bool ICrowdServer.CanHit(int clientId, int entityId, ViewTime view) =>
            _server != null && _server.CanHit(clientId, entityId, view);

        bool ICrowdServer.IsDeadAt(int entityId, ViewTime view) => _server != null && _server.IsDeadAt(entityId, view);

        bool ICrowdServer.TrySpawn(string zombieId, Vector3 feet, float yaw, out int entityId)
        {
            entityId = -1;
            if (_server == null || MapInfo.IsSafe(feet) || !_server.TrySpawn(_catalog.IndexOf(zombieId), feet, yaw, _time.Tick, out var index))
            {
                return false;
            }

            entityId = CrowdIds.ToEntity(index);
            return true;
        }

        /// <summary>
        /// A mission's guard (ADR 038): in a ring around the station, where nobody sees it appear, and it walks to the station. It
        /// belongs to no zone, so nobody refills it, and it may come on top of a full crowd: the zones then get fewer new ones.
        /// </summary>
        bool ICrowdServer.TrySpawnGuard(string zombieId, Vector3 place, float nearest, float farthest, out CrowdHandle guard)
        {
            guard = default;
            var type = _server != null ? _catalog.IndexOf(zombieId) : -1;
            if (type < 0 || _server.Alive >= _options.Count + ZombieGuards.MaxExtra ||
                !_guards.TryFind(_server, _time.Tick, place, nearest, farthest, Random01, at => NoticedAt(at, ZombieGuards.FromPlayersM, true), out var feet, out var home) ||
                !_server.TrySpawn(type, feet, ZombieLook(home - feet), _time.Tick, out var index))
            {
                return false;
            }

            _server.SetHome(index, home);
            _server.SetGuard(index);
            _guards.Spawned++;
            guard = new CrowdHandle(CrowdIds.ToEntity(index), _server.GenerationOf(index));
            return true;
        }

        private static float ZombieLook(Vector3 way) => Mathf.Atan2(way.x, way.z) * Mathf.Rad2Deg;

        bool ICrowdServer.Lives(CrowdHandle member) =>
            _server != null && !member.IsNobody && _server.GenerationOf(CrowdIds.ToIndex(member.EntityId)) == member.Generation;

        void ICrowdServer.AppendJson(StringBuilder json)
        {
            var s = _server.Stats;
            string F(double value) => value.ToString("0.000", CultureInfo.InvariantCulture);
            var tick = _server.Timings[ZombiePhase.Tick];
            json.Append("{\"alive\":").Append(s.Alive).Append(",\"awake\":").Append(s.Awake).Append(",\"target\":").Append(_options.Count).Append(",\"spawnsFailed\":").Append(_spawnsFailed)
                .Append(",\"guards\":").Append(_guards.Spawned).Append(",\"guardsNoPlace\":").Append(_guards.NoPlace)
                .Append(",\"corpses\":").Append(s.Corpses).Append(",\"spawned\":").Append(s.Spawned)
                .Append(",\"deaths\":").Append(s.Deaths).Append(",\"hits\":").Append(s.Hits).Append(",\"severed\":").Append(s.Severed)
                .Append(",\"helmetHits\":").Append(s.HelmetHits).Append(",\"helmetsLost\":").Append(s.HelmetsLost)
                .Append(",\"hitsOnGone\":").Append(s.HitsOnGone).Append(",\"hp\":").Append(s.DamageCentiHp / 100)
                .Append(",\"attacks\":").Append(s.AttacksStarted).Append(",\"attacksLanded\":").Append(s.AttacksLanded).Append(",\"sprintHeard\":").Append(s.SprintHeard)
                .Append(",\"enters\":").Append(s.Enters).Append(",\"moves\":").Append(s.Moves).Append(",\"events\":").Append(s.Events)
                .Append(",\"decisions\":").Append(s.Decisions).Append(",\"pathSearches\":").Append(s.PathSearches).Append(",\"pathsWaited\":").Append(s.PathsWaited).Append(",\"straightChecks\":").Append(s.StraightChecks)
                .Append(",\"perClientMax\":").Append(_options.Rules.MaxPerClient).Append(",\"setUpdates\":").Append(s.SetUpdates)
                .Append(",\"setsCapped\":").Append(s.SetsCapped).Append(",\"beyondCap\":").Append(s.BeyondCap).Append(",\"scoped\":").Append(s.Scoped).Append(",\"entersWaited\":").Append(s.EntersWaited)
                .Append(",\"tickMsMean\":").Append(F(tick.Mean)).Append(",\"tickMsMax\":").Append(F(tick.Max));
            _bytesPerSecond.TakeJson(json.Append(",\"clientBps\":"), "0");
            _server.Timings.TakeJson(json.Append(",\"phaseMs\":"));
            if (_zones != null)
            {
                int waiting = 0, missing = 0;
                _server.CountZones(_zones.Alive);
                for (var i = 0; i < _zones.Count; i++)
                {
                    waiting += _zones.IsWaiting(i) ? 1 : 0;
                    missing += Math.Max(0, _zones.Target(i) - _zones.Alive[i]);
                }

                json.Append(",\"zonesMissing\":").Append(missing).Append(",\"zonesWaiting\":").Append(waiting);
                if (_time.Tick >= _zonesAtTick)
                {
                    _zones.AppendJson(json.Append(",\"zones\":"));
                    _zonesAtTick = _time.Tick + (uint)(_options.ZoneStatsS * NetworkTimings.ServerTickRate);
                }
            }

            json.Append('}');
            foreach (var traffic in _traffic.Values)
            {
                traffic.BytesAtLine = traffic.Bytes;
            }

            _lineTick = _time.Tick;
        }

        void ICrowdServer.AppendClientJson(int clientId, StringBuilder json)
        {
            if (_server == null || !_server.TakeClientStats(clientId, out var s))
            {
                return;
            }

            var seconds = Math.Max(1u, _time.Tick - _lineTick) / (double)NetworkTimings.ServerTickRate;
            var bytes = _traffic.TryGetValue(clientId, out var traffic) ? traffic.Bytes - traffic.BytesAtLine : 0L;
            json.Append(",\"zombies\":{\"set\":").Append(s.Set).Append(",\"inReach\":").Append(s.InReach).Append(",\"updates\":").Append(s.Updates)
                .Append(",\"capped\":").Append(s.Capped).Append(",\"outBps\":").Append((bytes / seconds).ToString("0", CultureInfo.InvariantCulture)).Append('}');
        }

        // ------------------------------------------------------------------ client

        private void OnClientState(ClientConnectionStateArgs args)
        {
            if (args.ConnectionState == LocalConnectionState.Started)
            {
                Debug.Log($"{LogTag} client: definitions {StableHash.Format(_catalog.ComputeHash())}");
            }

            _crowd.Clear(); // a new connection starts a new crowd
            _views?.Clear();
        }

        private void OnMessage(ZombieBroadcast broadcast, Channel channel)
        {
            if (broadcast.Message == null)
            {
                if (!_warnedCorrupt)
                {
                    _warnedCorrupt = true;
                    Debug.LogError($"{LogTag} a crowd message could not be read; are server and client the same version?");
                }

                return;
            }

            // Zombies alone must keep the shared view clock running: a lone player gets no player states.
            FishNetRemoteView.OnStateReceived(broadcast.Message.Tick);
            Receive(broadcast.Message);
        }

        private void Receive(ZombieMessage message)
        {
            _crowd.Apply(message);
            foreach (var confirm in message.Confirms)
            {
                ClientCombatEvents.RaiseHitConfirmed(new HitConfirmInfo
                {
                    TargetId = CrowdIds.ToEntity(confirm.Index), Region = confirm.Region, DamageCentiHp = confirm.DamageCentiHp,
                    Killed = confirm.Killed, Blocked = confirm.Blocked,
                });
            }
        }

        private void LateUpdate()
        {
            if (_crowd.Ghosts.Count == 0)
            {
                _crowd.Advance(default); // nothing drawn any more
            }
            else if (_server != null)
            {
                // Host: the newest tick that was simulated, the same one NetRoundTrip reports with a shot.
                _crowd.Advance(new ViewTime(_time.Tick > 0u ? _time.Tick - 1u : 0u, 0f));
            }
            else
            {
                _crowd.Advance(FishNetRemoteView.Advance());
            }

            _views?.Update(_crowd);
        }
    }
}
