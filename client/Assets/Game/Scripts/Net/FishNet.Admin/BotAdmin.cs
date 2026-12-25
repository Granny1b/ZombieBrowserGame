#if !UNITY_WEBGL || UNITY_EDITOR // no bots in a browser
using System;
using System.Globalization;
using Game.Admin;
using UnityEngine;

namespace Game.Net.FishNet.Admin
{
    /// <summary>
    /// A bot that sends every admin request in turn, one each second, and logs what came of it (<c>-botAdmin</c>). It does not
    /// look at its role first, so without one it is the player who tries everything that is forbidden.
    /// <c>-botAdmin 35,-120</c> is the place it teleports to. Publishing and the restart are not in the round, because they
    /// disturb everybody: <see cref="BotAdminPublish"/>.
    /// </summary>
    internal sealed class BotAdmin : MonoBehaviour
    {
        private const float StartSeconds = 6f; // in the world by then, and the other one too
        private float _next = float.MaxValue;
        private int _step;
        private Vector2 _place;

        public static void AddTo(GameObject host)
        {
            var args = Environment.GetCommandLineArgs();
            var at = Array.FindIndex(args, a => string.Equals(a, "-botAdmin", StringComparison.OrdinalIgnoreCase));
            if (at < 0 || !BotAim.IsBot)
            {
                return;
            }

            var bot = host.AddComponent<BotAdmin>();
            var parts = at + 1 < args.Length ? args[at + 1].Split(',') : Array.Empty<string>();
            if (parts.Length == 2 && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
                float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
            {
                bot._place = new Vector2(x, z);
            }
        }

        private void OnEnable() => ClientAdmin.Local.Answered += OnAnswer;

        private void OnDisable() => ClientAdmin.Local.Answered -= OnAnswer;

        private static void OnAnswer(ushort number, AdminAnswer answer) => Debug.Log($"[Bot] admin request {number}: {answer}");

        private void Update()
        {
            if (NetServices.LocalPlayer == null)
            {
                _next = float.MaxValue;
                return;
            }

            if (_next == float.MaxValue)
            {
                _next = Time.time + StartSeconds;
            }

            if (Time.time < _next)
            {
                return;
            }

            _next = Time.time + 1f;
            var request = new AdminRequest { Reason = "bot" };
            switch (_step++ % 27)
            {
                case 0: (request.Action, request.On) = (AdminAction.Watch, true); break;
                case 1: (request.Action, request.On) = (AdminAction.GodMode, true); break;
                case 2: (request.Action, request.X, request.Z) = (AdminAction.TeleportToPlace, _place.x, _place.y); break;
                case 3: request.Action = AdminAction.Heal; break;
                case 4: (request.Action, request.Count) = (AdminAction.SpawnZombies, 3); break;
                case 5: request.Action = AdminAction.DropCrate; break;
                case 6: (request.Action, request.Player) = (AdminAction.TeleportToPlayer, Other()); break;
                case 7: (request.Action, request.Player) = (AdminAction.Bring, Other()); break;
                case 8: (request.Action, request.Player) = (AdminAction.Heal, Other()); break;
                case 9: (request.Action, request.Player, request.Minutes) = (AdminAction.Mute, Other(), 5); break;
                case 10: (request.Action, request.Player) = (AdminAction.Mute, Other()); break;
                case 11: (request.Action, request.On) = (AdminAction.GodMode, false); break;
                case 12: (request.Action, request.Player) = (AdminAction.Kick, Other()); break;
                case 13: (request.Action, request.Player, request.Minutes) = (AdminAction.Ban, Other(), 1); break;
                case 14: (request.Action, request.Player) = (AdminAction.Look, Other()); break;
                case 15: (request.Action, request.World) = (AdminAction.World, new WorldSettingRequest { Value = 1, Strength = 60, Seconds = 10 }); break;
                case 16: (request.Action, request.World) = (AdminAction.World, new WorldSettingRequest { Automatic = true, Seconds = 10 }); break;
                case 17: request.Action = AdminAction.Versions; break;
                case 18: (request.Action, request.Player) = (AdminAction.Bag, Other()); break;
                case 19: (request.Action, request.Amount) = (AdminAction.ItemCrate, 1); break;
                case 20: (request.Action, request.Metres) = (AdminAction.RemoveZombies, 20); break;
                case 21: (request.Action, request.Text) = (AdminAction.Say, "A test line from a bot."); break;
                case 22: request.Action = AdminAction.Bans; break;
                case 23: (request.Action, request.Account) = (AdminAction.EndBan, NobodysAccount); break; // there is nothing to end
                case 24: (request.Action, request.World) = (AdminAction.World, new WorldSettingRequest { Setting = WorldSettingId.TimeOfDay, Value = 23, Strength = 1, Seconds = 10 }); break;
                case 25: (request.Action, request.World) = (AdminAction.World, new WorldSettingRequest { Setting = WorldSettingId.WeatherProfile, Value = 3, Seconds = 10 }); break;
                case 26: (request.Action, request.World) = (AdminAction.World, new WorldSettingRequest { Setting = WorldSettingId.TimeOfDay, Automatic = true, Seconds = 10 }); break;
            }

            var number = ClientAdmin.Local.Send(request);
            if (ClientAdmin.Local.NumbersOf != Guid.Empty)
            {
                var n = ClientAdmin.Local.Numbers;
                Debug.Log($"[Bot] admin numbers of {ClientAdmin.Local.NumbersOf}: {n.Shots} shots, {n.Refused} refused, {n.PlayerHits} hit players, {n.Kills} kills, {n.Throttled} throttled");
            }

            var known = ClientAdmin.Local;
            if (known.Versions != null)
            {
                Debug.Log($"[Bot] admin knows: weapon version {known.Versions.Running} (asked {known.Versions.Asked}, newest {known.Versions.Newest}), " +
                          $"{known.Bag?.Items.Count ?? -1} things in a bag, {known.Bans?.List.Count ?? -1} bans"); // -1 = no answer
            }

            Debug.Log(string.Format(CultureInfo.InvariantCulture, "[Bot] admin request {0}: {1} for {2}, at {3:0.0} with {4} in the list, god {5}",
                number, request.Action, request.Player, NetServices.LocalPlayer.position, ClientAdmin.Local.Players.Count, ClientAdmin.Local.GodMode));
        }

        private static readonly Guid NobodysAccount = new Guid("11111111-2222-4333-8444-666666666666");

        /// <summary>The first other player in the list; without a list a made-up one, as somebody would who has no right to it.</summary>
        private static Guid Other()
        {
            foreach (var player in ClientAdmin.Local.Players)
            {
                if (!player.Has(AdminPlayerFlags.Self))
                {
                    return player.Character;
                }
            }

            return new Guid("11111111-2222-4333-8444-555555555555");
        }
    }
}
#endif
