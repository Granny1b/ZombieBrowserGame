using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using FishNet.Managing.Client;
using FishNet.Managing.Server;
using FishNet.Transporting;
using Game.Inventory;
using Game.Net.Combat;
using Game.Survival;
using UnityEngine;
using UnityEngine.Scripting;

// Nothing references this assembly: it installs itself, so the linker has to be told to keep it.
[assembly: AlwaysLinkAssembly]
[assembly: InternalsVisibleTo("Game.Net.FishNet.Survival.Tests")]

namespace Game.Net.FishNet.Survival
{
    /// <summary>
    /// The only place where survival meets FishNet (ADR 023). Adds itself to the NetworkManager like
    /// <see cref="FishNetInventory"/>. Server: runs <see cref="SurvivalService"/> in <see cref="FishNetSession.ServerBeforeStates"/>,
    /// is the inventory's use handler and needs source, starts bleeding from <see cref="FishNetPlayerCombat.ServerDamaged"/>,
    /// gives the admin's heal its refill and the server stats their <c>survival</c> section. Every owner gets its own
    /// <see cref="SurvivalStatusBroadcast"/>. Client: feeds <see cref="ClientSurvival"/>, clears it when the connection or
    /// the own player goes, and lets a bot look after itself (<see cref="BotLooter.Needs"/>).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FishNetSurvival : MonoBehaviour
    {
        private const string LogTag = "[Survival]";
        private const float BotLogSeconds = 30f;

        private ServerManager _serverManager;
        private ClientManager _client;
        private BotNeedsView _botNeeds;
        private bool _registered;
        private bool _warnedCorrupt;
        private bool _hadLocalPlayer;
        private float _nextBotLog;

#if UNITY_SERVER || UNITY_EDITOR
        private readonly List<SurvivalBody> _bodies = new List<SurvivalBody>(64);
        private SurvivalService _service;
        private SavedNeedsSource _needsSource;
        private Func<Guid, bool> _refill;
        private Action<DamageEvent> _onDamaged;
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            var session = FindFirstObjectByType<FishNetSession>();
            if (session != null && session.GetComponent<FishNetSurvival>() == null)
            {
                session.gameObject.AddComponent<FishNetSurvival>();
            }
        }

        private void Awake()
        {
            _serverManager = GetComponent<ServerManager>();
            _client = GetComponent<ClientManager>();
            // The status bytes and the kill feed's "bled out" and "starved": mismatched builds refuse each other.
            SharedContent.Set("survival", SurvivalStatusCodec.Version);
            if (_serverManager == null || _client == null)
            {
                Debug.LogError($"{LogTag} no NetworkManager; survival is off.");
                enabled = false;
            }
        }

        private void OnEnable()
        {
            if (_serverManager == null || _client == null)
            {
                return;
            }

            _serverManager.OnServerConnectionState += OnServerState;
            _client.OnClientConnectionState += OnClientState;
        }

        private void Start()
        {
            if (_client == null)
            {
                return;
            }

            _client.RegisterBroadcast<SurvivalStatusBroadcast>(OnStatus);
            _registered = true;
            if (BotAim.IsBot)
            {
                _botNeeds = new BotNeedsView();
                BotLooter.Needs = _botNeeds;
                _nextBotLog = Time.unscaledTime + BotLogSeconds;
            }
        }

        private void OnDisable()
        {
            if (_serverManager == null || _client == null)
            {
                return;
            }

            _serverManager.OnServerConnectionState -= OnServerState;
            _client.OnClientConnectionState -= OnClientState;
            StopServer();
        }

        private void OnDestroy()
        {
            if (_registered && _client != null)
            {
                _client.UnregisterBroadcast<SurvivalStatusBroadcast>(OnStatus);
            }

            if (_botNeeds != null && ReferenceEquals(BotLooter.Needs, _botNeeds))
            {
                BotLooter.Needs = null;
            }

            ClientSurvival.Clear();
        }

        private void Update()
        {
            // The own player went (death and respawn, or the server took it away): what it showed belongs to that body.
            var hasLocalPlayer = NetServices.LocalPlayer != null;
            if (_hadLocalPlayer && !hasLocalPlayer)
            {
                ClientSurvival.Clear();
            }

            _hadLocalPlayer = hasLocalPlayer;
            if (_botNeeds != null && Time.unscaledTime >= _nextBotLog)
            {
                _nextBotLog = Time.unscaledTime + BotLogSeconds;
                Debug.Log(_botNeeds.Describe());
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
#if UNITY_SERVER || UNITY_EDITOR
            if (_service != null)
            {
                return; // Multipass reports every transport
            }

            var damage = NetServices.Damage;
            if (damage == null)
            {
                Debug.LogError($"{LogTag} this build has no damage service; nobody bleeds, starves or uses anything over time.");
                return;
            }

            var warnings = new List<string>();
            var options = SurvivalLaunchOptions.Parse(Environment.GetCommandLineArgs(), warnings);
            var settings = SurvivalRulesAsset.Load(options.TimeScale, warnings);
            foreach (var warning in warnings)
            {
                Debug.LogWarning($"{LogTag} {warning}");
            }

            var seed = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0); // nothing a player can know
            _service = new SurvivalService(settings, damage, PlayerServices.Directory, new SurvivalRandom(seed))
            {
                SavedNeeds = SavedNeedsOf,
                Send = SendStatus,
            };
            _needsSource = _service.TryGetNeeds;
            _refill = _service.Refill;
            var service = _service;
            _onDamaged = hit => service.OnDamaged(hit);
            ItemUses.Handler = _service;
            SurvivalHooks.Refill = _refill;
            SurvivalHooks.TestKitEach = options.KitEach;
            FishNetPlayerCombat.ServerDamaged += _onDamaged;
            FishNetPlayerCombat.ServerDied += OnDied;
            FishNetSession.ServerBeforeStates += ServerTick;
            FishNetServerStats.AddPart("survival", _service.AppendJson);
            KeepNeedsSource();
            Debug.Log($"{LogTag} server: food lasts {settings.FoodLastsTicks / SurvivalSettings.TicksPerSecond / 60f:0.#} min, " +
                      $"water {settings.WaterLastsTicks / SurvivalSettings.TicksPerSecond / 60f:0.#} min" +
                      (settings.TimeScale > 1 ? $", TEST time scale x{settings.TimeScale}" : string.Empty) +
                      (options.KitEach > 0 ? $", TEST kit of {options.KitEach} of each survival item every new life" : string.Empty));
#endif
        }

        private void StopServer()
        {
#if UNITY_SERVER || UNITY_EDITOR
            if (_service == null)
            {
                return;
            }

            FishNetSession.ServerBeforeStates -= ServerTick;
            FishNetPlayerCombat.ServerDamaged -= _onDamaged;
            FishNetPlayerCombat.ServerDied -= OnDied;
            FishNetServerStats.RemovePart("survival");
            if (ReferenceEquals(ItemUses.Handler, _service))
            {
                ItemUses.Handler = null;
            }

            if (ReferenceEquals(SurvivalHooks.Refill, _refill))
            {
                SurvivalHooks.Refill = null;
            }

            SurvivalHooks.TestKitEach = 0;

            var items = FishNetInventory.Server;
            if (items != null && ReferenceEquals(items.NeedsSource, _needsSource))
            {
                items.NeedsSource = null;
            }

            _service.End();
            _service = null;
            _bodies.Clear();
#endif
        }

#if UNITY_SERVER || UNITY_EDITOR
        private void ServerTick(uint tick)
        {
            KeepNeedsSource();
            _bodies.Clear();
            var motors = FishNetPredictedMotor.Spawned;
            for (var i = 0; i < motors.Count; i++)
            {
                var motor = motors[i];
                if (motor == null || !motor.IsSpawned)
                {
                    continue;
                }

                var state = motor.State;
                var phase = state.Armed ? state.Weapon.Phase : WeaponPhase.Ready;
                _bodies.Add(new SurvivalBody
                {
                    EntityId = motor.ObjectId,
                    Alive = motor.Combat != null && !motor.Combat.ServerDead,
                    Fired = (motor.QuantizedState.Flags & PoseFlags.Fired) != 0, // this tick's step fired or swung
                    Reloading = phase == WeaponPhase.Reloading,
                    Switching = phase == WeaponPhase.Switching,
                    Feet = state.Position,
                });
            }

            _service.Tick(tick, _bodies);
        }

        /// <summary>The inventory server may start after this one: it gets the needs source whenever it is there.</summary>
        private void KeepNeedsSource()
        {
            var items = FishNetInventory.Server;
            if (items != null && !ReferenceEquals(items.NeedsSource, _needsSource))
            {
                items.NeedsSource = _needsSource;
            }
        }

        private static bool SavedNeedsOf(int clientId, out int food, out int water, out bool bleeding)
        {
            var items = FishNetInventory.Server;
            if (items != null)
            {
                return items.TryGetNeeds(clientId, out food, out water, out bleeding);
            }

            (food, water, bleeding) = (SurvivalSettings.Full, SurvivalSettings.Full, false);
            return false;
        }

        private void OnDied(FishNetPlayerCombat victim, DeathEvent death) => _service?.OnDied(death);

        private void SendStatus(int clientId, in SurvivalStatus status)
        {
            if (!_serverManager.Clients.TryGetValue(clientId, out var connection) || !connection.IsActive ||
                !connection.IsAuthenticated)
            {
                return;
            }

            if (connection.IsLocalClient)
            {
                ClientSurvival.Set(status); // a host's own player
            }
            else
            {
                _serverManager.Broadcast(connection, new SurvivalStatusBroadcast { Status = status, Valid = true },
                    requireAuthenticated: true, Channel.Reliable);
            }
        }
#endif

        // ------------------------------------------------------------------ client

        private void OnClientState(ClientConnectionStateArgs args) => ClientSurvival.Clear(); // a new connection knows nothing

        private void OnStatus(SurvivalStatusBroadcast message, Channel channel)
        {
            if (message.Valid)
            {
                ClientSurvival.Set(message.Status);
            }
            else if (!_warnedCorrupt)
            {
                _warnedCorrupt = true;
                Debug.LogError($"{LogTag} a survival message could not be read; are server and client the same version?");
            }
        }
    }
}
