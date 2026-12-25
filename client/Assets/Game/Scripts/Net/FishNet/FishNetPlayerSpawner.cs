using System;
using System.Collections.Generic;
using System.Globalization;
using FishNet.Broadcast;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Managing.Scened;
using FishNet.Object;
using FishNet.Transporting;
using Game.Net.Combat;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Client -> server, once after authenticating (bots with <c>-botWeapon</c>, ADR 005 round 2): the catalog weapon the
    /// client asks for in its starter kit (a Phase 3 dev loadout; Phase 4 replaces the kit with real inventories). The
    /// server decides (<see cref="DevLoadoutGate"/>): only a server started with <c>-allowDevLoadout</c> (or an editor host)
    /// honours it, once per connection and before its first spawn; everything else is ignored and counted.
    /// </summary>
    public struct DevLoadoutBroadcast : IBroadcast
    {
        public byte WeaponIndex;
    }

    /// <summary>
    /// Server: spawns one player object per client as soon as the client is ready (has loaded the start scene),
    /// owned by that client. When the client disconnects FishNet leaves the object (NetworkObject "prevent despawn on
    /// disconnect" is on) and <see cref="FishNetInventory"/> despawns it: after 15 s, at once when it is dead (ADR 007 Q7).
    /// This component logs that despawn, so server logs show that a dropped client left nothing behind.
    /// <para>
    /// Respawn (ADR 005 W10, round 2 step 4): when a player dies (<see cref="FishNetPlayerCombat.ServerDied"/>) the dead
    /// object stays (input-locked, falling, out of lag compensation) for the combat rules' death screen time
    /// (<see cref="CombatRulesSettings.DeathScreenMs"/>, 5 s); then it is despawned (as after a disconnect: the shot
    /// buffer, projectiles, damage registration and the clients' drawing reports are cleaned up there) and a fresh player
    /// is spawned for the same connection at a fairly safe spawn point of the map (<see cref="SafeStarts"/>; without a map with
    /// rules at the one <see cref="RespawnPoints"/> picks), with the starter kit (and the client's dev weapon
    /// override, <see cref="DevLoadoutBroadcast"/>, when <see cref="DevLoadout"/> accepted one). No death logic is tied to
    /// the disconnect.
    /// </para>
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FishNetPlayerSpawner : MonoBehaviour
    {
        [SerializeField] private NetworkObject _playerPrefab;
        [SerializeField] private Transform[] _spawnPoints = new Transform[0];

        [Tooltip("Random offset around the spawn point so players spawning together do not overlap, metres.")]
        [SerializeField] private float _spawnSpread = 3f;

        private struct PendingRespawn
        {
            public NetworkObject Victim;
            public int VictimClientId;
            public int KillerId;
            public Vector3 KillerPosition; // at the death, if the killer is gone by the respawn
            public bool HasKiller;
            public uint DueTick;
        }

        private NetworkManager _networkManager;
        private SceneManager _sceneManager;
        private int _nextSpawnPoint;
        private bool _broadcastRegistered;

        // Player object id -> owning client id, to log the despawn (the owner is already cleared by then).
        private readonly Dictionary<int, int> _players = new Dictionary<int, int>();
        private DevLoadoutGate _devLoadout = new DevLoadoutGate(false);
        private bool _loggedDevLoadoutIgnored;
        private readonly List<PendingRespawn> _respawns = new List<PendingRespawn>();
        private readonly List<Vector3> _pointPositions = new List<Vector3>();
        private readonly List<Vector3> _others = new List<Vector3>();
        private readonly List<float> _safety = new List<float>();
        private bool _watchingDespawns;

        private static readonly List<(int Order, Func<int, (Vector3 Feet, float Yaw)?> Choose)> Choosers =
            new List<(int, Func<int, (Vector3, float)?>)>();

        /// <summary>
        /// Server: a feature's say in where a client's player comes into the world. Asked by client id before the normal rule,
        /// the lowest order first; the first answer that is not null counts. Not asked when a saved character comes back to
        /// where it stood. The place is used as it is, so check it with <see cref="TryFindGround"/> or
        /// <see cref="TryStandAgain"/>.
        /// </summary>
        public static void AddChooser(int order, Func<int, (Vector3 Feet, float Yaw)?> choose)
        {
            var at = Choosers.FindIndex(other => other.Order > order);
            Choosers.Insert(at < 0 ? Choosers.Count : at, (order, choose));
        }

        public static void RemoveChooser(Func<int, (Vector3 Feet, float Yaw)?> choose) => Choosers.RemoveAll(other => other.Choose == choose);

        private static bool TryChoose(int clientId, out (Vector3 Feet, float Yaw) place)
        {
            foreach (var (_, choose) in Choosers)
            {
                try
                {
                    if (choose(clientId) is { } chosen)
                    {
                        place = chosen;
                        return true;
                    }
                }
                catch (Exception wrong)
                {
                    Debug.LogException(wrong); // the player comes in all the same
                }
            }

            place = default;
            return false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Choosers.Clear();

        /// <summary>Respawns done since start (server).</summary>
        public int Respawns { get; private set; }

        /// <summary>The dev weapon gate (server stats: allowed, accepted, ignored).</summary>
        public DevLoadoutGate DevLoadout => _devLoadout;

        private void Awake()
        {
            _networkManager = GetComponent<NetworkManager>();
            _sceneManager = GetComponent<SceneManager>(); // NetworkManager.SceneManager is only set in its own Awake
        }

        private void OnEnable()
        {
            if (_sceneManager != null)
            {
                _sceneManager.OnClientLoadedStartScenes += OnClientLoadedStartScenes;
            }

            FishNetPlayerCombat.ServerDied += OnServerDied;
        }

        private void Start()
        {
            var server = _networkManager != null ? _networkManager.ServerManager : null;
            if (server != null)
            {
                // Dev weapon requests (bots' -botWeapon) only with -allowDevLoadout or in the editor (review: a client must
                // never choose its own loadout on a real server). Bots send it once authenticated, before the start scene
                // is loaded, on the same reliable ordered channel: it arrives before the spawn.
                var allowed = (NetServices.Launch != null && NetServices.Launch.AllowDevLoadout) || Application.isEditor;
                _devLoadout = new DevLoadoutGate(allowed);
                server.RegisterBroadcast<DevLoadoutBroadcast>(OnDevLoadout, requireAuthentication: true);
                server.OnRemoteConnectionState += OnRemoteConnectionState;
                _broadcastRegistered = true;
            }
        }

        private void OnDisable()
        {
            if (_sceneManager != null)
            {
                _sceneManager.OnClientLoadedStartScenes -= OnClientLoadedStartScenes;
            }

            FishNetPlayerCombat.ServerDied -= OnServerDied;
            if (_watchingDespawns && _networkManager != null && _networkManager.ServerManager != null)
            {
                _networkManager.ServerManager.Objects.OnSpawnedRemove -= OnSpawnedRemove;
                _networkManager.ServerManager.Objects.OnSpawnedClear -= OnSpawnedClear;
            }

            _watchingDespawns = false;
        }

        private void OnDestroy()
        {
            if (_broadcastRegistered && _networkManager != null && _networkManager.ServerManager != null)
            {
                _networkManager.ServerManager.UnregisterBroadcast<DevLoadoutBroadcast>(OnDevLoadout);
                _networkManager.ServerManager.OnRemoteConnectionState -= OnRemoteConnectionState;
            }
        }

        private void OnDevLoadout(NetworkConnection connection, DevLoadoutBroadcast message, Channel channel)
        {
            var catalog = FishNetBootstrap.ActiveWeapons;
            var weapons = catalog != null ? catalog.Weapons : null;
            var index = message.WeaponIndex;
            var inCatalog = weapons != null && index < weapons.Length && weapons[index] != null;
            switch (_devLoadout.Offer(connection.ClientId, index, inCatalog))
            {
                case DevLoadoutDecision.Accepted:
                    // At most one line per connection (later requests are Late).
                    Debug.Log($"[Net] client {connection.ClientId} dev loadout: {weapons[index].Id} in its starter kit");
                    break;
                case DevLoadoutDecision.NotInCatalog:
                    Debug.LogWarning($"[Net] client {connection.ClientId} asked for weapon index {index}, not in the catalog; plain kit");
                    break;
                case DevLoadoutDecision.Disabled:
                    if (!_loggedDevLoadoutIgnored)
                    {
                        // Once per process; the rest only count (server stats devLoadout.ignored).
                        _loggedDevLoadoutIgnored = true;
                        Debug.LogWarning($"[Net] client {connection.ClientId} sent a dev loadout request; ignored (server " +
                                         "started without -allowDevLoadout). Further ones are only counted.");
                    }

                    break;
            }
        }

        private void OnRemoteConnectionState(NetworkConnection connection, RemoteConnectionStateArgs args)
        {
            if (args.ConnectionState == RemoteConnectionState.Stopped)
            {
                _devLoadout.Forget(connection.ClientId); // client ids are reused by later connections
            }
        }

        private void OnClientLoadedStartScenes(NetworkConnection connection, bool asServer)
        {
            if (!asServer)
            {
                return;
            }

            var items = FishNetInventory.Server;
            if (items != null && !items.MaySpawn(connection.ClientId))
            {
                return; // its character is played from another window by now; it is being disconnected
            }

            // The character may stand in the world still: its player came back, or plays from another window now. The old body
            // goes first, so its place and health are the newest there are.
            if (items?.StandingBody(connection.ClientId) is FishNetPredictedMotor old && old != null && old.IsSpawned)
            {
                _networkManager.ServerManager.Despawn(old.gameObject);
            }

            if (items != null && items.TryGetPlace(connection.ClientId, out var feet, out var yaw, out var health))
            {
                if (TryStandAgain(feet, out var place))
                {
                    SpawnPlayer(connection, place, Quaternion.Euler(0f, yaw, 0f), "brought back", health);
                    return;
                }

                GetSpawnPose(connection.ClientId, -1, out place, out var anywhere);
                SpawnPlayer(connection, place, anywhere, "moved to a spawn point", health);
                return;
            }

            GetSpawnPose(connection.ClientId, -1, out var position, out var rotation);
            SpawnPlayer(connection, position, rotation, "spawned");
        }

        /// <param name="health">Centi-HP, 0 = full.</param>
        private void SpawnPlayer(NetworkConnection connection, Vector3 position, Quaternion rotation, string verb, int health = 0)
        {
            if (_playerPrefab == null)
            {
                Debug.LogError("[Net] FishNetPlayerSpawner has no player prefab. Regenerate the scene.");
                return;
            }

            if (!_watchingDespawns)
            {
                // ServerObjects exists once the NetworkManager is initialised, which is true by the first client.
                _networkManager.ServerManager.Objects.OnSpawnedRemove += OnSpawnedRemove;
                _networkManager.ServerManager.Objects.OnSpawnedClear += OnSpawnedClear;
                _watchingDespawns = true;
            }

            var player = _networkManager.GetPooledInstantiated(_playerPrefab, position, rotation, true);
            _devLoadout.OnSpawned(connection.ClientId); // a dev weapon request after the first spawn is late
            var hasKit = _devLoadout.TryGet(connection.ClientId, out var kitWeapon);
            if (hasKit && player.TryGetComponent<FishNetPredictedMotor>(out var motor))
            {
                motor.ServerSetKitOverride(kitWeapon); // before the spawn: it travels with the spawn message
            }

            if (health > 0 && player.TryGetComponent<FishNetPlayerCombat>(out var combat))
            {
                combat.ServerStartHealth = health;
            }

            _networkManager.ServerManager.Spawn(player, connection);
            _players[player.ObjectId] = connection.ClientId;
            PlayerServices.Directory.SetBody(player.ObjectId, connection.ClientId);
            Debug.Log($"[Net] {verb} player (object {player.ObjectId}) for client {connection.ClientId} at " +
                      $"({position.x.ToString("0.0", CultureInfo.InvariantCulture)}, " +
                      $"{position.y.ToString("0.0", CultureInfo.InvariantCulture)}, " +
                      $"{position.z.ToString("0.0", CultureInfo.InvariantCulture)})" +
                      (hasKit ? $" with {FishNetBootstrap.WeaponIdAt(kitWeapon)}" : string.Empty));
        }

        private void OnServerDied(FishNetPlayerCombat victim, DeathEvent death)
        {
            if (victim == null || _networkManager == null || !_networkManager.IsServerStarted)
            {
                return;
            }

            var rules = NetServices.Damage?.Rules ?? CombatRulesSettings.Default;
            FishNetPredictedMotor killer = null;
            var hasKiller = death.KillerId != victim.ObjectId && FishNetPredictedMotor.TryGetSpawned(death.KillerId, out killer);
            _respawns.Add(new PendingRespawn
            {
                Victim = victim.NetworkObject,
                VictimClientId = death.VictimClientId,
                KillerId = death.KillerId,
                HasKiller = hasKiller,
                KillerPosition = hasKiller ? killer.transform.position : Vector3.zero,
                DueTick = _networkManager.TimeManager.Tick + (uint)RespawnPoints.DelayTicks(rules),
            });
        }

        private void Update()
        {
            if (_respawns.Count == 0 || _networkManager == null || !_networkManager.IsServerStarted)
            {
                if (_networkManager != null && !_networkManager.IsServerStarted)
                {
                    _respawns.Clear();
                }

                return;
            }

            var now = _networkManager.TimeManager.Tick;
            for (var i = _respawns.Count - 1; i >= 0; i--)
            {
                var pending = _respawns[i];
                if (now < pending.DueTick)
                {
                    continue;
                }

                _respawns.RemoveAt(i);
                Respawn(pending);
            }
        }

        private void Respawn(in PendingRespawn pending)
        {
            var victim = pending.Victim;
            if (victim == null || !victim.IsSpawned)
            {
                return; // left meanwhile: FishNetInventory despawned it
            }

            var connection = victim.Owner;
            var killerPosition = pending.KillerPosition;
            var hasKiller = pending.HasKiller;
            if (FishNetPredictedMotor.TryGetSpawned(pending.KillerId, out var killer) && killer.NetworkObject != victim)
            {
                killerPosition = killer.transform.position; // where the killer is now
                hasKiller = true;
            }

            var objectId = victim.ObjectId;
            _networkManager.ServerManager.Despawn(victim.gameObject);
            if (connection == null || !connection.IsActive || FishNetInventory.Server?.MaySpawn(connection.ClientId) == false)
            {
                return;
            }

            var rules = NetServices.Damage?.Rules ?? CombatRulesSettings.Default;
            // On a big map the point farthest from the killer is nearly always the same one at the edge: any safe one there.
            var rule = rules.RespawnRule;
            var index = -1;
            if (!UsesSafeStarts)
            {
                CollectPoints();
                index = RespawnPoints.Choose(rule, _pointPositions, hasKiller, killerPosition,
                    rule == RespawnRule.Random ? Random.Range(0, int.MaxValue) : _nextSpawnPoint++);
            }

            GetSpawnPose(connection.ClientId, index, out var position, out var rotation, hasKiller ? killerPosition : (Vector3?)null);
            Respawns++;
            SpawnPlayer(connection, position, rotation,
                $"respawned (was object {objectId}, {(UsesSafeStarts ? "a safe start" : rule.ToString())}{(hasKiller ? string.Format(CultureInfo.InvariantCulture, ", killer at ({0:0.0}, {1:0.0})", killerPosition.x, killerPosition.z) : string.Empty)})");
        }

        private void OnSpawnedRemove(int objectId, NetworkObject networkObject)
        {
            if (_players.Remove(objectId, out var clientId))
            {
                PlayerServices.Directory.BodyGone(objectId);
                Debug.Log($"[Net] despawned player (object {objectId}) of client {clientId}; {_players.Count} player(s) left");
            }
        }

        private void OnSpawnedClear()
        {
            _players.Clear(); // server stopped: everything was destroyed
            _respawns.Clear();
        }

        /// <summary>On a map with rules players begin and come back where it is fairly safe (<see cref="SafeStarts"/>, ADR 047).</summary>
        private static bool UsesSafeStarts => MapInfo.Active != null && MapInfo.Active.RandomRespawn;

        private void CollectPoints()
        {
            _pointPositions.Clear();
            foreach (var point in _spawnPoints)
            {
                if (point != null)
                {
                    _pointPositions.Add(point.position);
                }
            }
        }

        /// <summary>The index of a fairly safe one among the live points, -1 = there are none.</summary>
        private int SafePoint(int clientId, Vector3? killer)
        {
            CollectPoints();
            _others.Clear();
            foreach (var motor in FishNetPredictedMotor.Spawned)
            {
                if (motor.IsSpawned && motor.Owner.ClientId != clientId && (motor.Combat == null || !motor.Combat.ServerDead))
                {
                    _others.Add(motor.State.Position);
                }
            }

            _safety.Clear();
            var rules = StartRules.Active;
            foreach (var point in _pointPositions)
            {
                _safety.Add(SafeStarts.Rate(rules, point, CrowdServices.Server?.NearestTo(point) ?? float.PositiveInfinity, _others, killer,
                    MapInfo.Active.Zones));
            }

            var chosen = SafeStarts.Choose(_safety, Random.value);
            if (chosen >= 0)
            {
                Debug.Log(string.Format(CultureInfo.InvariantCulture, "[Net] start {0} of {1} for client {2}: {3:0} of 100 safe, nearest zombie {4:0} m",
                    chosen + 1, _safety.Count, clientId, 100f * _safety[chosen], CrowdServices.Server?.NearestTo(_pointPositions[chosen]) ?? -1f));
            }

            return chosen;
        }

        /// <summary>
        /// The pose at spawn point <paramref name="pointIndex"/> among the live points (-1 = a safe one, or without a map with rules
        /// the next in turn), plus the spread.
        /// </summary>
        /// <param name="killer">Where the player is who killed them, if somebody did: a safe point is far from there.</param>
        public void GetSpawnPose(int clientId, int pointIndex, out Vector3 position, out Quaternion rotation, Vector3? killer = null)
        {
            if (TryChoose(clientId, out var chosen))
            {
                (position, rotation) = (chosen.Feet, Quaternion.Euler(0f, chosen.Yaw, 0f));
                return;
            }

            if (TryGetSpawnNear(out position))
            {
                rotation = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);
                return;
            }

            position = Vector3.zero;
            rotation = Quaternion.identity;
            if (_spawnPoints != null && _spawnPoints.Length > 0)
            {
                if (pointIndex < 0 && UsesSafeStarts)
                {
                    pointIndex = SafePoint(clientId, killer);
                }

                Transform point = null;
                if (pointIndex >= 0)
                {
                    // An index into the non-null points (as RespawnPoints saw them).
                    var seen = 0;
                    foreach (var candidate in _spawnPoints)
                    {
                        if (candidate != null && seen++ == pointIndex)
                        {
                            point = candidate;
                            break;
                        }
                    }
                }
                else
                {
                    point = _spawnPoints[_nextSpawnPoint++ % _spawnPoints.Length];
                }

                if (point != null)
                {
                    position = point.position;
                    rotation = Quaternion.Euler(0f, point.eulerAngles.y, 0f);
                }
            }

            var centre = position;
            for (var attempt = 0; attempt < 8; attempt++)
            {
                var offset = Random.insideUnitCircle * _spawnSpread;
                if (TryStand(centre + new Vector3(offset.x, 0f, offset.y), out position))
                {
                    return;
                }
            }

            position = centre + Vector3.up * SpawnLift;
        }

        private const float SpawnLift = 0.05f;
        private const float Sky = 1000f; // above everything a map has

        /// <summary>
        /// The highest ground at a place seen from above, also a roof. False where there is none, a standing player does not
        /// fit, or it is under water.
        /// </summary>
        public bool TryFindGround(float x, float z, out Vector3 feet)
        {
            feet = new Vector3(x, 0f, z);
            if (!Physics.Raycast(new Vector3(x, Sky, z), Vector3.down, out var hit, 2f * Sky, GameLayers.LevelMask, QueryTriggerInteraction.Ignore))
            {
                return false;
            }

            feet = hit.point + Vector3.up * SpawnLift;
            return Fits(feet) && (MapInfo.Active == null || feet.y >= MapInfo.Active.DrownHeight);
        }

        /// <summary>The ground at most 2 m above or below a place, when a standing player fits there.</summary>
        private bool TryStand(Vector3 at, out Vector3 feet)
        {
            feet = at;
            if (!Physics.Raycast(at + Vector3.up * 2f, Vector3.down, out var hit, 4f, GameLayers.LevelMask, QueryTriggerInteraction.Ignore))
            {
                return false;
            }

            feet = hit.point + Vector3.up * SpawnLift;
            return Fits(feet);
        }

        /// <summary>
        /// Where a character was, or within 2 m of it: it may have crouched under something, or the map may have changed. Never
        /// on another floor or behind a wall.
        /// </summary>
        public bool TryStandAgain(Vector3 feet, out Vector3 place)
        {
            var eye = feet + Vector3.up * 0.6f;
            for (var i = 0; i <= 32; i++)
            {
                var radius = i == 0 ? 0f : 0.5f * ((i - 1) / 8 + 1);
                var at = eye + Quaternion.Euler(0f, i * 45f, 0f) * Vector3.forward * radius;
                if (radius > 0f && Physics.Linecast(eye, at, GameLayers.LevelMask, QueryTriggerInteraction.Ignore) ||
                    !Physics.Raycast(at, Vector3.down, out var ground, 3.6f, GameLayers.LevelMask, QueryTriggerInteraction.Ignore))
                {
                    continue;
                }

                place = ground.point + Vector3.up * SpawnLift;
                if (Fits(place))
                {
                    return true;
                }
            }

            place = feet;
            return false;
        }

        private bool Fits(Vector3 feet)
        {
            var body = _playerPrefab != null ? _playerPrefab.GetComponent<CharacterController>() : null;
            return body == null || new Game.Player.CharacterControllerBody(body).CanOccupy(feet, body.height, body.radius);
        }

        private List<Vector3> _near;

        /// <summary><c>-spawnNear</c>: one of the map's ground points in the circle, without a zombie next to it if possible.</summary>
        private bool TryGetSpawnNear(out Vector3 position)
        {
            position = default;
            if (!(NetServices.Launch?.SpawnNear is { } circle))
            {
                return false;
            }

            if (_near == null)
            {
                _near = MapInfo.Active != null ? MapInfo.Active.PointsNear(circle.X, circle.Z, circle.Radius) : new List<Vector3>();
                if (_near.Count == 0)
                {
                    Debug.LogWarning("[Net] -spawnNear: no ground points there; using the map's spawn points");
                }
            }

            for (var attempt = 0; attempt < 30 && _near.Count > 0; attempt++)
            {
                if (TryStand(_near[Random.Range(0, _near.Count)], out position) &&
                    (attempt >= 20 || CrowdServices.Server?.AnyNear(position, 20f) != true))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
