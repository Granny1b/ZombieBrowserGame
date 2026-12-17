using System;
using System.Collections.Generic;
using System.Linq;
using FishNet.Managing.Server;
using FishNet.Transporting;
using Game.Inventory;
using Game.Net.Combat;
using Game.SafeZone;
using UnityEngine;
using UnityEngine.Scripting;

// Nothing references this assembly: it installs itself, so the linker has to be told to keep it.
[assembly: AlwaysLinkAssembly]

namespace Game.Net.FishNet.SafeZone
{
    /// <summary>
    /// Server: puts the safe zone's damage rule to work while the server runs (ADR 020 Z1). On clients it does nothing, but for
    /// the test bot with <c>-botStash</c>.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FishNetSafeZone : MonoBehaviour
    {
        private const string LogTag = "[SafeZone]";

        private ServerManager _server;
        private SafeZoneLaunchOptions _options;
        private IDamageRule _rule;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            var session = FindFirstObjectByType<FishNetSession>();
            if (session != null && session.GetComponent<FishNetSafeZone>() == null)
            {
                session.gameObject.AddComponent<FishNetSafeZone>();
            }
        }

        private void Awake()
        {
            _server = GetComponent<ServerManager>();
            var warnings = new List<string>();
            _options = SafeZoneLaunchOptions.Parse(Environment.GetCommandLineArgs(), warnings);
            foreach (var warning in warnings)
            {
                Debug.LogWarning($"{LogTag} {warning}");
            }
        }

        private void Start()
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            if (BotAim.IsBot && _options.BotUsesStash)
            {
                var bot = BotStasher.Create(ClientInventory.Local, _options.BotStashSeconds, (NetServices.Launch.Account ?? string.Empty).GetHashCode() ^ Environment.TickCount);
                BotAim.Errand = bot;
                Debug.Log(bot != null ? $"{LogTag} this bot uses the stash" : $"{LogTag} no stash for this bot on this map");
            }
#endif
        }

        private void OnEnable()
        {
            if (_server != null)
            {
                _server.OnServerConnectionState += OnServerState;
            }
        }

        private void OnDisable()
        {
            if (_server != null)
            {
                _server.OnServerConnectionState -= OnServerState;
            }

            Stop();
        }

        private void Stop()
        {
            DamageRules.Remove(_rule);
            _rule = null;
        }

        private void OnServerState(ServerConnectionStateArgs args)
        {
            if (!_server.IsAnyServerStarted())
            {
                Stop();
                return;
            }

            if (_rule != null || args.ConnectionState != LocalConnectionState.Started)
            {
                return;
            }

            _rule = SafeZoneRuleFactory.Create(FindPlace, () => Time.realtimeSinceStartupAsDouble, _options.HurtSeconds);
            var zones = MapInfo.Active != null ? MapInfo.Active.Zones.Count(z => z.IsSafe) : 0;
            if (_rule == null)
            {
                Debug.LogError($"{LogTag} this build has no rule for safe zones: PLAYERS CAN BE HURT IN THEM.");
                return;
            }

            DamageRules.Add(_rule);
            Debug.Log($"{LogTag} server: {zones} safe zone(s) on this map" + (_options.HurtSeconds > 0f
                ? $", no protection for {_options.HurtSeconds:0.#} s after hurting a player"
                : string.Empty));
        }

        private static bool FindPlace(int entityId, out Vector3 feet)
        {
            foreach (var motor in FishNetPredictedMotor.Spawned)
            {
                if (motor.IsSpawned && motor.ObjectId == entityId)
                {
                    feet = motor.State.Position;
                    return true;
                }
            }

            feet = default;
            return false;
        }
    }
}
