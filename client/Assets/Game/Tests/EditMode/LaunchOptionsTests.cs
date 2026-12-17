using System.Collections.Generic;
using Game.Net;
using NUnit.Framework;

namespace Game.Tests.EditMode
{
    /// <summary>Start-up mode selection and endpoint derivation (command line, environment, WebGL page URL).</summary>
    public sealed class LaunchOptionsTests
    {
        private static LaunchOptions Parse(string args, bool dedicated = false, Dictionary<string, string> env = null) =>
            LaunchOptions.Parse(args.Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries),
                name => env != null && env.TryGetValue(name, out var v) ? v : null, dedicated);

        [Test]
        public void DedicatedBuild_WithoutArguments_IsServerWithDefaults()
        {
            var o = Parse("GameServer.x86_64 -batchmode -nographics -logFile -", dedicated: true);
            Assert.That(o.Mode, Is.EqualTo(LaunchMode.Server));
            Assert.That(o.Server.Port, Is.EqualTo(7770));
            Assert.That(o.Server.UdpPort, Is.EqualTo(7771));
            Assert.That(o.Server.ServerId, Is.EqualTo(1));
            Assert.That(o.Warnings, Is.Empty);
        }

        [Test]
        public void Client_WithoutArguments_IsInteractive() =>
            Assert.That(Parse("ZombieGrandZ.exe").Mode, Is.EqualTo(LaunchMode.Interactive));

        [Test]
        public void ServerArguments_AreRead()
        {
            var o = Parse("x -server -port 7780 -udpPort 7781 -serverId 2 -dummies 50 -statsInterval 2.5");
            Assert.That(o.Mode, Is.EqualTo(LaunchMode.Server));
            Assert.That(o.Server.Port, Is.EqualTo(7780));
            Assert.That(o.Server.UdpPort, Is.EqualTo(7781));
            Assert.That(o.Server.ServerId, Is.EqualTo(2));
            Assert.That(o.Server.Dummies, Is.EqualTo(50));
            Assert.That(o.Server.StatsIntervalSeconds, Is.EqualTo(2.5f));
        }

        [Test]
        public void Environment_IsFallback_ArgumentsWin()
        {
            var env = new Dictionary<string, string> { ["GAMESERVER_PORT"] = "7790", ["GAMESERVER_ID"] = "3", ["GAMESERVER_DUMMIES"] = "9" };
            var o = Parse("x -dummies 4", dedicated: true, env: env);
            Assert.That(o.Server.Port, Is.EqualTo(7790));
            Assert.That(o.Server.ServerId, Is.EqualTo(3));
            Assert.That(o.Server.Dummies, Is.EqualTo(4));
        }

        [Test]
        public void RepeatedFlag_LastOneWins()
        {
            // infra/gameserver/entrypoint.sh and run-bots.sh append GAMESERVER_ARGS / BOT_ARGS after their defaults.
            var server = Parse("x -server -port 7770 -serverId 1 -dummies 0 -statsInterval 5 -statsInterval 1 -dummies 200",
                dedicated: true);
            Assert.That(server.Server.StatsIntervalSeconds, Is.EqualTo(1f));
            Assert.That(server.Server.Dummies, Is.EqualTo(200));
            Assert.That(server.Server.Port, Is.EqualTo(7770));

            var bot = Parse("x -bot -connect ws://gameserver-1:7770 -connect wss://example.test/play/1", dedicated: true);
            Assert.That(bot.ConnectUrl, Is.EqualTo("wss://example.test/play/1"));
        }

        [Test]
        public void EverybodyAdminOrTogether_IsForServersThatSaveNothing()
        {
            var plain = Parse("x", dedicated: true);
            Assert.That(plain.DevAdmin || plain.DevParty, Is.False);
            Assert.That(plain.Describe(), Does.Not.Contain("dev"));

            var tests = Parse("x -devAdmin -devParty", dedicated: true);
            Assert.That(tests.DevAdmin && tests.DevParty);
            Assert.That(tests.Warnings, Is.Empty);
            Assert.That(tests.Describe(), Does.Contain(" devAdmin").And.Contain(" devParty"));

            var saving = new Dictionary<string, string> { ["GAMESERVER_API_URL"] = "http://api:8080" };
            var live = Parse("x -devAdmin -devParty", dedicated: true, env: saving);
            Assert.That(live.DevAdmin || live.DevParty, Is.False);
            Assert.That(live.Warnings, Has.Count.EqualTo(1));
            Assert.That(live.Describe(), Does.Not.Contain("dev"));
            Assert.That(Parse("x", dedicated: true, env: saving).Warnings, Is.Empty);
        }

        [Test]
        public void Bot_InDedicatedBuild_IsBotNotServer()
        {
            var o = Parse("GameServer.x86_64 -batchmode -nographics -logFile - -bot -connect ws://gameserver-1:7770 -strafe", dedicated: true);
            Assert.That(o.Mode, Is.EqualTo(LaunchMode.Bot));
            Assert.That(o.ConnectUrl, Is.EqualTo("ws://gameserver-1:7770"));
            Assert.That(o.Strafe, Is.True);
            Assert.That(o.IsClientMode, Is.True);
        }

        [Test]
        public void Bot_WithoutConnect_UsesLocalhost() =>
            Assert.That(Parse("x -bot", dedicated: true).ConnectUrl, Is.EqualTo(LaunchOptions.DefaultBotConnectUrl));

        [Test]
        public void Connect_MakesAClient() =>
            Assert.That(Parse("x -connect wss://example.test/play/1").Mode, Is.EqualTo(LaunchMode.Client));

        [Test]
        public void BadNumbers_KeepDefaults_AndWarn()
        {
            var o = Parse("x -server -port 99999 -dummies -3 -statsInterval abc");
            Assert.That(o.Server.Port, Is.EqualTo(7770));
            Assert.That(o.Server.Dummies, Is.EqualTo(0));
            Assert.That(o.Server.StatsIntervalSeconds, Is.EqualTo(5f));
            Assert.That(o.Warnings, Has.Count.EqualTo(3));
        }

        [Test]
        public void InputFallback_DefaultsToHold_StandSelectsThePhase1Behaviour_RepeatRepeats()
        {
            var defaults = Parse("x -server", dedicated: true);
            Assert.That(defaults.InputFallback, Is.EqualTo(LostInputFallback.Hold), "owner decision W27");
            Assert.That(defaults.Describe(), Does.Contain("inputFallback=hold"));
            var repeat = Parse("x -server -inputFallback Repeat", dedicated: true);
            Assert.That(repeat.InputFallback, Is.EqualTo(LostInputFallback.Repeat));
            Assert.That(repeat.Describe(), Does.Contain("inputFallback=repeat"));
            var stand = Parse("x -server -inputFallback stand", dedicated: true);
            Assert.That(stand.InputFallback, Is.EqualTo(LostInputFallback.Stand));
            Assert.That(stand.Describe(), Does.Contain("inputFallback=stand"));
            var hold = Parse("x -server -inputFallback Hold", dedicated: true);
            Assert.That(hold.InputFallback, Is.EqualTo(LostInputFallback.Hold));
            Assert.That(hold.Describe(), Does.Contain("inputFallback=hold"));
            Assert.That(hold.Warnings, Is.Empty);
            Assert.That(Parse("x -server -inputFallback STAND -inputFallback repeat").InputFallback,
                Is.EqualTo(LostInputFallback.Repeat), "the last one wins");

            var bad = Parse("x -server -inputFallback jump");
            Assert.That(bad.InputFallback, Is.EqualTo(LostInputFallback.Hold));
            Assert.That(bad.Warnings, Has.Count.EqualTo(1));
        }

        [Test]
        public void InputCatchUp_DefaultsToAuto_OnWithHold_OffWithRepeat_AndParsesADepthTheSlackAndTheWindow()
        {
            // ADR 005 W22: auto by default, which follows the D8 fallback: on with the default hold (depth 6, W27), off with
            // repeat (measured worse than no catch-up); the step budget is always on.
            var defaults = Parse("x -server", dedicated: true);
            Assert.That(defaults.InputFallback, Is.EqualTo(LostInputFallback.Hold));
            Assert.That(defaults.InputCatchUp.Auto, Is.True);
            Assert.That(defaults.InputCatchUp.Enabled, Is.True);
            Assert.That(defaults.InputCatchUp.AboveDepth, Is.EqualTo(6));
            Assert.That(defaults.InputCatchUp.Slack, Is.EqualTo(4));
            Assert.That(defaults.InputCatchUp.WindowSeconds, Is.EqualTo(2f));
            Assert.That(defaults.InputCatchUp.WindowTicks(30), Is.EqualTo(60));
            Assert.That(defaults.ReplicateCap, Is.EqualTo(0));
            Assert.That(defaults.Describe(), Does.Contain("inputFallback=hold"));
            Assert.That(defaults.Describe(), Does.Contain("inputCatchUp=6(auto) slack=4 window=2s"));
            Assert.That(defaults.Describe(), Does.Not.Contain("replicateCap"));
            Assert.That(InputCatchUpSettings.Default.ForFallback(LaunchOptions.DefaultInputFallback).Enabled, Is.True,
                "the code default (no launch options, e.g. an editor host) matches");

            var repeat = Parse("x -server -inputFallback repeat");
            Assert.That(repeat.InputCatchUp.Enabled, Is.False);
            Assert.That(repeat.Describe(), Does.Contain("inputCatchUp=off(auto) slack=4 window=2s"));
            Assert.That(Parse("x -server -inputFallback stand").InputCatchUp.Enabled, Is.False);
            Assert.That(Parse("x -server -inputFallback hold -inputCatchUp auto").InputCatchUp.Enabled, Is.True);

            var off = Parse("x -server -inputCatchUp OFF -inputFallback hold");
            Assert.That(off.InputCatchUp.Enabled, Is.False, "given explicitly, it wins over auto");
            Assert.That(off.Describe(), Does.Contain("inputCatchUp=off slack=4"));
            var on = Parse("x -server -inputFallback repeat -inputCatchUp on");
            Assert.That(on.InputCatchUp.Enabled, Is.True, "on with repeat, for measurements");
            Assert.That(on.Describe(), Does.Contain("inputCatchUp=6 slack=4"));
            var depth = Parse("x -server -inputCatchUp 5 -inputSlack 0 -inputWindowSeconds 1.5 -replicateCap 30");
            Assert.That(depth.InputCatchUp.Enabled, Is.True);
            Assert.That(depth.InputCatchUp.AboveDepth, Is.EqualTo(5));
            Assert.That(depth.InputCatchUp.Slack, Is.EqualTo(0));
            Assert.That(depth.InputCatchUp.WindowSeconds, Is.EqualTo(1.5f));
            Assert.That(depth.InputCatchUp.WindowTicks(30), Is.EqualTo(45));
            Assert.That(depth.ReplicateCap, Is.EqualTo(30));
            Assert.That(depth.Describe(), Does.Contain("inputCatchUp=5 slack=0 window=1.5s replicateCap=30"));
            Assert.That(depth.Warnings, Is.Empty);
            Assert.That(Parse("x -server -inputCatchUp off -inputCatchUp on").InputCatchUp.Enabled, Is.True, "the last one wins");

            var bad = Parse("x -server -inputCatchUp 0 -inputSlack 17 -inputWindowSeconds 0.5 -replicateCap 1");
            Assert.That(bad.InputCatchUp.Auto, Is.True);
            Assert.That(bad.InputCatchUp.Enabled, Is.True, "auto with the default hold");
            Assert.That(bad.InputCatchUp.AboveDepth, Is.EqualTo(6));
            Assert.That(bad.InputCatchUp.Slack, Is.EqualTo(4));
            Assert.That(bad.InputCatchUp.WindowSeconds, Is.EqualTo(2f), "under the 1 s minimum");
            Assert.That(bad.ReplicateCap, Is.EqualTo(0));
            Assert.That(bad.Warnings, Has.Count.EqualTo(4));
            Assert.That(Parse("x -server -inputWindowSeconds 11").Warnings, Has.Count.EqualTo(1));
        }

        [Test]
        public void FireLog_DefaultsToOff_AndParsesRejectedAllAndASampleInterval()
        {
            var defaults = Parse("x -server", dedicated: true);
            Assert.That(defaults.FireLog.Mode, Is.EqualTo(FireLogMode.Off));
            Assert.That(defaults.Describe(), Does.Contain("fireLog=off"));
            Assert.That(Parse("x -server -fireLog rejected").FireLog.Mode, Is.EqualTo(FireLogMode.Rejected));
            Assert.That(Parse("x -server -fireLog ALL").FireLog.Mode, Is.EqualTo(FireLogMode.All));
            var sampled = Parse("x -server -fireLog 20");
            Assert.That(sampled.FireLog.Mode, Is.EqualTo(FireLogMode.Sampled));
            Assert.That(sampled.FireLog.SampleEvery, Is.EqualTo(20));
            Assert.That(sampled.Describe(), Does.Contain("fireLog=20"));
            var bad = Parse("x -server -fireLog 0");
            Assert.That(bad.FireLog.Mode, Is.EqualTo(FireLogMode.Off));
            Assert.That(bad.Warnings, Has.Count.EqualTo(1));

            var policy = sampled.FireLog;
            Assert.That(policy.ShouldLog(false, 0), Is.True);
            Assert.That(policy.ShouldLog(false, 7), Is.False);
            Assert.That(policy.ShouldLog(true, 7), Is.True, "every rejection");
            Assert.That(FireLogPolicy.Off.ShouldLog(true, 0), Is.False);
        }

        [Test]
        public void FireClaims_DefaultByBuildAndMode_AndTheFlagOverrides()
        {
            Assert.That(Parse("x -connect ws://a:1").SendsFireClaims(isDebugBuild: false), Is.False, "release client");
            Assert.That(Parse("x -connect ws://a:1").SendsFireClaims(isDebugBuild: true), Is.True, "editor, development build");
            Assert.That(Parse("x -bot").SendsFireClaims(isDebugBuild: false), Is.True, "bots measure client vs server");
            Assert.That(Parse("x -bot -fireClaim off").SendsFireClaims(isDebugBuild: true), Is.False);
            Assert.That(Parse("x -connect ws://a:1 -fireClaim on").SendsFireClaims(isDebugBuild: false), Is.True);
            Assert.That(Parse("x -fireClaim maybe").Warnings, Has.Count.EqualTo(1));
        }

        [TestCase("https://203-0-113-10.sslip.io/", "wss://203-0-113-10.sslip.io:443/play/1")]
        [TestCase("https://example.test:8443/index.html?x=1", "wss://example.test:8443/play/1")]
        [TestCase("http://localhost:8000/", "ws://localhost:8000/play/1")]
        [TestCase("http://localhost/", "ws://localhost:80/play/1")]
        public void PageUrl_MapsToPlayEndpoint(string page, string expected)
        {
            Assert.That(NetEndpoint.TryFromPageUrl(page, 1, out var endpoint), Is.True);
            Assert.That(endpoint.Url, Is.EqualTo(expected));
            Assert.That(endpoint.Transport, Is.EqualTo(NetTransportKind.WebSocket));
        }

        [TestCase("")]
        [TestCase("file:///C:/build/index.html")]
        public void PageUrl_WithoutServer_IsRejected(string page) =>
            Assert.That(NetEndpoint.TryFromPageUrl(page, 1, out _), Is.False);

        [TestCase("ws://gameserver-1:7770", "ws://gameserver-1:7770/")]
        [TestCase("localhost", "ws://localhost:7770/")]
        [TestCase("127.0.0.1:7775", "ws://127.0.0.1:7775/")]
        [TestCase("wss://example.test/play/2", "wss://example.test:443/play/2")]
        [TestCase("ws://localhost:8000/play/1?t=abc", "ws://localhost:8000/play/1?t=abc")]
        [TestCase("http://localhost:8000/play/1", "ws://localhost:8000/play/1")]
        [TestCase("udp://10.0.0.5", "udp://10.0.0.5:7771")]
        [TestCase("udp://10.0.0.5:9000", "udp://10.0.0.5:9000")]
        public void ConnectAddress_IsParsed(string address, string expected)
        {
            Assert.That(NetEndpoint.TryParse(address, out var endpoint, out var error), Is.True, error);
            Assert.That(endpoint.Url, Is.EqualTo(expected));
        }

        [TestCase("")]
        [TestCase("ftp://example.test")]
        [TestCase("ws://")]
        public void BadConnectAddress_IsRejected(string address)
        {
            Assert.That(NetEndpoint.TryParse(address, out _, out var error), Is.False);
            Assert.That(error, Is.Not.Empty);
        }
    }
}
