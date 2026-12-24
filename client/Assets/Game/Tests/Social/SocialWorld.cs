using System;
using System.Collections.Generic;
using System.Linq;
using Game.Account;
using Game.Contracts.Accounts;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.Social;
using Game.Core;
using Game.Net;
using Game.Social;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.Social
{
    /// <summary>A logged-in page with an API that answers when told, and a clock that is turned by hand.</summary>
    internal sealed class SocialWorld : IApiHttp, ILoginStore
    {
        public const string Me = "me";
        public const string Kalle = "kalle";
        public const string Lisa = "lisa";

        public sealed class Call
        {
            public string Route;
            public object Body;
            public Action<int, string> Answer;
        }

        public readonly List<Call> Open = new List<Call>();
        public readonly AccountClient Account;
        public readonly ClientJoin Join;
        public readonly SocialClient Social;
        public float Now = 100f;
        private string _token = string.Empty;

        public SocialWorld(bool loggedIn = true)
        {
            Account = new AccountClient(this, this, "1");
            Join = new ClientJoin(new ReconnectBackoff(), _ => true, () => Now, 1ul);
            Social = new SocialClient(Account, Join, () => Now);
            if (loggedIn)
            {
                LogIn(Me);
            }
        }

        void IApiHttp.Get(string route, string bearer, Action<int, string> answer) => ((IApiHttp)this).Post(route, bearer, null, answer);

        void IApiHttp.Post(string route, string bearer, object body, Action<int, string> answer, float seconds) =>
            Open.Add(new Call { Route = route, Body = body, Answer = answer });

        string ILoginStore.Read() => _token;

        void ILoginStore.Write(string refreshToken) => _token = refreshToken;

        public void LogIn(string account)
        {
            Account.LogIn(account, "a long password", _ => { });
            Take(ApiRoutes.AuthLogin).Answer(200, JsonUtility.ToJson(new AuthResponse
            {
                accountId = account, name = account, accessToken = "access", refreshToken = "refresh",
            }));
        }

        public bool Has(string route) => Open.Any(c => c.Route == route);

        public Call Take(string route)
        {
            var call = Open.FirstOrDefault(c => c.Route == route);
            Assert.That(call, Is.Not.Null, $"no call to {route}, but: {string.Join(", ", Open.Select(c => c.Route))}");
            Open.Remove(call);
            return call;
        }

        public void Answer(string route, SocialResponse answer) => Take(route).Answer(200, JsonUtility.ToJson(answer));

        public void Refuse(string route, string code, int status = 409) =>
            Take(route).Answer(status, JsonUtility.ToJson(new ApiErrorResponse { code = code, error = "x" }));

        /// <summary>Time goes on, and the next question is answered like this.</summary>
        public void Poll(SocialResponse answer, float seconds = 5f)
        {
            Now += seconds;
            Social.Tick();
            Answer(ApiRoutes.Social, answer);
        }

        public void Tick(float seconds = 0f)
        {
            Now += seconds;
            Social.Tick();
        }

        // ------------------------------------------------------------------ answers

        public static FriendDto Friend(string id, bool online = true, bool inWorld = false) =>
            new FriendDto { accountId = id, characterName = NameOf(id), online = online, inWorld = inWorld };

        public static PartyMemberDto Member(string id, bool ready = false, bool online = true, bool inWorld = false) =>
            new PartyMemberDto { accountId = id, characterName = NameOf(id), ready = ready, online = online, inWorld = inWorld };

        public static string NameOf(string id) => char.ToUpperInvariant(id[0]) + id.Substring(1) + "man";

        public static SocialResponse Alone(params FriendDto[] friends) => new SocialResponse { friends = friends, pollSeconds = 3 };

        /// <summary>The first member leads.</summary>
        public static SocialResponse Party(params PartyMemberDto[] members) => new SocialResponse
        {
            party = new PartyDto { id = "p1", leaderAccountId = members[0].accountId, members = members, startServerId = string.Empty, maxMembers = 4 },
            pollSeconds = 3,
        };

        public static SocialResponse Called(int startNo, params PartyMemberDto[] members)
        {
            var answer = Party(members);
            (answer.party.called, answer.party.startNo, answer.party.startServerId) = (true, startNo, "1");
            return answer;
        }
    }
}
