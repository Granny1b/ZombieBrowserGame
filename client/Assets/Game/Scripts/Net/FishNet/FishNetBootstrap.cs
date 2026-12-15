using System;
using System.Globalization;
using FishNet.Managing.Server;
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
    /// A client that loses its connection reconnects on its own (<see cref="ReconnectBackoff"/>: 1, 2, 4, then every
    /// 5 s) until it is connected again. Client and bot modes also keep retrying when the first connect fails.
    /// A local stop (Disconnect button, shutdown) and host mode never reconnect.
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

        [Tooltip("The weapon catalog (weapons, ammo, combat rules); its content hash joins the [Defs] line.")]
        [SerializeField] private WeaponCatalog _weapons;

        private readonly ReconnectBackoff _reconnect = new ReconnectBackoff();

        /// <summary>
        /// The weapon catalog of the running bootstrap (set in Awake, before any player spawns): server and owners build
        /// the starter loadout from it (<see cref="StarterKitDefinition.TryBuild"/>). Null without one (players are unarmed).
        /// </summary>
        public static WeaponCatalog ActiveWeapons { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => ActiveWeapons = null;

        private FishNetSession _session;
        private LaunchOptions _launch;
        private float _nextBotLogTime;

        private void Awake()
        {
            _session = GetComponent<FishNetSession>();
            HitboxLayout.SetActive(_hitboxes != null ? _hitboxes.Bake() : null);
            ActiveWeapons = _weapons;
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
            switch (_launch.Mode)
            {
                case LaunchMode.Server:
                    if (!_session.StartServer(_launch.Server) && Application.isBatchMode)
                    {
                        Application.Quit(1); // let the container restart us
                    }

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

                    _session.StartClient(endpoint);
                    break;
            }
        }

        private void OnDestroy()
        {
            if (_session != null)
            {
                _session.ClientStateChanged -= OnClientStateChanged;
                _session.ServerStateChanged -= OnServerStateChanged;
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
                }

                LogDefinitions("server");
            }
        }

        private void OnClientStateChanged(NetConnectionState state)
        {
            switch (state)
            {
                case NetConnectionState.Started:
                    if (_reconnect.Attempt > 0)
                    {
                        Debug.Log($"[Net] reconnected after {_reconnect.Attempt} attempt(s)");
                    }

                    _reconnect.Reset();
                    LogDefinitions("client");
                    break;

                case NetConnectionState.Starting:
                    _reconnect.CancelPending(); // a connect (ours or the panel's) is under way
                    break;

                case NetConnectionState.Stopped:
                    if (ShouldReconnect())
                    {
                        var delay = _reconnect.Schedule(Time.unscaledTime);
                        Debug.Log($"[Net] reconnect attempt {_reconnect.Attempt} in {delay:0}s ({_session.LastDisconnectReason})");
                    }
                    else
                    {
                        _reconnect.Reset();
                    }

                    break;
            }
        }

        /// <summary>One <c>[Defs]</c> line: compare the server's with each client's to spot mismatched builds.</summary>
        public void LogDefinitions(string side) =>
            Debug.Log($"[Defs] {side}: {CharacterSettingsHash.Describe(_movement, _hitboxes)}; {WeaponCatalog.Describe(_weapons)}");

        private bool ShouldReconnect()
        {
            var reason = _session.LastDisconnectReason;
            if (reason == DisconnectReason.LocalStop || !_session.ClientEndpoint.HasValue ||
                _session.ServerState != NetConnectionState.Stopped) // host: the local server is gone too
            {
                return false;
            }

            // A lost connection always; a failed connect only when retrying already, or when the launch asked
            // for a client (a mistyped address in the panel should not retry forever).
            return reason == DisconnectReason.ConnectionLost || _reconnect.Attempt > 0 || _launch.IsClientMode;
        }

        private void Update()
        {
            if (_reconnect.TryConsume(Time.unscaledTime) && _session.ClientState == NetConnectionState.Stopped &&
                _session.ClientEndpoint.HasValue)
            {
                _session.StartClient(_session.ClientEndpoint.Value);
            }

            if (_launch.Mode == LaunchMode.Bot)
            {
                LogBotStatus();
            }
        }

        /// <summary>
        /// One line per stats interval, so load tests can see that bots are connected and moving, and what the
        /// network looks like from the client side: RTT, reconcile corrections, traffic and debug-fire shots.
        /// </summary>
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
            var fire = player != null ? player.GetComponent<WeaponFireSender>() : null;
            var botAim = player != null ? player.GetComponent<BotAim>() : null;
            var motor = player != null ? player.GetComponent<FishNetPredictedMotor>() : null;
            var view = FishNetRemoteView.Clock;
            Debug.Log(string.Format(c,
                "[Bot] {0} tick {1} rtt {2} ms player {3} | reconciles {4}, corrections {5} (last {6:0.000} m, mean {7:0.000} m, max {8:0.000} m) " +
                "| rx {9:0.0} kB/s {10:0} msg/s, tx {11:0.0} kB/s | shots {12} (client hits {13}, skipped {16}) | vaults {17} | view {14:0.00} ticks behind newest (resyncs {15}) " +
                "| weapon pred {18}/{19} reconciles off ({20}), inventory corrections {21}/{22}, reloads {23}, switches {24}, trigger drops {25}",
                _session.ClientState, _session.Tick, _session.RoundTripMs, position,
                prediction.Reconciles, prediction.Corrections, prediction.Last, prediction.MeanCorrection, prediction.Max,
                traffic.BytesInPerSecond / 1024f, traffic.PacketsInPerSecond, traffic.BytesOutPerSecond / 1024f,
                fire != null ? fire.ShotsFired : 0, fire != null ? fire.ClaimedHits : 0,
                view.IsRunning ? view.NewestTick - view.Current.Value : 0d, view.Resyncs,
                botAim != null ? botAim.ShotsSkipped : 0, motor != null ? motor.OwnerVaults : 0,
                prediction.Weapon.Mismatched, prediction.Weapon.Compared, prediction.Weapon.Describe(),
                prediction.Weapon.InventoryCorrections, prediction.Weapon.InventoryMessages,
                botAim != null ? botAim.Reloads : 0, botAim != null ? botAim.Switches : 0,
                botAim != null ? botAim.TriggerDrops : 0));
        }
    }
}
