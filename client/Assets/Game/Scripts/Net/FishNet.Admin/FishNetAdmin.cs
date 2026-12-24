using System.Collections.Generic;
using FishNet.Connection;
using FishNet.Managing.Client;
using FishNet.Managing.Server;
using FishNet.Transporting;
using Game.Admin;
using Game.Inventory;
using Game.Net.Combat;
using Game.Zombies;
using UnityEngine;
using UnityEngine.Scripting;

// Nothing references this assembly: it installs itself, so the linker has to be told to keep it.
[assembly: AlwaysLinkAssembly]

namespace Game.Net.FishNet.Admin
{
    /// <summary>
    /// The only place where the admin panel meets FishNet (ADR 017). Adds itself to the NetworkManager at start, like the
    /// missions. Server: hands every request to <see cref="IAdminServer"/> with the connection it came over, and does what that
    /// decides. Client: feeds <see cref="ClientAdmin.Local"/> and sends its requests.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FishNetAdmin : MonoBehaviour, IAdminLink, IAdminWorld
    {
        private const string LogTag = "[Admin]";

        private readonly AdminMessage _message = new AdminMessage();
        private readonly List<ServerNews> _news = new List<ServerNews>();
        private ClientManager _client;
        private ServerManager _serverManager;
        private FishNetPlayerSpawner _spawner;
        private FishNetJoin _join; // on the same object; it adds itself at the same moment as this
        private AdminCrates _crates;
        private IAdminServer _server;
        private bool _registered;
        private uint _nextSample;
        private Dictionary<int, long> _throttled = new Dictionary<int, long>(); // by body: how much of it is counted
        private Dictionary<int, long> _throttledNow = new Dictionary<int, long>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            var session = FindFirstObjectByType<FishNetSession>();
            if (session != null && session.GetComponent<FishNetAdmin>() == null)
            {
                session.gameObject.AddComponent<FishNetAdmin>();
            }
        }

        private void Awake()
        {
            _client = GetComponent<ClientManager>();
            _serverManager = GetComponent<ServerManager>();
            _spawner = FindFirstObjectByType<FishNetPlayerSpawner>();
            _crates = AdminCrates.Load();
            SharedContent.Set("admin", StableHash.Add(StableHash.Add(StableHash.Begin(), AdminCodec.Version), _crates != null ? _crates.ComputeHash() : 0u));
            if (_client == null || _serverManager == null || _spawner == null)
            {
                Debug.LogError($"{LogTag} no NetworkManager or player spawner; the admin panel is off.");
                enabled = false;
                return;
            }

            ClientAdmin.Local.Clear();
            ClientNews.Local.Clear();
            ClientAdmin.Local.Link = this;
        }

        private void OnEnable()
        {
            if (_spawner == null)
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
            _client.RegisterBroadcast<AdminStateBroadcast>(OnMessage);
            _client.RegisterBroadcast<ServerNewsBroadcast>(OnNews);
            _serverManager.RegisterBroadcast<AdminRequestBroadcast>(OnRequest, requireAuthentication: true);
            _registered = true;
#if !UNITY_WEBGL || UNITY_EDITOR
            BotAdmin.AddTo(gameObject);
            BotAdminPublish.AddTo(gameObject);
#endif
        }

        private void OnDisable()
        {
            if (_spawner == null)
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
                _client.UnregisterBroadcast<AdminStateBroadcast>(OnMessage);
                _client.UnregisterBroadcast<ServerNewsBroadcast>(OnNews);
                _serverManager.UnregisterBroadcast<AdminRequestBroadcast>(OnRequest);
            }

            if (ReferenceEquals(ClientAdmin.Local.Link, this))
            {
                ClientAdmin.Local.Link = null;
                ClientAdmin.Local.Clear();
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
                _server = AdminServerFactory.Create();
                if (_server == null)
                {
                    Debug.LogError($"{LogTag} this build has no admin server.");
                    return;
                }

                _server.Begin(this, PlayerServices.Directory, _crates, () => PlayerServices.RunApi);
                DamageRules.Add(_server);
                FishNetSession.ServerBeforeStates += ServerTick;
                FishNetPlayerCombat.ServerDied += OnDied;
                (_nextSample, _throttled) = (0, new Dictionary<int, long>());
            }
        }

        private void StopServer()
        {
            if (_server != null)
            {
                FishNetSession.ServerBeforeStates -= ServerTick;
                FishNetPlayerCombat.ServerDied -= OnDied;
                DamageRules.Remove(_server);
                _server.End();
                _server = null;
            }
        }

        private void OnRemoteState(NetworkConnection connection, RemoteConnectionStateArgs args)
        {
            if (args.ConnectionState == RemoteConnectionState.Stopped)
            {
                _server?.Forget(connection.ClientId);
            }
        }

        private void OnRequest(NetworkConnection connection, AdminRequestBroadcast message, Channel channel)
        {
            if (message.Valid)
            {
                _server?.Receive(connection.ClientId, message.Request);
            }
        }

        public IShooterRecords Records => NetServices.HitValidation as IShooterRecords;

        private void OnDied(FishNetPlayerCombat victim, DeathEvent death)
        {
            if (death.KillerId != death.VictimId)
            {
                Records?.CountKill(death.KillerId); // nobody's body: a zombie, water, hunger
            }
        }

        /// <summary>
        /// Once a second: how many ticks each player had sent more inputs than there was time for (ADR 042). Every life counts
        /// from 0 again, and the last second of one is lost.
        /// </summary>
        private void SampleInputs(uint tick)
        {
            if (Records is not { } records || _nextSample != 0 && unchecked((int)(tick - _nextSample)) < 0)
            {
                return;
            }

            _nextSample = tick + NetworkTimings.ServerTickRate;
            _throttledNow.Clear();
            var all = PlayerServices.Directory.All;
            for (var i = 0; i < all.Count; i++)
            {
                if (!TryGetMotor(all[i], out var motor))
                {
                    continue;
                }

                var total = motor.InputQueue.ThrottledTotal;
                _throttled.TryGetValue(all[i].EntityId, out var before);
                if (total > before)
                {
                    records.CountThrottled(all[i].EntityId, (int)(total - before));
                }

                _throttledNow[all[i].EntityId] = total;
            }

            (_throttled, _throttledNow) = (_throttledNow, _throttled);
        }

        private void ServerTick(uint tick)
        {
            SampleInputs(tick);
            _server.Tick(tick);
            var all = PlayerServices.Directory.All;
            for (var i = 0; i < all.Count; i++)
            {
                if (!_serverManager.Clients.TryGetValue(all[i].ClientId, out var connection) || !connection.IsActive || !connection.IsAuthenticated)
                {
                    continue;
                }

                SendNews(connection);
                if (!_server.Compose(connection.ClientId, _message))
                {
                    continue;
                }

                if (connection.IsLocalClient)
                {
                    ClientAdmin.Local.Apply(_message);
                }
                else
                {
                    _serverManager.Broadcast(connection, new AdminStateBroadcast { Message = _message }, requireAuthenticated: true, Channel.Reliable);
                }
            }
        }

        private void SendNews(NetworkConnection connection)
        {
            _server.ComposeNews(connection.ClientId, _news);
            for (var i = 0; i < _news.Count; i++)
            {
                if (connection.IsLocalClient)
                {
                    ClientNews.Local.Apply(_news[i], Time.unscaledTime);
                }
                else
                {
                    _serverManager.Broadcast(connection, new ServerNewsBroadcast { News = _news[i], Valid = true }, requireAuthenticated: true, Channel.Reliable);
                }
            }
        }

        private static bool TryGetMotor(PlayerRecord player, out FishNetPredictedMotor motor)
        {
            motor = null;
            return player.EntityId >= 0 && FishNetPredictedMotor.TryGetSpawned(player.EntityId, out motor);
        }

        bool IAdminWorld.TryGetBody(PlayerRecord player, out AdminBody body)
        {
            body = default;
            var damage = NetServices.Damage;
            if (damage == null || !TryGetMotor(player, out var motor))
            {
                return false;
            }

            body.Feet = motor.State.Position;
            body.Yaw = motor.State.Yaw;
            body.IsAlive = damage.IsAlive(motor.ObjectId);
            body.HealthPercent = Mathf.CeilToInt(100f * damage.HealthCentiHp(motor.ObjectId) / Mathf.Max(1, damage.Rules.MaxHealthCentiHp));
            return true;
        }

        bool IAdminWorld.Heal(PlayerRecord player)
        {
            var healed = NetServices.Damage.Heal(player.EntityId, NetServices.Damage.Rules.MaxHealthCentiHp);
            // ADR 023 D15: the heal also stops the bleeding and fills food and water (the survival feature, if there is one).
            var refilled = SurvivalHooks.Refill?.Invoke(player.Character) == true;
            return healed || refilled;
        }

        bool IAdminWorld.TryGround(float x, float z, out Vector3 feet) => _spawner.TryFindGround(x, z, out feet);

        bool IAdminWorld.TryBeside(Vector3 feet, out Vector3 place)
        {
            var chest = feet + Vector3.up;
            for (var i = 0; i < 8; i++)
            {
                var beside = Quaternion.Euler(0f, i * 45f, 0f) * Vector3.forward;
                if (!Physics.Linecast(chest, chest + beside, GameLayers.SightMask, QueryTriggerInteraction.Ignore) &&
                    _spawner.TryStandAgain(feet + beside, out place) && Mathf.Abs(place.y - feet.y) < 1f && !IsUnderWater(place))
                {
                    return true;
                }
            }

            return _spawner.TryStandAgain(feet, out place) && !IsUnderWater(place); // narrow: they push each other apart
        }

        Vector3 IAdminWorld.StartOf(PlayerRecord player)
        {
            _spawner.GetSpawnPose(player.ClientId, -1, out var feet, out _);
            return feet;
        }

        bool IAdminWorld.IsFalling(Vector3 feet) =>
            IsUnderWater(feet) && !Physics.Raycast(feet + Vector3.up, Vector3.down, 2000f, GameLayers.LevelMask, QueryTriggerInteraction.Ignore);

        private static bool IsUnderWater(Vector3 feet) => MapInfo.Active != null && feet.y < MapInfo.Active.DrownHeight;

        bool IAdminWorld.Teleport(PlayerRecord player, Vector3 feet) => TryGetMotor(player, out var motor) && motor.ServerTeleport(feet);

        bool IAdminWorld.HasZombies => CrowdServices.Server != null;

        bool IAdminWorld.TrySpawnZombie(int kind, Vector3 feet, float yaw)
        {
            var zombie = ZombieCatalog.Active != null ? ZombieCatalog.Active.Get(kind) : null;
            // From a little higher: the place is only a guess, and the ground may rise towards it.
            return zombie != null && CrowdServices.Server != null && _spawner.TryStandAgain(feet + Vector3.up * 1.4f, out var place) &&
                   CrowdServices.Server.TrySpawn(zombie.Id, place, yaw, out _);
        }

        string IAdminWorld.ZombieName(int kind)
        {
            var zombie = ZombieCatalog.Active != null ? ZombieCatalog.Active.Get(kind) : null;
            return zombie != null ? zombie.DisplayName : null;
        }

        bool IAdminWorld.DropCrate(PlayerRecord player, AdminCrate crate)
        {
            var items = new List<(string, int)>();
            foreach (var item in crate.Items)
            {
                items.Add((item.ItemId, item.Amount));
            }

            return TryGetMotor(player, out var motor) && FishNetInventory.Server != null && FishNetInventory.Server.DropCrate(motor, items);
        }

        WorldSettingResult IAdminWorld.SetWorld(in WorldSettingRequest request, out string what) => WorldSettings.Set(request, out what);

        void IAdminWorld.Kick(int clientId) => FishNetInventory.Server?.SendAway?.Invoke(clientId, JoinRefusal.Kicked);

        int IAdminWorld.RemoveZombies(Vector3 place, float metres) => CrowdServices.Server?.RemoveNear(place, metres) ?? 0;

        string IAdminWorld.ItemId(int item, out int stack)
        {
            var definition = ItemContent.Active?.Definition(item);
            stack = definition != null ? definition.MaxStack : 0;
            return definition != null ? definition.Id : null;
        }

        bool IAdminWorld.TryLook(PlayerRecord player, List<CarriedItem> into) =>
            TryGetMotor(player, out var motor) && FishNetInventory.Server != null && FishNetInventory.Server.TryLook(motor, into);

        private FishNetJoin Join => _join != null ? _join : _join = GetComponent<FishNetJoin>();

        RestartAnswer IAdminWorld.MayRestart() => Join != null ? Join.MayRestart() : RestartAnswer.NotThisServer;

        RestartAnswer IAdminWorld.TryRestart(float seconds) => Join != null ? Join.TryRestart(seconds) : RestartAnswer.NotThisServer;

        bool IAdminWorld.StopRestart() => Join != null && Join.StopRestart();

        bool IAdminWorld.TryGetRestart(out float secondsLeft)
        {
            secondsLeft = 0f;
            return Join != null && Join.TryGetRestart(out secondsLeft);
        }

        // ------------------------------------------------------------------ client

        private static void OnClientState(ClientConnectionStateArgs args)
        {
            ClientAdmin.Local.Clear(); // a new connection knows nothing
            ClientNews.Local.Clear();
        }

        private static void OnNews(ServerNewsBroadcast broadcast, Channel channel)
        {
            if (broadcast.Valid)
            {
                ClientNews.Local.Apply(broadcast.News, Time.unscaledTime);
            }
        }

        private static void OnMessage(AdminStateBroadcast broadcast, Channel channel)
        {
            if (broadcast.Message != null)
            {
                ClientAdmin.Local.Apply(broadcast.Message);
            }
        }

        void IAdminLink.Send(in AdminRequest request)
        {
            if (_client != null && _client.Started)
            {
                _client.Broadcast(new AdminRequestBroadcast { Request = request, Valid = true }, Channel.Reliable);
            }
        }
    }
}
