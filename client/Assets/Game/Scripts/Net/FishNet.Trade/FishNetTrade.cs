using System;
using System.Globalization;
using Game.Core;
using Game.Inventory;
using UnityEngine;
using UnityEngine.Scripting;

// Nothing references this assembly: it installs itself, so the linker has to be told to keep it.
[assembly: AlwaysLinkAssembly]

namespace Game.Net.FishNet.Trade
{
    /// <summary>
    /// The netcode side of trading (ADR 021): on clients it finds the other player the F key would ask, and starts the test
    /// bot with <c>-botTrade [seconds]</c>. The trade itself travels with the inventory's messages and is decided by the
    /// inventory server; nothing here decides anything.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class FishNetTrade : MonoBehaviour, ITradePartners
    {
        private const string LogTag = "[Trade]";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            var session = FindFirstObjectByType<FishNetSession>();
            if (session != null && session.GetComponent<FishNetTrade>() == null)
            {
                session.gameObject.AddComponent<FishNetTrade>();
            }
        }

        private void OnEnable()
        {
            if (!GameInfo.IsDedicatedServer || BotAim.IsBot)
            {
                TradePartners.Finder = this;
            }
        }

        private void OnDisable()
        {
            if (ReferenceEquals(TradePartners.Finder, this))
            {
                TradePartners.Finder = null;
            }
        }

        private void Start()
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            if (BotAim.IsBot && TryParseBot(Environment.GetCommandLineArgs(), out var seconds))
            {
                var seed = (NetServices.Launch.Account ?? string.Empty).GetHashCode() ^ Environment.TickCount;
                var bot = BotTrader.Create(ClientInventory.Local, this, seconds, seed);
                BotAim.Errand = bot;
                Debug.Log(bot != null ? $"{LogTag} this bot trades" : $"{LogTag} no safe zone for this bot on this map");
            }
#endif
        }

        /// <summary><c>-botTrade</c>, then optionally the seconds after which it stops trading and shows what it has.</summary>
        internal static bool TryParseBot(string[] args, out float seconds)
        {
            seconds = 0f;
            for (var i = 0; i < args.Length; i++)
            {
                if (!string.Equals(args[i], "-botTrade", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (i + 1 < args.Length && float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var given))
                {
                    seconds = Mathf.Max(0f, given);
                }

                return true;
            }

            return false;
        }

        public bool TryFindNearest(Vector3 feet, float metres, out int clientId, out float distance)
        {
            clientId = -1;
            distance = metres;
            foreach (var motor in FishNetPredictedMotor.Spawned)
            {
                if (motor == null || !motor.IsSpawned || motor.IsOwner || !motor.IsDrawn || motor.IsDeadView || motor.OwnerId < 0)
                {
                    continue;
                }

                var to = motor.VisualPosition - feet;
                var d = to.magnitude;
                if (d <= distance && Mathf.Abs(to.y) <= 1.5f)
                {
                    clientId = motor.OwnerId;
                    distance = d;
                }
            }

            return clientId >= 0;
        }
    }
}
