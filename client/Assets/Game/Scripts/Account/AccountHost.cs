using System;
using Game.Contracts.Common;
using Game.Core;
using Game.Net;
using Game.Weapons;
using UnityEngine;

namespace Game.Account
{
    /// <summary>Makes the <see cref="AccountClient"/> of this process when it has an API, and turns its clock.</summary>
    public sealed class AccountHost : MonoBehaviour
    {
        /// <summary>The password of a bot's account. From the environment only, never a command line.</summary>
        public const string BotPasswordVariable = "ZGZ_PASSWORD";

        private ApiHttp _http;

        /// <summary>Null without an API: a direct connection, the editor, a server.</summary>
        public static AccountClient Active { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Active = null;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            var launch = NetServices.Launch;
            if (launch == null || launch.Mode == LaunchMode.Server || NetServices.Join == null || launch.Mode == LaunchMode.Bot && launch.Account == null)
            {
                return;
            }

            var origin = ApiAddress.Of(launch.ApiUrl, launch.ConnectUrl, out var serverId);
            var isBot = launch.Mode == LaunchMode.Bot;
            if (origin == null)
            {
                return;
            }

            if (!isBot && origin.StartsWith("http:", StringComparison.Ordinal) && !new Uri(origin).IsLoopback)
            {
                Debug.LogWarning("[Account] no accounts: a password does not go over a connection that anybody can read (use https)");
                return;
            }

            var host = new GameObject(nameof(AccountHost)).AddComponent<AccountHost>();
            DontDestroyOnLoad(host.gameObject);
            host._http = new ApiHttp(origin);
            Active = new AccountClient(host._http, isBot ? new NoStore() : (ILoginStore)new LoginStore(), serverId);
            NetServices.Join.Tickets = isBot
                ? new BotAccount(Active, launch.Account, Environment.GetEnvironmentVariable(BotPasswordVariable) ?? string.Empty)
                : (IJoinTickets)Active;
            NetServices.Join.Content = new WeaponVersionLoader(host._http);
            if (!isBot)
            {
                Active.Check();
            }

            Debug.Log($"[Account] accounts at {origin}, game server {serverId}");
        }

        private void Update() => _http.Tick();

        private void OnDestroy() => _http.Close();

        private sealed class NoStore : ILoginStore
        {
            private string _token = string.Empty;

            public string Read() => _token;

            public void Write(string refreshToken) => _token = refreshToken;
        }
    }

    /// <summary>Where the accounts of a game server are.</summary>
    public static class ApiAddress
    {
        private const string PlayPath = "/play/";
        private const int LongestServerId = 32; // as in the API

        /// <summary>What the API takes for the id of a game server. It becomes part of an address, so nothing else may be in it.</summary>
        public static bool IsServerId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > LongestServerId)
            {
                return false;
            }

            foreach (var c in id)
            {
                if (!(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '-' || c == '_'))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>This address leads through the proxy, so another game server is only another path.</summary>
        public static bool IsProxied(NetEndpoint target) => target.Path != null && target.Path.StartsWith(PlayPath, StringComparison.Ordinal);

        /// <summary>The same address, but to this game server (<c>/play/2</c>). A direct address stays as it is.</summary>
        public static NetEndpoint To(NetEndpoint target, string serverId) =>
            IsProxied(target) && IsServerId(serverId)
                ? new NetEndpoint(target.Transport, target.Secure, target.Host, target.Port, PlayPath + serverId)
                : target;

        /// <summary>
        /// The origin of the API: <paramref name="api"/> when given, else the host whose proxy leads to the game server
        /// (<c>wss://host/play/1</c>). Null for a direct address. <paramref name="serverId"/>: the number in that path.
        /// </summary>
        public static string Of(string api, string gameServer, out string serverId)
        {
            serverId = "1";
            NetEndpoint.TryParse(gameServer, out var endpoint, out _);
            var path = endpoint.Path ?? string.Empty;
            var isProxied = path.StartsWith(PlayPath, StringComparison.Ordinal) && path.Length > PlayPath.Length;
            if (isProxied)
            {
                serverId = path.Substring(PlayPath.Length).Trim('/');
            }

            if (!string.IsNullOrWhiteSpace(api))
            {
                return Uri.TryCreate(api.Trim(), UriKind.Absolute, out var given) && (given.Scheme == "https" || given.Scheme == "http")
                    ? given.GetLeftPart(UriPartial.Authority)
                    : null;
            }

            return isProxied && endpoint.Transport == NetTransportKind.WebSocket &&
                   Uri.TryCreate(endpoint.Url, UriKind.Absolute, out var url)
                ? (endpoint.Secure ? "https://" : "http://") + url.Authority
                : null;
        }
    }

    /// <summary>A bot's account: logs in, or makes the account and a character of the same name, and then gets tickets.</summary>
    public sealed class BotAccount : IJoinTickets
    {
        private readonly AccountClient _account;
        private readonly string _name;
        private readonly string _password;

        public BotAccount(AccountClient account, string name, string password)
        {
            _account = account;
            _name = name;
            _password = password;
        }

        public void Get(Action<TicketAnswer> answer)
        {
            if (_account.Playing.Length > 0)
            {
                _account.Get(answer);
                return;
            }

            void Next(string code, Action then)
            {
                if (code.Length == 0)
                {
                    then();
                    return;
                }

                Debug.LogWarning($"[Account] bot {_name}: {code}");
                answer(new TicketAnswer { Why = JoinRefusal.NotReady }); // tries again
            }

            void Choose() => _account.LoadCharacters(code => Next(code, () =>
            {
                if (_account.Characters.Length == 0)
                {
                    _account.CreateCharacter(_name, made => Next(made, Play));
                }
                else
                {
                    Play();
                }
            }));

            void Play()
            {
                _account.Play(_account.Selected);
                _account.Get(answer);
            }

            _account.LogIn(_name, _password, code =>
            {
                if (code == ApiErrorCodes.WrongLogin)
                {
                    _account.Register(_name, _password, string.Empty, made => Next(made, Choose));
                }
                else
                {
                    Next(code, Choose);
                }
            });
        }
    }
}
