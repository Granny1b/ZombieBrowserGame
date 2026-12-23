using System;
using System.Collections.Generic;
using Game.Contracts.Api;
using Game.Contracts.GameServer;
using Game.Net;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Game.Tests.EditMode
{
    /// <summary>What a server tells the API about itself (ADR 036).</summary>
    public sealed class ServerStatusTests
    {
        private sealed class Api : IRunApi
        {
            public readonly List<ServerStatusRequest> Sent = new List<ServerStatusRequest>();
            public Action<int> Answer;

            public void Get<T>(string route, Action<int, T, string> answer)
                where T : class => Assert.Fail("only sends");

            public void Post<T>(string route, object body, Action<int, T, string> answer)
                where T : class
            {
                Assert.That(route, Is.EqualTo(ApiRoutes.GameServerStatus));
                Sent.Add((ServerStatusRequest)body);
                Answer = status => answer(status, null, string.Empty);
            }
        }

        private readonly Func<ServerStatus.Counts> _count =
            () => new ServerStatus.Counts { Players = 7, Places = 24, Zombies = 150, SavesWaiting = 3 };

        private Api _api;
        private ServerStatus _status;

        [SetUp]
        public void SetUp()
        {
            _api = new Api();
            _status = new ServerStatus();
            _status.Restart(100f, default);
        }

        [Test]
        public void EveryFifteenSeconds_ItSendsWhatItMeasuredSince()
        {
            var totals = new TrafficTotals();
            for (var i = 0; i < 450; i++)
            {
                _status.Window.Ticks++;
                _status.Window.TickMs.Add(i == 0 ? 50f : 4f);
                totals.AddIn(1024);
            }

            _status.Tick(114.9f, totals, _api, _count);
            Assert.That(_api.Sent, Is.Empty);
            _status.Tick(115f, totals, _api, _count);
            var sent = _api.Sent[0];
            Assert.That((sent.players, sent.places, sent.zombies, sent.journalWaiting), Is.EqualTo((7, 24, 150, 3)));
            Assert.That(sent.ticksPerSecond, Is.EqualTo(30f).Within(0.01f));
            Assert.That((sent.tickP50Ms, sent.tickMaxMs), Is.EqualTo((4f, 50f)));
            Assert.That(sent.kilobytesInPerSecond, Is.EqualTo(30f).Within(0.01f));
            Assert.That(sent.memoryMb, Is.GreaterThan(0));

            _api.Answer(204);
            _status.Tick(130f, totals, _api, _count);
            Assert.That(_api.Sent[1].ticksPerSecond, Is.Zero, "the second status starts at the first");
            Assert.That(_api.Sent[1].kilobytesInPerSecond, Is.Zero);
        }

        [Test]
        public void OneAtATime_AndAnswersOfAnEarlierStartDoNotCount()
        {
            _status.Tick(115f, default, _api, _count);
            _status.Tick(130f, default, _api, _count);
            Assert.That(_api.Sent, Has.Count.EqualTo(1), "the first is still under way");
            var early = _api.Answer;

            _status.Restart(131f, default);
            _status.Tick(146f, default, _api, _count);
            Assert.That(_api.Sent, Has.Count.EqualTo(2));
            early(204);
            _status.Tick(161f, default, _api, _count);
            Assert.That(_api.Sent, Has.Count.EqualTo(2));
        }

        [Test]
        public void AnOlderApi_IsMentionedOnce_AndAskedAgain()
        {
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("404"));
            for (var i = 1; i <= 3; i++)
            {
                _status.Tick(100f + 15f * i, default, _api, _count);
                Assert.That(_api.Sent, Has.Count.EqualTo(i));
                _api.Answer(i == 1 ? 0 : 404); // 0 = no answer: the API starts again
            }

            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void WithoutAnApi_NothingPilesUp()
        {
            _status.Window.TickMs.Add(1f);
            _status.Tick(115f, default, null, () => throw new InvalidOperationException("not asked"));
            Assert.That(_status.Window.TickMs.Count, Is.Zero);
        }
    }
}
