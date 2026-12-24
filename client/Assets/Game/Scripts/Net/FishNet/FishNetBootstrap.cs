using System;
using System.Globalization;
using FishNet.Managing.Client;
using FishNet.Managing.Predicting;
using FishNet.Managing.Server;
using FishNet.Transporting;
using Game.Inventory;
using Game.Net.Combat;
using Game.Core;
using Game.Player;
using Game.Weapons;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Decides once, at start-up, what this process is (see <see cref="LaunchOptions"/>) and starts it:
    /// <list type="bullet">
    /// <item>Server: <c>-server</c>, or the Linux server build without <c>-bot</c>/<c>-connect</c>.</item>
    /// <item>Bot: <c>-bot -connect ws://host:7770</c>, the same Linux build as a headless client.</item>
    /// <item>Client: <c>-connect &lt;url&gt;</c>, or a WebGL page (endpoint derived from the page URL).</item>
    /// <item>Interactive: editor/desktop without arguments; the connect panel (Game.UI) starts things.</item>
    /// </list>
    /// A client that loses its connection reconnects on its own (<see cref="ClientJoin"/>, with the pauses of
    /// <see cref="ReconnectBackoff"/>: 1, 2, 4, then every 5 s) until the server let it in again. Client and bot modes also
    /// keep retrying when the first connect fails. A local stop (Disconnect button, shutdown) and host mode never reconnect.
    /// It also installs the shared character definitions: the hitbox layout becomes <see cref="HitboxLayout.Active"/>
    /// (client claims and the server's hit validation), and the character settings hash is logged when the server
    /// starts and when the client connects (<see cref="CharacterSettingsHash"/>), so mismatched builds are visible. The
    /// same line carries the weapon content hash and the starter kit hash (<see cref="WeaponCatalog.Describe"/>, ADR 005 W14).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FishNetBootstrap : MonoBehaviour
    {
        [Tooltip("The player movement definition (same asset as the NetPlayer prefab's); only hashed and logged here.")]
        [SerializeField] private CharacterMovementDefinition _movement;

        [Tooltip("Player hitboxes and eye heights; installed as HitboxLayout.Active at start-up.")]
        [SerializeField] private HitboxLayoutDefinition _hitboxes;

        [Tooltip("The build's weapon catalog (weapons, ammo, combat rules). Read ActiveWeapons instead: a published version may be in use.")]
        [SerializeField] private WeaponCatalog _weapons;

        private readonly ReconnectBackoff _reconnect = new ReconnectBackoff();

        /// <summary>
        /// The weapon catalog in use: the build's or a published version's numbers (<see cref="RunningWeapons"/>). Server and
        /// owners build the starter loadout from it (<see cref="StarterKitDefinition.TryBuild"/>). Null without one (players
        /// are unarmed). It changes only while nobody is in a game; never keep it.
        /// </summary>
        public static WeaponCatalog ActiveWeapons => WeaponCatalog.Active;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _bakedFor = null;
            _baked = null;
        }

        private static WeaponCatalog _bakedFor;
        private static WeaponSettings[] _baked;
        private static bool[] _bakedValid;

        /// <summary>
        /// The baked settings of the catalog weapon at wire index <paramref name="index"/> (client shot effects of other
        /// players, ADR 005 W11). Baked once per catalog, so a shot never bakes (no allocation per shot). False for -1, an
        /// index outside the catalog or no catalog.
        /// </summary>
        public static bool TryGetWeaponSettings(int index, ulong parts, out WeaponSettings settings)
        {
            if (parts != 0UL && Game.Inventory.ItemContent.Active is Game.Inventory.ItemContent content && content.TryGet(index, parts, out var fitted))
            {
                settings = fitted.Settings;
                return true;
            }

            return TryGetWeaponSettings(index, out settings);
        }

        /// <summary>The weapon as it comes, without parts.</summary>
        public static bool TryGetWeaponSettings(int index, out WeaponSettings settings)
        {
            settings = default;
            var catalog = ActiveWeapons;
            var weapons = catalog != null ? catalog.Weapons : null;
            if (weapons == null || index < 0 || index >= weapons.Length || weapons[index] == null)
            {
                return false;
            }

            if (_bakedFor != catalog || _baked == null || _baked.Length != weapons.Length)
            {
                _bakedFor = catalog;
                _baked = new WeaponSettings[weapons.Length];
                _bakedValid = new bool[weapons.Length];
            }

            if (!_bakedValid[index])
            {
                _baked[index] = catalog.Bake(weapons[index]);
                _bakedValid[index] = true;
            }

            settings = _baked[index];
            return true;
        }

        /// <summary>The id of the catalog weapon at wire index <paramref name="index"/>, or null.</summary>
        public static string WeaponIdAt(int index)
        {
            var weapons = ActiveWeapons != null ? ActiveWeapons.Weapons : null;
            return weapons != null && index >= 0 && index < weapons.Length && weapons[index] != null ? weapons[index].Id : null;
        }

        private FishNetSession _session;
        private ClientJoin _join;
        private ClientManager _clientManager;
        private LaunchOptions _launch;
        private float _nextBotLogTime;
        private ApiHttp _contentApi;
        private ServerWeaponStart _numbers; // null once the server started

        private void Awake()
        {
            _session = GetComponent<FishNetSession>();
            HitboxLayout.SetActive(_hitboxes != null ? _hitboxes.Bake() : null);
            RunningWeapons.Begin(_weapons, ItemContent.ProblemsWith);
            if (_movement == null || _hitboxes == null)
            {
                Debug.LogWarning("[Defs] the bootstrap is missing a character definition; code defaults are used " +
                                 "(regenerate with Tools > Setup > Create Grey-Box Scene).");
            }

            // The Linux server build doubles as the bot client: never let FishNet start a server on its own
            // just because the build is headless (it would also open server sockets in -bot mode).
            var serverManager = GetComponent<ServerManager>();
            if (serverManager != null)
            {
                serverManager.SetStartOnHeadless(false);
            }

            _launch = LaunchOptions.Parse(Environment.GetCommandLineArgs(), Environment.GetEnvironmentVariable,
                GameInfo.IsDedicatedServer);
            if (_launch.Mode == LaunchMode.Interactive && Application.platform == RuntimePlatform.WebGLPlayer &&
                NetEndpoint.TryFromPageUrl(Application.absoluteURL, _launch.Server.ServerId, out var pageEndpoint))
            {
                _launch.Mode = LaunchMode.Client;
                _launch.ConnectUrl = pageEndpoint.Url;
            }

            NetServices.Launch = _launch;
            NetServices.Reconnect = _reconnect;
            _join = new ClientJoin(_reconnect, endpoint => _session.StartClient(endpoint), () => Time.unscaledTime,
                BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0)) { KeepsTrying = _launch.IsClientMode };
            _join.Joined += OnJoined;
            _join.Ended += OnJoinEnded;
            NetServices.Join = _join;
            SharedContent.Set("character", CharacterSettingsHash.Compute(_movement, _hitboxes));
            Debug.Log($"[Net] {GameInfo.Describe()}, launch: {_launch.Describe()}");
            foreach (var warning in _launch.Warnings)
            {
                Debug.LogWarning($"[Net] {warning}");
            }
        }

        private void Start()
        {
            if (_session == null || !_session.isActiveAndEnabled)
            {
                Debug.LogError("[Net] no FishNetSession next to the bootstrap; nothing started.");
                return;
            }

            _session.ClientStateChanged += OnClientStateChanged;
            _session.ServerStateChanged += OnServerStateChanged;
            _clientManager = GetComponent<ClientManager>();
            if (_clientManager != null)
            {
                _clientManager.OnAuthenticated += RequestBotWeapon; // the server registers it requiring authentication
            }

            switch (_launch.Mode)
            {
                case LaunchMode.Server:
                    var saving = SaveOptions.FromEnvironment(Environment.GetEnvironmentVariable, out var problem);
                    if (problem != null)
                    {
                        Debug.LogError($"[Net] the server does not start: {problem}. Without an address nothing would be saved.");
                        if (Application.isBatchMode)
                        {
                            Application.Quit(1);
                        }

                        return;
                    }

                    RunningWeapons.Asked = saving?.ContentVersion ?? 0;
                    if (saving == null || saving.ContentVersion == 0)
                    {
                        if (saving == null && (Environment.GetEnvironmentVariable(SaveOptions.ContentVersionVariable)?.Trim() ?? string.Empty) is not ("" or "0"))
                        {
                            Debug.LogWarning($"[Content] {SaveOptions.ContentVersionVariable} is ignored: without {SaveOptions.UrlVariable} there is nowhere to get a version from");
                        }

                        StartServer();
                        break;
                    }

                    _contentApi = new ApiHttp(saving.ApiUrl);
                    _numbers = new ServerWeaponStart(new WeaponVersionLoader(_contentApi), saving.ContentVersion);
                    break;

                case LaunchMode.Client:
                case LaunchMode.Bot:
                    if (!NetEndpoint.TryParse(_launch.ConnectUrl, out var endpoint, out var error))
                    {
                        Debug.LogError($"[Net] cannot connect: {error}");
                        if (Application.isBatchMode)
                        {
                            Application.Quit(1);
                        }

                        return;
                    }

                    if (_launch.Mode == LaunchMode.Bot && _launch.BotSpeedhack)
                    {
                        // Test of the server's input step budget (ADR 005 W22): two inputs per server tick.
                        var time = GetComponent<global::FishNet.Managing.Timing.TimeManager>();
                        if (time != null)
                        {
                            time.SetTickRate((ushort)(time.TickRate * 2));
                            Debug.LogWarning($"[Bot] speedhack test: ticking at {time.TickRate} Hz (two inputs per server tick)");
                        }
                    }

                    _join.Play(endpoint);
                    break;
            }
        }

        private void StartServer()
        {
            if (!_session.StartServer(_launch.Server) && Application.isBatchMode)
            {
                Application.Quit(1); // let the container restart us
            }
        }

        /// <summary>The port opens only when it is certain which weapon numbers this server has (ADR 040).</summary>
        private void WaitForNumbers()
        {
            _contentApi.Tick();
            if (_numbers.Tick(Time.realtimeSinceStartup))
            {
                _contentApi.Close();
                (_numbers, _contentApi) = (null, null);
                StartServer();
            }
        }

        private void OnDestroy()
        {
            _contentApi?.Close();
            if (_session != null)
            {
                _session.ClientStateChanged -= OnClientStateChanged;
                _session.ServerStateChanged -= OnServerStateChanged;
            }

            if (_clientManager != null)
            {
                _clientManager.OnAuthenticated -= RequestBotWeapon;
            }

            if (NetServices.Join == _join)
            {
                NetServices.Join = null;
            }

            if (NetServices.Reconnect == _reconnect)
            {
                NetServices.Reconnect = null;
            }
        }

        private void OnServerStateChanged(NetConnectionState state)
        {
            if (state == NetConnectionState.Started)
            {
                var validation = NetServices.HitValidation;
                if (validation != null)
                {
                    validation.LogPolicy = _launch.FireLog; // -fireLog; off by default (ADR 005 round 1)
                    validation.ZeroSpread = _launch.ZeroSpread; // -zeroSpread: dev measurements only (ADR 005 W6)
                }

                // The combat rules (spread seed mode, health, kill feed) from the catalog; code defaults without one.
                var weapons = ActiveWeapons;
                var rules = weapons != null ? weapons.BakeRules() : Game.Net.Combat.CombatRulesSettings.Default;
                validation?.Configure(rules);
                NetServices.Damage?.Configure(rules);
                Debug.Log($"[Combat] server: health {rules.MaxHealthCentiHp / 100f:0.##} HP, kill feed {rules.KillFeedMode}, " +
                          $"spread {rules.SpreadSeedMode}{(_launch.ZeroSpread ? " (zeroSpread)" : string.Empty)}, " +
                          $"damage service {(NetServices.Damage != null ? "on" : "MISSING")}");

                // ADR 005 W22: the input catch-up runs in FishNetPredictedMotor (embedded FishNet, ZGZ patch (a)).
                // -replicateCap is for measurements only: FishNet's server input queue cap (the scene's is 15).
                var prediction = GetComponent<PredictionManager>();
                if (prediction != null && _launch.ReplicateCap > 0)
                {
                    prediction.SetMaximumServerReplicates((byte)Mathf.Clamp(_launch.ReplicateCap, 2, 255));
                }

                Debug.Log($"[Net] server input queue: cap {(prediction != null ? prediction.GetMaximumServerReplicates() : 0)}, " +
                          _launch.InputCatchUp.Describe());

                LogDefinitions("server");
            }
        }

        private void OnClientStateChanged(NetConnectionState state)
        {
            switch (state)
            {
                case NetConnectionState.Started: // only the socket; the server has not let us in yet
                    LogDefinitions("client");
                    break;

                case NetConnectionState.Stopped:
                    if (_session.LastDisconnectReason == DisconnectReason.LocalStop)
                    {
                        _join.Leave();
                        break;
                    }

                    _join.OnStopped();
                    if (_join.Step == JoinStep.Waiting)
                    {
                        Debug.Log($"[Net] reconnect attempt {_reconnect.Attempt} in {_reconnect.NextAttemptTime - Time.unscaledTime:0}s " +
                                  $"({_session.LastDisconnectReason}, {_join.LastRefusal})");
                    }

                    break;
            }
        }

        private void OnJoined()
        {
            if (_reconnect.Attempt > 0)
            {
                Debug.Log($"[Net] reconnected after {_reconnect.Attempt} attempt(s)");
            }
        }

        private void OnJoinEnded(JoinRefusal why)
        {
            if (why != JoinRefusal.None)
            {
                Debug.LogWarning($"[Net] not in the game: {why}");
            }
        }

        /// <summary>
        /// Bots with <c>-botWeapon</c> (ADR 005 round 2): ask the server, once authenticated (before the start scene
        /// loaded, so it reaches the server before the player is spawned; reliable and ordered), to put that catalog weapon
        /// in this client's starter kit. The server decides (<see cref="FishNetPlayerSpawner"/>, <see cref="DevLoadoutGate"/>:
        /// only with <c>-allowDevLoadout</c> or on an editor host) and tells the owner with the spawn. In the editor the Weapon
        /// Creator's "Try it" (ADR 012) asks in the same way for the player.
        /// </summary>
        private void RequestBotWeapon()
        {
            var weapon = _launch.Mode == LaunchMode.Bot ? _launch.BotWeapon : null;
#if UNITY_EDITOR
            if (_launch.Mode != LaunchMode.Bot)
            {
                weapon = UnityEditor.SessionState.GetString(LaunchOptions.EditorWeaponKey, string.Empty); // "Try it"
            }
#endif
            if (string.IsNullOrEmpty(weapon))
            {
                return;
            }

            var index = ActiveWeapons != null ? ActiveWeapons.IndexOf(weapon) : -1;
            if (index < 0 || index >= 255)
            {
                Debug.LogWarning($"[Bot] {weapon} is not in the weapon catalog; using the plain starter kit");
                return;
            }

            var client = GetComponent<ClientManager>();
            if (client != null)
            {
                client.Broadcast(new DevLoadoutBroadcast { WeaponIndex = (byte)index }, Channel.Reliable);
                Debug.Log($"[Bot] asked the server for {weapon} (catalog index {index}) in the starter kit");
            }
        }

        /// <summary>One <c>[Defs]</c> line: compare the server's with each client's to spot mismatched builds.</summary>
        public void LogDefinitions(string side) =>
            Debug.Log($"[Defs] {side}: {CharacterSettingsHash.Describe(_movement, _hitboxes)}; {WeaponCatalog.Describe(ActiveWeapons)}");

        private void Update()
        {
            if (_numbers != null)
            {
                WaitForNumbers();
            }

            _join.Tick();
            if (_launch.Mode == LaunchMode.Bot)
            {
                LogBotStatus();
            }
        }

        /// <summary>
        /// One line per stats interval, so load tests can see that bots are connected and moving, and what the
        /// network looks like from the client side: RTT, reconcile corrections, traffic and debug-fire shots.
        /// </summary>
        private static int CountCarried(ClientInventory items)
        {
            var count = 0;
            foreach (var item in items.Equipment)
            {
                count += item.IsEmpty ? 0 : 1;
            }

            foreach (var item in items.Backpack)
            {
                count += item.IsEmpty ? 0 : 1;
            }

            return count;
        }

        private void LogBotStatus()
        {
            var interval = _launch.Server.StatsIntervalSeconds;
            if (interval <= 0f || Time.unscaledTime < _nextBotLogTime)
            {
                return;
            }

            _nextBotLogTime = Time.unscaledTime + interval;
            var c = CultureInfo.InvariantCulture;
            var player = NetServices.LocalPlayer;
            var position = player != null
                ? string.Format(c, "({0:0.0}, {1:0.0}, {2:0.0})", player.position.x, player.position.y, player.position.z)
                : "none";
            var prediction = _session.Prediction;
            var traffic = _session.ClientTraffic;
            var motor = player != null ? player.GetComponent<FishNetPredictedMotor>() : null;
            var view = FishNetRemoteView.Clock;
            var bot = BotAim.Totals;
            var weaponId = motor != null && motor.State.Armed
                ? WeaponIdAt(motor.Loadout.Get(motor.State.Weapon.Slot).WeaponIndex) ?? "?"
                : "none";
            var items = ClientInventory.Local;
            // Counters are totals of this bot process (they survive respawns, which are new player objects).
            Debug.Log(string.Format(c,
                "[Bot] {0} tick {1} rtt {2} ms player {3} | reconciles {4}, corrections {5} (last {6:0.000} m, mean {7:0.000} m, max {8:0.000} m) " +
                "| rx {9:0.0} kB/s {10:0} msg/s, tx {11:0.0} kB/s | shots {12} (client hits {13}, unaimed {16}) | vaults {17} | view {14:0.00} ticks behind newest (resyncs {15}) " +
                "| weapon pred {18}/{19} reconciles off ({44} while dead; {20}), inventory corrections {21}/{22} ({45} while dead), reloads {23}, switches {24} (melee {26}), trigger drops {25}, spells {27}, presses {28}, engaged ticks {29} " +
                "| weapon {30}{31} | hit confirms {32} (head {33}), kills {34}, damage taken {35}, deaths {36}, lives {37} " +
                "| items: requests {38} (done {39}, refused {40}), carried {41}, loadout changes {42} (late {43}), parts on {46}, off {47}, refused {48} | changes: {49}",
                _session.ClientState, _session.Tick, _session.RoundTripMs, position,
                prediction.Reconciles, prediction.Corrections, prediction.Last, prediction.MeanCorrection, prediction.Max,
                traffic.BytesInPerSecond / 1024f, traffic.PacketsInPerSecond, traffic.BytesOutPerSecond / 1024f,
                WeaponFireSender.TotalShotsFired, WeaponFireSender.TotalClaimedHits,
                view.IsRunning ? view.NewestTick - view.Current.Value : 0d, view.Resyncs,
                BotAim.ShotsUnaimed, motor != null ? motor.OwnerVaults : 0,
                prediction.Weapon.Mismatched, prediction.Weapon.Compared, prediction.Weapon.Describe(),
                prediction.Weapon.InventoryCorrections, prediction.Weapon.InventoryMessages,
                bot.Reloads, bot.Switches, bot.TriggerDrops, bot.MeleeSwitches, bot.Spells, bot.Presses, bot.EngagedTicks,
                weaponId, motor != null && motor.IsDeadView ? " (dead)" : string.Empty,
                BotAim.HitConfirms, BotAim.HeadHits, BotAim.Kills, BotAim.DamageTaken, BotAim.Deaths, BotAim.Spawns,
                items.Requests, items.Done, items.Refused, CountCarried(items),
                prediction.Weapon.LoadoutChanges, prediction.Weapon.LateLoadoutChanges, prediction.Weapon.MismatchedDead,
                prediction.Weapon.InventoryCorrectionsDead, BotLooter.PartsFitted, BotLooter.PartsTakenOff, BotLooter.PartsRefused,
                LoadoutChangeWatch.Describe()));
        }
    }
}
