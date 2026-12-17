using System;
using System.Text;
using NUnit.Framework;

namespace Game.Chat.Tests
{
    /// <summary>What may stand in a line, and the bytes it travels as (ADR 016 C5, C9).</summary>
    public sealed class ChatTextTests
    {
        private static string Clean(string text)
        {
            var characters = text.ToCharArray();
            return new string(characters, 0, ChatText.Clean(characters, characters.Length));
        }

        [TestCase("hej på dig, ÅÄÖ åäö é ü ß", "hej på dig, ÅÄÖ åäö é ü ß")]
        [TestCase("Привет, мир! Γειά", "Привет, мир! Γειά")]
        [TestCase("100% #1 (a+b) = 5 $ € ~ ^ ` | \\ \"x\"", "100% #1 (a+b) = 5 $ € ~ ^ ` | \\ \"x\"")]
        [TestCase("  a  b  ", "a b")]
        [TestCase("a\tb\r\nc\u2028d\u2029e\u00A0f\u3000g\u0085h", "a b c d e f g h")]
        [TestCase("a\u0000\u0007\u001B\u007Fb", "ab")]
        [TestCase("a\u200B\u200C\u200D\u2060\uFEFF\u00ADb", "ab")] // zero width
        [TestCase("a\u202E\u202A\u2066\u2069\u200E\u200F\u061Cb", "ab")] // direction
        [TestCase("\u3164\u115F\u1160\uFFA0\u2800\u034F\uFE0F", "")] // letters that draw nothing
        [TestCase("a\uE000\uFFFD\uFFFCb", "ab")]
        [TestCase("a\u2588\u25A0\u4F60\uFDFD\uFDFA\u1161\u0E47b", "ab")] // walls, and what the web font cannot draw
        [TestCase("a\uD83D\uDE00b\uD800c\uDC00", "abc")] // pairs and halves
        [TestCase("\u0301\u0301x", "x")] // an accent without a letter would land on the name
        [TestCase("a \u0301b", "a b")]
        [TestCase("!\u0301", "!")]
        [TestCase("a\u0301\u0302\u0303\u0304\u0305b", "a\u0301\u0302b")] // towers of accents
        [TestCase("", "")]
        [TestCase(" \n\t ", "")]
        public void Clean_KeepsWhatCanBeSeen(string text, string expected)
        {
            Assert.That(Clean(text), Is.EqualTo(expected));
            Assert.That(Clean(expected), Is.EqualTo(expected), "clean text stays as it is");
        }

        [Test]
        public void RichTextTags_StayOrdinaryCharacters()
        {
            const string tags = "<color=red><size=900>X</size></color> <3";
            Assert.That(Clean(tags), Is.EqualTo(tags), "the screen never reads them (C6), so a < may be written");
        }

        [Test]
        public void EveryCharacter_IsKeptAsOneUnitOfAtMostThreeBytes_OrDropped()
        {
            var one = new char[3];
            for (var c = 0; c <= char.MaxValue; c++)
            {
                one[0] = 'a';
                one[1] = (char)c;
                one[2] = 'b';
                var length = ChatText.Clean(one, 3);
                var text = new string(one, 0, length);
                Assert.That(text, Is.EqualTo("ab").Or.EqualTo("a b").Or.EqualTo("a" + (char)c + "b"), $"U+{c:X4}");
                if (char.IsControl((char)c) || char.IsSurrogate((char)c))
                {
                    Assert.That(text.IndexOf((char)c), Is.EqualTo(-1), $"U+{c:X4}");
                }

                Assert.That(Encoding.UTF8.GetByteCount(text), Is.LessThanOrEqualTo(length * 3));
            }
        }

        [Test]
        public void Clean_NeverGrows_AndIsStable_OnRandomText()
        {
            var random = new Random(5);
            var text = new char[200];
            for (var round = 0; round < 3000; round++)
            {
                var length = random.Next(text.Length + 1);
                for (var i = 0; i < length; i++)
                {
                    text[i] = random.Next(3) == 0 ? ' ' : (char)random.Next(char.MaxValue + 1);
                }

                var first = ChatText.Clean(text, length);
                Assert.That(first, Is.LessThanOrEqualTo(length));
                var before = new string(text, 0, first);
                Assert.That(ChatText.Clean(text, first), Is.EqualTo(first));
                Assert.That(new string(text, 0, first), Is.EqualTo(before));
                Assert.That(before, Is.EqualTo(before.Trim()));
                Assert.That(before.IndexOf("  ", StringComparison.Ordinal), Is.EqualTo(-1));
            }
        }

        // ------------------------------------------------------------------ bytes

        private static ChatMessage Line(ChatChannel channel, string text, int writer = -1)
        {
            var message = new ChatMessage { Channel = channel, Writer = writer };
            message.SetText(text);
            return message;
        }

        [TestCase("gg", 1 + 1 + 2)]
        [TestCase("åäö", 1 + 1 + 6)]
        [TestCase("", 2)]
        public void Send_RoundTrips_AndIsSmall(string text, int bytes)
        {
            var into = new byte[ChatCodec.MaxMessageBytes];
            Assert.That(ChatCodec.WriteSend(Line(ChatChannel.Party, text), into), Is.EqualTo(bytes));
            var back = new ChatMessage { Writer = 7, Notice = ChatNotice.Muted };
            Assert.That(ChatCodec.ReadSend(into, 0, bytes, back), Is.EqualTo(bytes));
            Assert.That(back.Channel, Is.EqualTo(ChatChannel.Party));
            Assert.That(back.TextString(), Is.EqualTo(text));
            Assert.That(back.Writer, Is.EqualTo(-1), "nothing is left of the message before");
            Assert.That(back.Notice, Is.EqualTo(ChatNotice.None));
        }

        [Test]
        public void Line_RoundTrips_AtAnyOffset_AndWithTheLongestText()
        {
            var into = new byte[ChatCodec.MaxMessageBytes];
            foreach (var text in new[] { "a", new string('x', 120), new string('å', 120), new string('€', 120) })
            {
                var bytes = ChatCodec.WriteLine(Line(ChatChannel.Near, text, 40123), into);
                var packet = new byte[bytes + 30];
                Array.Copy(into, 0, packet, 11, bytes);
                var back = new ChatMessage();
                Assert.That(ChatCodec.ReadLine(packet, 11, bytes + 19, back), Is.EqualTo(bytes), "the next message starts here");
                Assert.That(back.TextString(), Is.EqualTo(text));
                Assert.That(back.Writer, Is.EqualTo(40123));
                Assert.That(back.Channel, Is.EqualTo(ChatChannel.Near));
            }

            Assert.That(ChatCodec.WriteLine(Line(ChatChannel.All, new string('€', 120), 1), into), Is.EqualTo(ChatCodec.MaxMessageBytes));
        }

        [Test]
        public void Answer_IsOneByte()
        {
            var into = new byte[ChatCodec.MaxMessageBytes];
            foreach (ChatNotice notice in Enum.GetValues(typeof(ChatNotice)))
            {
                if (notice == ChatNotice.None)
                {
                    continue;
                }

                Assert.That(ChatCodec.WriteLine(new ChatMessage { Notice = notice }, into), Is.EqualTo(1));
                var back = new ChatMessage();
                Assert.That(ChatCodec.ReadLine(into, 0, 1, back), Is.EqualTo(1));
                Assert.That(back.Notice, Is.EqualTo(notice));
            }
        }

        [Test]
        public void AnyCutOfAMessage_IsNoMessage()
        {
            var into = new byte[ChatCodec.MaxMessageBytes];
            foreach (var text in new[] { "hej", new string('å', 120) })
            {
                var back = new ChatMessage();
                var line = ChatCodec.WriteLine(Line(ChatChannel.All, text, 3), into);
                for (var cut = 0; cut < line; cut++)
                {
                    Assert.That(ChatCodec.ReadLine(into, 0, cut, back), Is.Zero, $"line cut at {cut}");
                }

                var send = ChatCodec.WriteSend(Line(ChatChannel.All, text), into);
                for (var cut = 0; cut < send; cut++)
                {
                    Assert.That(ChatCodec.ReadSend(into, 0, cut, back), Is.Zero, $"send cut at {cut}");
                }
            }
        }

        [Test]
        public void RandomBytes_NeverThrow_AndNeverReadPastTheEnd()
        {
            var random = new Random(11);
            var back = new ChatMessage();
            for (var round = 0; round < 20000; round++)
            {
                var bytes = new byte[random.Next(500)];
                random.NextBytes(bytes);
                if (bytes.Length > 2 && random.Next(2) == 0)
                {
                    bytes[0] = (byte)random.Next(3);
                    bytes[1] = (byte)random.Next(0x80);
                }

                Assert.That(ChatCodec.ReadSend(bytes, 0, bytes.Length, back), Is.InRange(0, bytes.Length));
                Assert.That(back.Length, Is.InRange(0, back.Text.Length));
                ChatText.Clean(back.Text, back.Length);
                Assert.That(ChatCodec.ReadLine(bytes, 0, bytes.Length, back), Is.InRange(0, bytes.Length));
                Assert.That(back.Length, Is.InRange(0, back.Text.Length));
            }
        }

        [Test]
        public void ALengthOverTheLimit_IsNoMessage_HoweverMuchFollows()
        {
            var bytes = new byte[40000];
            bytes[1] = 0x80 | 361 & 0x7F;
            bytes[2] = 361 >> 7;
            Assert.That(ChatCodec.ReadSend(bytes, 0, bytes.Length, new ChatMessage()), Is.Zero);
            bytes[1] = bytes[2] = 0xFF;
            Assert.That(ChatCodec.ReadSend(bytes, 0, bytes.Length, new ChatMessage()), Is.Zero);
        }

        [Test]
        public void BrokenUtf8_IsDroppedFromTheText()
        {
            // a lone follow byte, a half character, a surrogate written as UTF-8, and an overlong '/'
            var bytes = new byte[] { 0, 10, (byte)'a', 0x80, 0xC3, 0xED, 0xA0, 0x80, 0xC0, 0xAF, (byte)'b', 0xE2 };
            var back = new ChatMessage();
            Assert.That(ChatCodec.ReadSend(bytes, 0, bytes.Length, back), Is.EqualTo(bytes.Length));
            Assert.That(new string(back.Text, 0, ChatText.Clean(back.Text, back.Length)), Is.EqualTo("ab"));
        }
    }
}
