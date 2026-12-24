using System;
using Game.Contracts.Api;
using Game.Contracts.Servers;

namespace Game.Account
{
    /// <summary>
    /// The game servers as the menu shows them (ADR 035). Asks every ten seconds, and only while the page with them is open.
    /// An older API does not know the question: then there is nothing to show, and the player plays on the page's server.
    /// Pure, with a clock.
    /// </summary>
    public sealed class ServerChoice
    {
        public const float PollSeconds = 10f;
        private const float UnknownSeconds = 60f;
        private const int MostFailures = 3; // so long the last answer is still shown

        private readonly AccountClient _account;
        private readonly Func<float> _now;
        private int _asked;
        private bool _asking;
        private float _askedAt;
        private float _next;
        private int _failures;

        /// <param name="now">Seconds.</param>
        public ServerChoice(AccountClient account, Func<float> now) => (_account, _now) = (account, now);

        /// <summary>Null = not known: the API is older, or has not answered.</summary>
        public ServerDto[] Servers
        {
            get => _account.Servers;
            private set => _account.Servers = value;
        }

        /// <summary>Counts every change of what is shown.</summary>
        public int Version { get; private set; }

        /// <summary>The one the player goes to; null when it is not in the list.</summary>
        public ServerDto Current => Servers != null ? Array.Find(Servers, s => s.id == _account.ServerId) : null;

        /// <summary>There is another one to go to.</summary>
        public bool HasOthers => Servers != null && Array.Exists(Servers, s => s.id != _account.ServerId);

        /// <summary>What the server is called, also when it is not in the list.</summary>
        public string NameOf(string id)
        {
            var server = Servers != null ? Array.Find(Servers, s => s.id == id) : null;
            return server != null && !string.IsNullOrWhiteSpace(server.name) ? server.name.Trim() : "server " + id;
        }

        /// <summary>Every frame while the page is open.</summary>
        public void Tick()
        {
            var now = _now();
            if (_asking && now - _askedAt < UnknownSeconds || now < _next)
            {
                return;
            }

            _asking = true;
            _askedAt = now;
            var number = ++_asked;
            _account.Send<ServerListResponse>(false, ApiRoutes.Servers, null, (answer, _) =>
            {
                if (number == _asked)
                {
                    _asking = false;
                    Take(answer);
                }
            });
        }

        private void Take(ServerListResponse answer)
        {
            var before = Describe(Servers);
            if (answer != null)
            {
                _failures = 0;
                Servers = Array.FindAll(answer.servers ?? Array.Empty<ServerDto>(), s => s != null && ApiAddress.IsServerId(s.id));
            }
            else if (++_failures >= MostFailures)
            {
                Servers = null;
            }

            _next = _now() + (Servers != null ? PollSeconds : UnknownSeconds);
            if (Describe(Servers) != before)
            {
                Version++;
            }
        }

        private static string Describe(ServerDto[] servers) =>
            servers == null ? null : UnityEngine.JsonUtility.ToJson(new ServerListResponse { servers = servers });
    }
}
