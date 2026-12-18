using System.Collections.Generic;
using FishNet.Managing.Client;
using FishNet.Managing.Server;
using FishNet.Transporting;
using Game.Net.Combat;
using Game.Social;
using UnityEngine;
using UnityEngine.Scripting;

// Nothing references this assembly: it installs itself, so the linker has to be told to keep it.
[assembly: AlwaysLinkAssembly]

namespace Game.Net.FishNet.Party
{
    /// <summary>
    /// The only place where the party meets FishNet (ADR 019). Adds itself to the NetworkManager like
    /// <see cref="FishNetRoster"/>. Server: the party's damage rule, where new characters begin, and twice a second for every
    /// member where the others are. Client: feeds <see cref="ClientParty.Local"/>.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FishNetParty : MonoBehaviour, IPartyBodies
    {
        private const string LogTag = "[Party]";
        private const int SendEveryTicks = NetworkTimings.ServerTickRate / 2;

        /// <summary>First the party, then the safe zone (ADR 014).</summary>
        private const int ChooserOrder = 10;

        private readonly List<PartyEntry> _entries = new List<PartyEntry>();
        private ServerManager _serverManager;
        private ClientManager _client;
        private PlayerDirectory _players;
        private IPartyServer _server;
        private PartyStart _start;
        private bool _registered;
        private bool _warnedCorrupt;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            var session = FindFirstObjectByType<FishNetSession>();
            if (session != null && session.GetComponent<FishNetParty>() == null)
            {
                session.gameObject.AddComponent<FishNetParty>();
            }
        }

        private void Awake()
        {
            _serverManager = GetComponent<ServerManager>();
            _client = GetComponent<ClientManager>();
            _players = PlayerServices.Directory;
            SharedContent.Set("party", PartyCodec.Version);
        }

        private void OnEnable()
        {
            _serverManager.OnServerConnectionState += OnServerState;
            _client.OnClientConnectionState += OnClientState;
        }

        private void Start()
        {
            _client.RegisterBroadcast<PartyPositionsBroadcast>(OnParty);
            _registered = true;
        }

        private void OnDisable()
        {
            _serverManager.OnServerConnectionState -= OnServerState;
            _client.OnClientConnectionState -= OnClientState;
            StopServer();
        }

        private void OnDestroy()
        {
            if (_registered && _client != null)
            {
                _client.UnregisterBroadcast<PartyPositionsBroadcast>(OnParty);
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
            _server = PartyServerFactory.Create();
            if (_server == null)
            {
                Debug.LogError($"{LogTag} this build has no party server: members can hurt each other.");
                return;
            }

            _server.Begin(_players);
            DamageRules.Add(_server);
            _start = new PartyStart(_players, GetComponent<FishNetPlayerSpawner>());
            FishNetPlayerSpawner.AddChooser(ChooserOrder, _start.Choose);
            FishNetSession.ServerBeforeStates += ServerTick;
        }

        private void StopServer()
        {
            if (_server == null)
            {
                return;
            }

            FishNetSession.ServerBeforeStates -= ServerTick;
            FishNetPlayerSpawner.RemoveChooser(_start.Choose);
            _start.End();
            DamageRules.Remove(_server);
            _server.End();
            _server = null;
        }

        private void ServerTick(uint tick)
        {
            _server.Tick(tick);
            _start.Tick(tick);
            if (tick % SendEveryTicks != 0u)
            {
                return;
            }

            var all = _players.All;
            for (var i = 0; i < all.Count; i++)
            {
                var reader = all[i];
                if (reader.ClientId < 0 || !_serverManager.Clients.TryGetValue(reader.ClientId, out var connection) ||
                    !connection.IsActive || !connection.IsAuthenticated || !_server.Compose(reader, this, _entries))
                {
                    continue;
                }

                if (connection.IsLocalClient)
                {
                    ClientParty.Local.Apply(_entries, Time.unscaledTime);
                }
                else
                {
                    _serverManager.Broadcast(connection, new PartyPositionsBroadcast { Entries = _entries }, requireAuthenticated: true, Channel.Reliable);
                }
            }
        }

        bool IPartyBodies.TryGet(int entityId, out Vector3 feet, out bool isDead, out int healthPercent)
        {
            (feet, isDead, healthPercent) = (default, false, 0);
            if (!FishNetPredictedMotor.TryGetSpawned(entityId, out var motor))
            {
                return false;
            }

            feet = motor.State.Position;
            isDead = motor.Combat != null && motor.Combat.ServerDead;
            var damage = NetServices.Damage;
            healthPercent = damage == null ? 100
                : Mathf.CeilToInt(100f * damage.HealthCentiHp(entityId) / Mathf.Max(1, damage.Rules.MaxHealthCentiHp));
            return true;
        }

        // ------------------------------------------------------------------ client

        private void OnClientState(ClientConnectionStateArgs args) => ClientParty.Local.Clear(); // a new connection knows nobody

        private void OnParty(PartyPositionsBroadcast message, Channel channel)
        {
            if (message.Entries != null)
            {
                ClientParty.Local.Apply(message.Entries, Time.unscaledTime);
            }
            else if (!_warnedCorrupt)
            {
                _warnedCorrupt = true;
                Debug.LogError($"{LogTag} a party message could not be read; are server and client the same version?");
            }
        }
    }
}
