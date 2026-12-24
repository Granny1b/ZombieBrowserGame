using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Game.Contracts.Api;
using Game.Contracts.Common;
using Game.Contracts.Content;
using Game.Contracts.GameServer;
using Game.Inventory.Match;
using Game.Net;
using NUnit.Framework;
using UnityEngine;

namespace Game.Inventory.Tests
{
    /// <summary>What an admin does through the API (ADR 045): the calls as they go out, and what a refusal says.</summary>
    public sealed class RunApiTests
    {
        private const string Run = "0b8f0f5e-1111-4222-8333-444444444444";
        private const string Token = "test-token-of-no-real-server";
        private static readonly Guid Admin = new Guid("a0000000-0000-4000-8000-000000000001");

        /// <summary>One call to a server on this PC that gives one answer. The request as it arrived comes back too.</summary>
        private static string Call(string status, string answer, Action<IRunApi> ask, Func<bool> isAnswered)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var api = new HttpRunApi(new SaveOptions { ApiUrl = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}", Token = Token }, () => Run);
            try
            {
                var request = Task.Run(() =>
                {
                    using var client = listener.AcceptTcpClient();
                    client.ReceiveTimeout = 5000;
                    var stream = client.GetStream();
                    var text = ReadAll(stream);
                    var bytes = Encoding.UTF8.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: {Encoding.UTF8.GetByteCount(answer)}\r\nConnection: close\r\n\r\n{answer}");
                    stream.Write(bytes, 0, bytes.Length);
                    return text;
                });
                ask(api);
                for (var i = 0; i < 1000 && !isAnswered(); i++)
                {
                    api.Tick();
                    Thread.Sleep(10);
                }

                Assert.That(isAnswered(), "no answer");
                Assert.That(request.Wait(1000));
                return request.Result;
            }
            finally
            {
                api.Close();
                listener.Stop();
            }
        }

        private static string ReadAll(NetworkStream stream)
        {
            var buffer = new byte[65536];
            var count = 0;
            while (true)
            {
                var text = Encoding.UTF8.GetString(buffer, 0, count);
                var head = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (head >= 0 && count >= head + 4 + LengthIn(text.Substring(0, head)))
                {
                    return text;
                }

                var more = stream.Read(buffer, count, buffer.Length - count);
                if (more == 0)
                {
                    return text;
                }

                count += more;
            }
        }

        private static int LengthIn(string head)
        {
            foreach (var line in head.Split(new[] { "\r\n" }, StringSplitOptions.None))
            {
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                {
                    return int.Parse(line.Substring("Content-Length:".Length));
                }
            }

            return 0;
        }

        private static RunAnswer<T> Call<T>(string status, string answer, Action<IRunApi, Action<RunAnswer<T>>> ask, out string request)
            where T : class
        {
            var answers = new List<RunAnswer<T>>();
            request = Call(status, answer, api => ask(api, answers.Add), () => answers.Count > 0);
            Assert.That(answers, Has.Count.EqualTo(1));
            return answers[0];
        }

        [Test]
        public void APublish_GoesToThisRun_InTheNameOfTheAdmin()
        {
            var content = new PublishContentRequest { schemaVersion = 1, contentHash = "0123abcd", baseVersionId = 4 };
            var given = JsonUtility.ToJson(new PublishContentResponse { version = new ContentVersionDto { id = 5, contentHash = "0123abcd" } });
            var answer = Call<PublishContentResponse>("201 Created", given, (api, take) => api.PublishWeapons(Admin, content, take), out var request);

            Assert.That((answer.Status, answer.Ok, answer.Value.version.id), Is.EqualTo((201, true, 5L)));
            Assert.That(request, Does.StartWith($"POST {ApiRoutes.WithId(ApiRoutes.GameServerContentWeapons, Run)} "));
            Assert.That(request, Does.Contain("Bearer " + Token));
            var body = JsonUtility.FromJson<RunPublishRequest>(request.Substring(request.IndexOf('{')));
            Assert.That((body.actorAccountId, body.content.contentHash, body.content.baseVersionId), Is.EqualTo((Admin.ToString(), "0123abcd", 4L)));
        }

        [Test]
        public void ARefusal_BringsItsCodeAndItsWords()
        {
            var said = JsonUtility.ToJson(new ApiErrorResponse { code = ApiErrorCodes.ContentOutdated, error = "Made from version 4, but the latest version is 6." });
            var answer = Call<PublishContentResponse>("409 Conflict", said, (api, take) => api.PublishWeapons(Admin, new PublishContentRequest(), take), out _);

            Assert.That((answer.Status, answer.Ok, answer.IsTooOld), Is.EqualTo((409, false, false)));
            Assert.That((answer.Code, answer.Text), Is.EqualTo((ApiErrorCodes.ContentOutdated, "Made from version 4, but the latest version is 6.")));
        }

        [Test]
        public void TheBans_AreAskedForWithTheAdminInTheBody()
        {
            var given = JsonUtility.ToJson(new BanListResponse
            {
                bans = new[] { new BanDto { accountId = Run, characterNames = new[] { "Asa", "Bo" }, action = ModerationActions.Ban, reason = "test" } }, more = true,
            });
            var answer = Call<BanListResponse>("200 OK", given, (api, take) => api.GetBans(Admin, take), out var request);

            Assert.That(answer.Value.bans[0].characterNames, Is.EqualTo(new[] { "Asa", "Bo" }));
            Assert.That(answer.Value.more);
            var line = request.Substring(0, request.IndexOf('\r'));
            Assert.That(line, Does.StartWith($"POST {ApiRoutes.WithId(ApiRoutes.GameServerBans, Run)} ").And.Not.Contain(Admin.ToString()), "addresses are logged");
            Assert.That(request, Does.Contain(Admin.ToString()));
        }

        /// <summary>Everybody may read them, so the token stays at home.</summary>
        [Test]
        public void TheVersions_AreAskedForWithoutTheToken()
        {
            var list = JsonUtility.ToJson(new ContentVersionListResponse { versions = new[] { new ContentVersionDto { id = 9 }, new ContentVersionDto { id = 3 } } });
            var versions = Call<ContentVersionListResponse>("200 OK", list, (api, take) => api.GetVersions(take), out var request);
            Assert.That(versions.Value.LatestId(), Is.EqualTo(9));
            Assert.That(request, Does.StartWith($"GET {ApiRoutes.ContentVersions} "));
            Assert.That(request, Does.Not.Contain(Token));

            var snapshot = JsonUtility.ToJson(new ContentSnapshotResponse { version = new ContentVersionDto { id = 3 }, schemaVersion = 1 });
            var one = Call<ContentSnapshotResponse>("200 OK", snapshot, (api, take) => api.GetVersion(3, take), out request);
            Assert.That(one.Value.version.id, Is.EqualTo(3));
            Assert.That(request, Does.StartWith($"GET {ApiRoutes.ContentVersionWeaponsFor(3)} "));
            Assert.That(request, Does.Not.Contain(Token));
        }

        [Test]
        public void NothingPublished_IsVersionZero()
        {
            Assert.That(new ContentVersionListResponse().LatestId(), Is.Zero);
            Assert.That(JsonUtility.FromJson<ContentVersionListResponse>("{\"versions\":[]}").LatestId(), Is.Zero);
        }

        [Test]
        public void OnlyA404ThatSaysNothing_IsAnApiThatIsTooOld()
        {
            Assert.That(HttpRunApi.Read<BanListResponse>(404, string.Empty).IsTooOld);
            Assert.That(HttpRunApi.Read<BanListResponse>(404, "{\"code\":\"run_ended\",\"error\":\"There is no such run.\"}").IsTooOld, Is.False);
            var noVersion = HttpRunApi.Read<ContentSnapshotResponse>(404, "{\"error\":\"There is no version 12.\",\"problems\":[],\"latestVersionId\":0}");
            Assert.That((noVersion.IsTooOld, noVersion.Code, noVersion.Text), Is.EqualTo((false, "", "There is no version 12.")), "a content route has no codes");
            Assert.That(HttpRunApi.Read<BanListResponse>(403, string.Empty).IsTooOld, Is.False);
            Assert.That(HttpRunApi.Read<BanListResponse>(0, string.Empty).IsTooOld, Is.False);
            Assert.That(HttpRunApi.Read<BanListResponse>(502, "<html>").Text, Is.Empty);
        }

        [Test]
        public void BeforeTheRunHasStarted_ThereIsNoAnswerYet()
        {
            var api = new HttpRunApi(new SaveOptions { ApiUrl = "http://localhost:1", Token = Token }, () => null);
            var answers = new List<RunAnswer<BanListResponse>>();
            api.GetBans(Admin, answers.Add);
            Assert.That(answers, Is.Empty, "never from inside the call");
            api.Tick();
            Assert.That((answers.Count, answers[0].Status, answers[0].Ok), Is.EqualTo((1, 0, false)));
            api.Close();
        }

        /// <summary>One that has only the two old calls, like the fakes of other tests.</summary>
        private sealed class Plain : IRunApi
        {
            public readonly List<string> Asked = new List<string>();

            public void Get<T>(string route, Action<int, T, string> answer)
                where T : class
            {
                Asked.Add("GET " + route);
                answer(404, null, string.Empty);
            }

            public void Post<T>(string route, object body, Action<int, T, string> answer)
                where T : class
            {
                Asked.Add("POST " + route);
                answer(403, null, ApiErrorCodes.NotAllowed);
            }
        }

        [Test]
        public void AnApiWithoutWords_StillTellsStatusAndCode()
        {
            var api = new Plain();
            var (tooOld, code) = (false, string.Empty);
            api.GetVersions(answer => tooOld = answer.IsTooOld);
            api.GetBans(Admin, answer => code = answer.Code);
            Assert.That(tooOld);
            Assert.That(code, Is.EqualTo(ApiErrorCodes.NotAllowed));
            Assert.That(api.Asked, Is.EqualTo(new[] { "GET " + ApiRoutes.ContentVersions, "POST " + ApiRoutes.GameServerBans }));
        }
    }
}
