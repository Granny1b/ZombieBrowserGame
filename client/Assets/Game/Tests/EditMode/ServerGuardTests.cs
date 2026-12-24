using System;
using System.Collections.Generic;
using Game.Net;
using NUnit.Framework;

namespace Game.Tests.EditMode
{
    /// <summary>How the server protects itself (ADR 036): floods, connections per address, places, and the options.</summary>
    public sealed class ServerGuardTests
    {
        private const int Client = 7;

        // Measured (ADR 036): the most an honest client sent per second over three seconds in a row was 43 messages and 2.9 KB;
        // here a good deal more. Its worst single second, at 5 % loss, was 130 messages and 9 KB.
        private const int HonestMessages = 60;
        private const int HonestBytes = 5000;

        private FloodRule _rule;
        private TrafficTotals _totals;

        [SetUp]
        public void SetUp()
        {
            _rule = new FloodRule(GuardOptions.Default);
            _totals = default;
        }

        private bool Second(int messages, int bytes, float seconds = 1f, int client = Client)
        {
            _totals.PacketsIn += messages;
            _totals.BytesIn += bytes;
            return _rule.IsFlood(client, _totals, seconds, out _, out _);
        }

        [Test]
        public void ASteadyPlayer_StaysForever()
        {
            for (var s = 0; s < 3600; s++)
            {
                Assert.That(Second(HonestMessages, HonestBytes), Is.False, $"second {s}");
            }
        }

        // A lost connection, a frozen window or a hidden tab: everything of the silent time comes at once.
        [TestCase(2)]
        [TestCase(20)]
        [TestCase(59)]
        public void ABurstAfterSilence_IsNoFlood(int silent)
        {
            for (var round = 0; round < 20; round++)
            {
                for (var s = 0; s < silent; s++)
                {
                    Assert.That(Second(0, 0), Is.False);
                }

                Assert.That(Second(HonestMessages * (silent + 1), HonestBytes * (silent + 1)), Is.False, "the burst");
                Assert.That(Second(HonestMessages, HonestBytes), Is.False, "after it");
            }
        }

        [Test]
        public void ABurstThatIsSplitOverTwoChecks_IsNoFlood()
        {
            Assert.That(Second(1000, 80000), Is.False);
            Assert.That(Second(1000, 80000), Is.False);
            Assert.That(Second(HonestMessages, HonestBytes), Is.False);
            Assert.That(Second(1000, 80000), Is.False, "counted from the start again");
        }

        [TestCase(301, 0)]
        [TestCase(0, 65537)]
        public void AFlood_GoesInTheThirdSecond_AndIsToldOnce(int messages, int bytes)
        {
            Assert.That(Second(messages, bytes), Is.False);
            Assert.That(Second(messages, bytes), Is.False);
            Assert.That(Second(messages, bytes), Is.True);
            Assert.That(Second(messages, bytes), Is.False, "it is on its way out already");
        }

        [Test]
        public void ExactlyTheLimit_IsAllowed()
        {
            for (var s = 0; s < 10; s++)
            {
                Assert.That(Second(300, 65536), Is.False);
            }
        }

        [Test]
        public void AServerThatStoodStill_CountsOneSecondWithTheAverage()
        {
            // 7 s of an honest player, read in one go; then the same three times, too fast on average: three bad checks.
            Assert.That(Second(HonestMessages * 7, HonestBytes * 7, 7f), Is.False);
            Assert.That(Second(2170, 0, 7f), Is.False);
            Assert.That(Second(2170, 0, 7f), Is.False);
            Assert.That(Second(2170, 0, 7f), Is.True);
        }

        // Two bad seconds and a good one, again and again: never three in a row.
        [TestCase(1000, 0)]
        [TestCase(0, 200000)]
        public void AFloodWithPauses_GoesToo(int messages, int bytes)
        {
            var cutAfter = 0;
            for (var s = 1; s <= 20 && cutAfter == 0; s++)
            {
                cutAfter = Second(s % 3 == 0 ? 0 : messages, s % 3 == 0 ? 0 : bytes) ? s : 0;
            }

            Assert.That(cutAfter, Is.InRange(4, 12));
        }

        [Test]
        public void AFlood_IsForgotten_AfterTwentyGoodSeconds()
        {
            for (var round = 0; round < 5; round++)
            {
                Assert.That(Second(5900, 0), Is.False);
                for (var s = 0; s < 20; s++)
                {
                    Assert.That(Second(0, 0), Is.False);
                }
            }
        }

        [Test]
        public void ANumberThatIsUsedAgain_InheritsNothing()
        {
            Second(1000, 0);
            Second(1000, 0);
            _rule.Forget(Client);
            _totals = default;
            Assert.That(Second(1000, 0), Is.False);
        }

        [Test]
        public void OneFlooder_TakesNobodyWithIt()
        {
            var other = default(TrafficTotals);
            var gone = 0;
            for (var s = 0; s < 10; s++)
            {
                gone += Second(5000, 100000) ? 1 : 0;
                other.PacketsIn += HonestMessages;
                other.BytesIn += HonestBytes;
                Assert.That(_rule.IsFlood(8, other, 1f, out _, out _), Is.False);
            }

            Assert.That(gone, Is.EqualTo(1));
        }

        [Test]
        public void ALimitOfZero_IsOff()
        {
            _rule = new FloodRule(new GuardOptions { FloodSeconds = 3 });
            Assert.That(_rule.IsOn, Is.False);
            for (var s = 0; s < 10; s++)
            {
                Assert.That(Second(100000, 100000000), Is.False);
            }
        }

        // ------------------------------------------------------------------ connections of one address

        [Test]
        public void TheEleventhConnection_FromOneAddress_IsOneTooMany()
        {
            var limit = new AddressLimit(10);
            for (var i = 0; i < 10; i++)
            {
                Assert.That(limit.Add(i, "203.0.113.5"), Is.True);
            }

            Assert.That(limit.Add(10, "203.0.113.5"), Is.False);
            Assert.That(limit.Add(11, "::ffff:203.0.113.5"), Is.False, "the same address, written as IPv6");
            Assert.That(limit.Add(12, "203.0.113.6"), Is.True);
            limit.Remove(10);
            limit.Remove(11);
            Assert.That(limit.Add(13, "203.0.113.5"), Is.False, "ten are still there");
            limit.Remove(13);
            limit.Remove(0);
            limit.Remove(0); // told twice
            Assert.That(limit.Add(14, "203.0.113.5"), Is.True);
        }

        [Test]
        public void AnIpv6Home_IsOneAddress()
        {
            Assert.That(AddressLimit.KeyOf("2001:db8:1:2::1"), Is.EqualTo(AddressLimit.KeyOf("2001:db8:1:2:ffff::9")));
            Assert.That(AddressLimit.KeyOf("2001:db8:1:2::1"), Is.Not.EqualTo(AddressLimit.KeyOf("2001:db8:1:3::1")));
        }

        [TestCase("127.0.0.1")]
        [TestCase("::1")]
        [TestCase("10.0.0.4")]
        [TestCase("172.18.0.5")]
        [TestCase("192.168.1.20")]
        [TestCase("::ffff:172.18.0.5")]
        [TestCase("fd00::1")]
        [TestCase("fe80::1")]
        [TestCase("localhost")]
        [TestCase("")]
        [TestCase(null)]
        public void OurOwnProxyAndUnknownAddresses_HaveNoLimit(string address)
        {
            var limit = new AddressLimit(1);
            for (var i = 0; i < 50; i++)
            {
                Assert.That(limit.Add(i, address), Is.True);
            }
        }

        [TestCase("172.15.0.1")]
        [TestCase("172.32.0.1")]
        [TestCase("192.169.0.1")]
        [TestCase("11.0.0.1")]
        public void NeighboursOfPrivateNetworks_ArePublic(string address) =>
            Assert.That(AddressLimit.KeyOf(address), Is.EqualTo(address));

        // ------------------------------------------------------------------ places

        private static PlayerIdentity Person(PlayerRole role = PlayerRole.Player) =>
            new PlayerIdentity(Guid.NewGuid(), Guid.NewGuid(), "Asa", new PlayerStanding { Role = role });

        [Test]
        public void AFullServer_LetsInAdminsAndWhoeverStillHasABody()
        {
            var players = new PlayerDirectory();
            var first = Person();
            players.Join(1, first);
            Assert.That(PlayerCap.Ask(players, Person(), 2), Is.EqualTo(JoinRefusal.None));
            players.Join(2, Person());

            Assert.That(PlayerCap.Ask(players, Person(), 2), Is.EqualTo(JoinRefusal.ServerFull));
            Assert.That(PlayerCap.Ask(players, Person(PlayerRole.Admin), 2), Is.EqualTo(JoinRefusal.None));
            Assert.That(PlayerCap.Ask(players, first, 2), Is.EqualTo(JoinRefusal.None), "from another window");
            Assert.That(PlayerCap.Ask(players, Person(), 0), Is.EqualTo(JoinRefusal.None), "no limit");
        }

        [Test]
        public void ABodyWithoutItsPlayer_KeepsThePlace_UntilItIsGone()
        {
            var players = new PlayerDirectory();
            var asa = Person();
            players.Join(1, asa);
            players.SetBody(100, 1);
            players.ClientLeft(1);
            Assert.That(players.All.Count, Is.EqualTo(1), "the body stands");
            Assert.That(PlayerCap.Ask(players, Person(), 1), Is.EqualTo(JoinRefusal.ServerFull));
            Assert.That(PlayerCap.Ask(players, asa, 1), Is.EqualTo(JoinRefusal.None));
            players.BodyGone(100);
            Assert.That(PlayerCap.Ask(players, Person(), 1), Is.EqualTo(JoinRefusal.None));
        }

        // ------------------------------------------------------------------ options

        [Test]
        public void WithoutOptions_TheLimitsAreOn()
        {
            var o = GuardOptions.Parse(Array.Empty<string>());
            Assert.That((o.MaxPlayers, o.MessagesPerSecond, o.KilobytesPerSecond, o.FloodSeconds, o.PerAddress), Is.EqualTo((24, 300, 64, 3, 10)));
        }

        [Test]
        public void Options_CanChangeEveryLimit_AndTheLastOneWins()
        {
            var o = GuardOptions.Parse(new[]
            {
                "-batchmode", "-maxPlayers", "5", "-guardMessages", "0", "-GUARDKILOBYTES", "128", "-guardSeconds", "5", "-guardPerAddress", "0",
                "-maxPlayers", "6",
            }, name => name == GuardOptions.MaxPlayersVariable ? "9" : null);
            Assert.That((o.MaxPlayers, o.MessagesPerSecond, o.KilobytesPerSecond, o.FloodSeconds, o.PerAddress), Is.EqualTo((6, 0, 128, 5, 0)));
            Assert.That(GuardOptions.Parse(Array.Empty<string>(), _ => "9").MaxPlayers, Is.EqualTo(9));
            Assert.That(GuardOptions.Parse(Array.Empty<string>(), _ => "").MaxPlayers, Is.EqualTo(24));
        }

        [TestCase("-guardMessages", "off")]
        [TestCase("-guardMessages", "-1")]
        [TestCase("-guardSeconds", "0")]
        [TestCase("-maxPlayers", "2000")]
        public void ATypingError_SwitchesNothingOff(string option, string value)
        {
            var warnings = new List<string>();
            Assert.That(GuardOptions.Parse(new[] { option, value }, null, warnings), Is.EqualTo(GuardOptions.Default));
            Assert.That(warnings, Has.Count.EqualTo(1));
        }
    }
}
