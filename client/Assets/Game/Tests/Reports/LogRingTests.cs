using System;
using System.Linq;
using Game.Contracts.Reports;
using Game.Core;
using Game.Reports;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.Reports
{
    /// <summary>What the client keeps of its log for a bug report (ADR 041).</summary>
    public sealed class LogRingTests
    {
        private LogRing _ring;

        [SetUp]
        public void SetUp() => _ring = new LogRing(ReportCleaner.Clean);

        private void Say(string text, LogType type = LogType.Log, string stack = "") => _ring.Add(text, stack, type, 12.34f);

        private string Text => _ring.Text(ReportRules.MaxLogLength);

        [Test]
        public void ALineSaysWhenAndWhatKind()
        {
            Say("[Map] ready");
            Say("careful", LogType.Warning);
            Say("NullReferenceException: no", LogType.Exception, "Game.A.B ()\nGame.C.D ()\n\nGame.E.F ()\nGame.G.H ()\nGame.I.J ()");
            Assert.That(Text, Is.EqualTo("12.3 [Map] ready\n12.3 WARNING careful\n12.3 EXCEPTION NullReferenceException: no\n" +
                                         "    Game.A.B ()\n    Game.C.D ()\n    Game.E.F ()\n"));
        }

        [Test]
        public void SecretsNeverGetIn()
        {
            const string token = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U";
            Say("connecting to wss://play.example.org/play/1 at 203.0.113.7:7770");
            Say("Authorization: Bearer " + token);
            Say("mail to sam@example.org, password: hunter2");
            Say("broken", LogType.Error, "at Foo (C:\\Users\\Somebody\\game\\Foo.cs) " + token);
            foreach (var secret in new[] { "example.org", "203.0.113.7", token.Substring(0, 12), "dozjg", "sam@", "hunter2", "Somebody" })
            {
                Assert.That(Text, Does.Not.Contain(secret));
            }

            Assert.That(Text, Does.Contain("connecting to").And.Contain("broken"));
        }

        [Test]
        public void ASecretWhereALineIsCut_DoesNotGetInHalf()
        {
            for (var before = 380; before < 420; before++)
            {
                Say(string.Concat(Enumerable.Repeat("w ", before / 2)) + "Xk29fjQ81mPz7TnB4vRc6WsLd03HgYe5 end");
            }

            for (var before = 1960; before < 2010; before++)
            {
                Say(string.Concat(Enumerable.Repeat("[]", before / 2)) + "Xk29fjQ81mPz7TnB4vRc6WsLd03HgYe5 end");
            }

            Assert.That(Text, Does.Not.Contain("Xk2"));
        }

        [Test]
        public void TheLast200LinesStay_AndALineIsNotEndless()
        {
            for (var i = 0; i < 500; i++)
            {
                Say($"line {i} " + string.Concat(Enumerable.Repeat("ab ", 60)));
            }

            var lines = Text.Split('\n').Where(l => l.Length > 0).ToArray();
            Assert.That(lines.Length, Is.EqualTo(LogRing.Lines));
            Assert.That(lines[0], Does.Contain("line 300 "));
            Assert.That(lines[LogRing.Lines - 1], Does.Contain("line 499 "));
            Say(string.Concat(Enumerable.Repeat("ab ", 5000)));
            Assert.That(Text.Split('\n').Max(l => l.Length), Is.LessThan(450));
        }

        [Test]
        public void TheTextIsNeverLongerThanAReportMayHave_AndKeepsTheNews()
        {
            for (var i = 0; i < 200; i++)
            {
                Say($"line {i} " + string.Concat(Enumerable.Repeat("ab ", 150)));
            }

            Assert.That(Text.Length, Is.InRange(ReportRules.MaxLogLength - 500, ReportRules.MaxLogLength));
            Assert.That(Text, Does.Contain("line 199 ").And.Not.Contain("line 0 "));
        }

        [Test]
        public void ErrorsOfEveryFrame_DoNotPushTheRestOut()
        {
            Say("the reason");
            for (var i = 0; i < 1000; i++)
            {
                Say("first", LogType.Error);
                Say("second", LogType.Error);
            }

            Assert.That(Text, Is.EqualTo("12.3 the reason\n12.3 ERROR first (x1000)\n12.3 ERROR second (x1000)\n"));
        }

        [Test]
        public void NothingBreaksIt()
        {
            Say(null, LogType.Exception, null);
            Say("a\0b\r\nc\u001b[31m");
            Assert.That(Text.Count(c => char.IsControl(c) && c != '\n'), Is.Zero);
            Assert.That(new LogRing(t => t).Text(100), Is.Empty);
            Assert.Throws<ArgumentNullException>(() => _ = new LogRing(null));
        }
    }
}
