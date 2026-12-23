using System;
using System.Collections.Generic;
using System.Linq;
using Game.Chat.Server;
using NUnit.Framework;
using UnityEngine.TestTools.Constraints;
using Is = NUnit.Framework.Is;

namespace Game.Chat.Tests
{
    /// <summary>Who may write and who reads it (ADR 016 C1 to C4, C7).</summary>
    public sealed class ChatServerTests
    {
        private sealed class Person
        {
            public int Client;
            public Guid Account = Guid.NewGuid();
            public Guid Party;
            public bool Muted;
            public ChatPlace? Place = new ChatPlace();
            public int Blocked = -1;
        }

        /// <summary>The player directory as the rules see it.</summary>
        private sealed class People : IChatPeople
        {
            public readonly List<Person> All = new List<Person>();

            public Person Add(int client, float x = 0f, Guid party = default)
            {
                var person = new Person { Client = client, Party = party, Place = new ChatPlace { X = x } };
                All.Add(person);
                return person;
            }

            private Person Find(int client)
            {
                foreach (var person in All)
                {
                    if (person.Client == client)
                    {
                        return person;
                    }
                }

                return null;
            }

            public bool TryGetWriter(int clientId, out Guid account, out bool muted)
            {
                var person = Find(clientId);
                account = person?.Account ?? default;
                muted = person != null && person.Muted;
                return person != null;
            }

            public bool HasParty(int clientId) => Find(clientId)?.Party != Guid.Empty;

            public bool AreTogether(int clientId, int otherClientId) =>
                clientId != otherClientId && HasParty(clientId) && Find(clientId).Party == Find(otherClientId)?.Party;

            public bool AreApart(int clientId, int otherClientId) =>
                Find(clientId)?.Blocked == otherClientId || Find(otherClientId)?.Blocked == clientId;

            public bool TryGetPlace(int clientId, out ChatPlace place)
            {
                var found = Find(clientId)?.Place;
                place = found ?? default;
                return found.HasValue;
            }

            public void AddReaders(List<int> clientIds)
            {
                foreach (var person in All)
                {
                    clientIds.Add(person.Client);
                }
            }
        }

        private People _people;
        private ChatServer _server;
        private ChatMessage _message;
        private List<int> _readers;
        private double _now;

        [SetUp]
        public void SetUp()
        {
            _people = new People();
            _server = new ChatServer();
            _message = new ChatMessage();
            _readers = new List<int> { 99 }; // left over from the line before
            _now = 1000d;
        }

        private ChatNotice Write(int client, ChatChannel channel, string text = "hej")
        {
            _message.Channel = channel;
            _message.SetText(text);
            return _server.Receive(client, _message, _people, _now, _readers);
        }

        [Test]
        public void TheFactory_FindsTheRules() => Assert.That(ChatServerFactory.Create(), Is.TypeOf<ChatServer>());

        [Test]
        public void All_ReachesEverybody_AlsoTheDead_AndNamesTheWriter()
        {
            _people.Add(1);
            _people.Add(2, 5000f);
            _people.Add(3).Place = null;
            _message.Writer = 2; // whatever it says
            Assert.That(Write(1, ChatChannel.All, " hej  du\u202E "), Is.EqualTo(ChatNotice.None));
            Assert.That(_readers, Is.EquivalentTo(new[] { 1, 2, 3 }));
            Assert.That(_message.Writer, Is.EqualTo(1));
            Assert.That(_message.TextString(), Is.EqualTo("hej du"), "cleaned again by the server");
        }

        [Test]
        public void Near_ReachesLivingPlayersWithinSixtyMetres()
        {
            _people.Add(1, 100f);
            _people.Add(2, 159.9f);
            _people.Add(3, 160.1f);
            _people.Add(4, 100f).Place = null;
            _people.Add(5).Place = new ChatPlace { X = 100f, Y = 70f };
            _people.Add(6).Place = new ChatPlace { X = float.NaN };
            Assert.That(Write(1, ChatChannel.Near), Is.EqualTo(ChatNotice.None));
            Assert.That(_readers, Is.EquivalentTo(new[] { 1, 2 }));
        }

        [Test]
        public void Near_WithNobodyThere_LooksTheSameToTheWriter()
        {
            _people.Add(1);
            _people.Add(2, 500f);
            Assert.That(Write(1, ChatChannel.Near), Is.EqualTo(ChatNotice.None), "else it would find hidden players");
            Assert.That(_readers, Is.EqualTo(new[] { 1 }));
        }

        [Test]
        public void WithoutALivingBody_AllAndPartyWork_AndNearDoesNot()
        {
            var party = Guid.NewGuid();
            _people.Add(1, 0f, party).Place = null;
            _people.Add(2, 0f, party);
            Assert.That(Write(1, ChatChannel.Near), Is.EqualTo(ChatNotice.NoBody));
            Assert.That(_readers, Is.Empty);
            Assert.That(Write(1, ChatChannel.All), Is.EqualTo(ChatNotice.None));
            Assert.That(_readers, Is.EquivalentTo(new[] { 1, 2 }));
            Assert.That(Write(1, ChatChannel.Party), Is.EqualTo(ChatNotice.None));
            Assert.That(_readers, Is.EquivalentTo(new[] { 1, 2 }));
        }

        [Test]
        public void Party_ReachesTheParty_WhereverTheyAre()
        {
            var party = Guid.NewGuid();
            _people.Add(1, 0f, party);
            _people.Add(2, 5000f, party);
            _people.Add(3, 1f, Guid.NewGuid());
            _people.Add(4, 1f);
            Assert.That(Write(1, ChatChannel.Party), Is.EqualTo(ChatNotice.None));
            Assert.That(_readers, Is.EquivalentTo(new[] { 1, 2 }));
        }

        [Test]
        public void Party_WithoutOne_IsRefused_AlsoNextToOthersWithoutOne()
        {
            _people.Add(1);
            _people.Add(2);
            Assert.That(Write(1, ChatChannel.Party), Is.EqualTo(ChatNotice.NoParty));
            Assert.That(_readers, Is.Empty);
        }

        [Test]
        public void APartyChange_CountsFromTheNextLine()
        {
            var old = Guid.NewGuid();
            var other = Guid.NewGuid();
            var writer = _people.Add(1, 0f, old);
            var kicked = _people.Add(2, 0f, old);
            _people.Add(3, 0f, old);
            _people.Add(4, 0f, other);
            kicked.Party = Guid.Empty; // removed while the line was on its way
            Write(1, ChatChannel.Party);
            Assert.That(_readers, Is.EquivalentTo(new[] { 1, 3 }));
            writer.Party = other;
            Write(1, ChatChannel.Party);
            Assert.That(_readers, Is.EquivalentTo(new[] { 1, 4 }));
            writer.Party = Guid.Empty;
            _now += 5d;
            Assert.That(Write(1, ChatChannel.Party), Is.EqualTo(ChatNotice.NoParty));
        }

        [Test]
        public void Muted_WritesNowhere_AndReadsOn()
        {
            var party = Guid.NewGuid();
            var muted = _people.Add(1, 0f, party);
            _people.Add(2, 0f, party);
            muted.Muted = true;
            foreach (var channel in new[] { ChatChannel.All, ChatChannel.Near, ChatChannel.Party })
            {
                _now += 2d;
                Assert.That(Write(1, channel), Is.EqualTo(ChatNotice.Muted));
                Assert.That(_readers, Is.Empty);
            }

            Write(2, ChatChannel.All);
            Assert.That(_readers, Is.EquivalentTo(new[] { 1, 2 }));
            muted.Muted = false;
            _now += 2d;
            Assert.That(Write(1, ChatChannel.All), Is.EqualTo(ChatNotice.None));
            Assert.That(_readers, Has.Count.EqualTo(2));
            Assert.That(_server.Stats.Muted, Is.EqualTo(3));
        }

        /// <summary>ADR 042: both ways, not in the party, and neither of the two can tell.</summary>
        [Test]
        public void ABlock_KeepsTheTwoApart_InAllAndNear_NotInTheParty()
        {
            var party = Guid.NewGuid();
            var blocker = _people.Add(1, 0f, party);
            _people.Add(2, 1f, party);
            _people.Add(3, 2f);
            blocker.Blocked = 2;
            foreach (var writer in new[] { 1, 2 })
            {
                foreach (var channel in new[] { ChatChannel.All, ChatChannel.Near })
                {
                    Assert.That(Write(writer, channel), Is.EqualTo(ChatNotice.None), "as if nothing were different");
                    Assert.That(_readers, Is.EquivalentTo(new[] { writer, 3 }));
                }

                Write(writer, ChatChannel.Party);
                Assert.That(_readers, Is.EquivalentTo(new[] { 1, 2 }));
            }

            Write(3, ChatChannel.All);
            Assert.That(_readers, Is.EquivalentTo(new[] { 1, 2, 3 }), "to the others nothing changes");
            blocker.Blocked = -1;
            Write(2, ChatChannel.All);
            Assert.That(_readers, Is.EquivalentTo(new[] { 1, 2, 3 }), "from the next line on");
        }

        [Test]
        public void SomebodyTheServerDoesNotKnow_WritesNowhere()
        {
            _people.Add(1);
            Assert.That(Write(7, ChatChannel.All), Is.EqualTo(ChatNotice.None));
            Assert.That(_readers, Is.Empty);
            Assert.That(_server.RememberedWriters, Is.Zero);
        }

        [Test]
        public void WhatOurClientNeverSends_IsIgnored_AndStillCosts()
        {
            _people.Add(1);
            void Ignored()
            {
                Assert.That(_readers, Is.Empty);
                _now += 1d;
            }

            Assert.That(Write(1, (ChatChannel)3), Is.EqualTo(ChatNotice.None));
            Ignored();
            Assert.That(Write(1, (ChatChannel)255), Is.EqualTo(ChatNotice.None));
            Ignored();
            Assert.That(_server.Receive(1, null, _people, _now, _readers), Is.EqualTo(ChatNotice.None));
            Ignored();
            Assert.That(Write(1, ChatChannel.All, new string('x', 121)), Is.EqualTo(ChatNotice.None));
            Ignored();
            Assert.That(Write(1, ChatChannel.All, " \u200B\n"), Is.EqualTo(ChatNotice.None));
            Ignored();
            Assert.That(_server.Stats.Broken, Is.EqualTo(5));
            Assert.That(Write(1, ChatChannel.All, new string('x', 120)), Is.EqualTo(ChatNotice.None));
            Assert.That(_readers, Has.Count.EqualTo(1));

            for (var i = 0; i < 40; i++)
            {
                _server.Receive(1, null, _people, _now, _readers);
            }

            Assert.That(_server.Stats.TooFast, Is.GreaterThan(30));
        }

        // ------------------------------------------------------------------ limits

        [Test]
        public void SixLinesAtOnce_ThenOnePerSecond_AndOneAnswerPerSecond()
        {
            _people.Add(1);
            _people.Add(2);
            for (var i = 0; i < 6; i++) // one more than a client allows itself
            {
                Assert.That(Write(1, ChatChannel.All), Is.EqualTo(ChatNotice.None));
                Assert.That(_readers, Is.Not.Empty);
            }

            Assert.That(Write(1, ChatChannel.All), Is.EqualTo(ChatNotice.TooFast));
            Assert.That(_readers, Is.Empty);
            for (var i = 0; i < 30; i++)
            {
                Assert.That(Write(1, ChatChannel.All), Is.EqualTo(ChatNotice.None), "answered already");
                Assert.That(_readers, Is.Empty);
            }

            Write(2, ChatChannel.All);
            Assert.That(_readers, Has.Count.EqualTo(2), "everybody has an own limit");
            _now += 1d;
            Write(1, ChatChannel.All);
            Assert.That(_readers, Has.Count.EqualTo(2));
            Assert.That(Write(1, ChatChannel.All), Is.EqualTo(ChatNotice.TooFast));
        }

        [Test]
        public void AnHourOfHammering_GivesOneLinePerSecond()
        {
            _people.Add(1);
            var lines = 0;
            for (var i = 0; i < 3600 * 3; i++)
            {
                Write(1, ChatChannel.All);
                lines += _readers.Count;
                _now += 1d / 3d;
            }

            Assert.That(lines, Is.InRange(3600, 3607));
        }

        [Test]
        public void AFlood_IsCutOff_HoweverItIsSpread()
        {
            _people.Add(1);
            var sent = 0;
            while (Write(1, ChatChannel.All) != ChatNotice.Flooding)
            {
                sent++;
            }

            Assert.That(sent, Is.EqualTo(6 + 40));
            Assert.That(_server.Stats.CutOff, Is.EqualTo(1));
            Assert.That(_readers, Is.Empty);

            _people.Add(2);
            var until = _now + 60d;
            var answer = ChatNotice.None;
            while (answer != ChatNotice.Flooding && _now < until)
            {
                answer = Write(2, ChatChannel.All);
                _now += 0.1d;
            }

            Assert.That(answer, Is.EqualTo(ChatNotice.Flooding), "ten per second for a while");

            _people.Add(3);
            for (var i = 0; i < 1000; i++)
            {
                Assert.That(Write(3, ChatChannel.All), Is.Not.EqualTo(ChatNotice.Flooding), "too fast, but no flood");
                _now += 0.4d;
            }
        }

        [Test]
        public void ANewConnection_DoesNotRefillTheLimit()
        {
            var writer = _people.Add(1);
            for (var i = 0; i < 6; i++)
            {
                Write(1, ChatChannel.All);
            }

            writer.Client = 8; // the same account again
            Assert.That(Write(8, ChatChannel.All), Is.EqualTo(ChatNotice.TooFast));
            _people.Add(1); // and somebody else gets the old id
            Assert.That(Write(1, ChatChannel.All), Is.EqualTo(ChatNotice.None));
            Assert.That(_readers, Is.Not.Empty);
        }

        [Test]
        public void AClientAtItsOwnLimit_IsNotRefused_WhenTheNetworkIsUneven()
        {
            _people.Add(1);
            var client = new ChatLimiter();
            var random = new Random(3);
            var arrives = _now;
            for (var i = 0; i < 500; i++)
            {
                var sent = _now;
                while (!client.TryTake(sent))
                {
                    sent += 0.01d;
                }

                _now = sent;
                arrives = Math.Max(arrives, sent + random.NextDouble() * 0.95d); // in order, as the channel is
                var at = _now;
                _now = arrives;
                Assert.That(Write(1, ChatChannel.All), Is.EqualTo(ChatNotice.None), $"line {i}");
                Assert.That(_readers, Is.Not.Empty);
                _now = at;
            }
        }

        [Test]
        public void ManyWriters_AreForgottenWhenTheirLimitIsFullAgain()
        {
            for (var i = 0; i < 5000; i++)
            {
                _people.All.Clear();
                _people.Add(i % 100);
                Write(i % 100, ChatChannel.All);
                _now += 0.5d;
            }

            Assert.That(_server.RememberedWriters, Is.LessThanOrEqualTo(128));
        }

        [Test]
        public void ALine_AllocatesNothing()
        {
            var party = Guid.NewGuid();
            for (var i = 0; i < 50; i++)
            {
                _people.Add(i, i, party);
            }

            var bytes = new byte[ChatCodec.MaxMessageBytes];
            var length = ChatCodec.WriteSend(Sample(), bytes);
            void Run()
            {
                ChatCodec.ReadSend(bytes, 0, length, _message);
                _server.Receive(1, _message, _people, _now, _readers);
                ChatCodec.WriteLine(_message, bytes);
                ChatCodec.WriteSend(_message, bytes);
                _now += 1d;
            }

            Run();
            Assert.That(_readers, Has.Count.EqualTo(50));
            for (var i = 0; i < 20; i++)
            {
                Run(); // this test is among the first of a whole run: let the start of the run settle before measuring
            }

            // One stray allocation of the starting run is still possible. What a line allocates itself is there every time.
            var isClean = false;
            for (var i = 0; i < 3 && !isClean; i++)
            {
                isClean = !new AllocatingGCMemoryConstraint().ApplyTo((TestDelegate)Run).IsSuccess;
            }

            Assert.That(isClean, "three lines in a row allocated memory");
        }

        [Test]
        public void TheMeasureOfMemory_SeesWhatIsAllocated() =>
            Assert.That(new AllocatingGCMemoryConstraint().ApplyTo((TestDelegate)(() => _ = new byte[64])).IsSuccess, "or the test above proves nothing");

        private static ChatMessage Sample()
        {
            var message = new ChatMessage { Channel = ChatChannel.Near };
            message.SetText("möte vid bron om fem minuter");
            return message;
        }

        // ------------------------------------------------------------------ the client's copy

        private sealed class Link : IChatLink
        {
            public int ClientId => 1;

            public readonly List<string> Sent = new List<string>();
            public bool Connected = true;

            public bool Send(ChatMessage message)
            {
                if (Connected)
                {
                    Sent.Add(message.Channel + ":" + message.TextString());
                }

                return Connected;
            }
        }

        [Test]
        public void TheClient_SendsCleanText_WithinTheLimits()
        {
            var link = new Link();
            var chat = new ClientChat();
            Assert.That(chat.Send(ChatChannel.All, "hej", 0d), Is.EqualTo(ChatSendResult.Offline));
            chat.Link = link;
            Assert.That(chat.Send(ChatChannel.All, " \n", 0d), Is.EqualTo(ChatSendResult.Empty));
            Assert.That(chat.Send(ChatChannel.All, null, 0d), Is.EqualTo(ChatSendResult.Empty));
            Assert.That(chat.Send(ChatChannel.Near, " a\r\nb ", 0d), Is.EqualTo(ChatSendResult.Sent));
            Assert.That(chat.Send(ChatChannel.All, new string('x', 119) + " yz", 0d), Is.EqualTo(ChatSendResult.Sent));
            Assert.That(link.Sent, Is.EqualTo(new[] { "Near:a b", "All:" + new string('x', 119) }));

            link.Connected = false;
            Assert.That(chat.Send(ChatChannel.All, "c", 0d), Is.EqualTo(ChatSendResult.Offline));
            link.Connected = true;
            for (var i = 0; i < 3; i++)
            {
                Assert.That(chat.Send(ChatChannel.All, "c", 0d), Is.EqualTo(ChatSendResult.Sent), "what was not sent did not cost");
            }

            Assert.That(chat.Send(ChatChannel.All, "c", 0d), Is.EqualTo(ChatSendResult.TooFast));
            Assert.That(chat.Send(ChatChannel.All, "c", 1d), Is.EqualTo(ChatSendResult.Sent));
            Assert.That(chat.Count, Is.Zero, "a line appears when the server sends it back");
        }

        [Test]
        public void TheClient_KeepsTheLastLines_InOrder()
        {
            var chat = new ClientChat();
            var message = new ChatMessage { Writer = 3 };
            for (var i = 0; i < 130; i++)
            {
                message.SetText(i.ToString());
                chat.Apply(message, "Bo", i);
            }

            Assert.That(chat.Count, Is.EqualTo(ClientChat.Kept));
            Assert.That(Enumerable.Range(0, chat.Count).Select(i => chat[i].Text), Is.EqualTo(Enumerable.Range(80, 50).Select(i => i.ToString())));
            Assert.That(() => chat[ClientChat.Kept].Text, Throws.InstanceOf<ArgumentOutOfRangeException>());
            var version = chat.Version;
            chat.Clear();
            Assert.That(chat.Count, Is.Zero);
            Assert.That(chat.Version, Is.Not.EqualTo(version));
        }

        [Test]
        public void LinesToEverybody_DoNotPushOutTheParty_NorTheOtherWayRound()
        {
            var chat = new ClientChat();
            void Add(ChatChannel channel, int count)
            {
                var message = new ChatMessage { Channel = channel, Writer = 3 };
                for (var i = 0; i < count; i++)
                {
                    message.SetText(channel + " " + i);
                    chat.Apply(message, "Bo", 0d);
                }
            }

            Add(ChatChannel.Party, 2);
            Add(ChatChannel.All, 500);
            Assert.That(chat.Count, Is.EqualTo(ClientChat.Kept));
            Assert.That(new[] { chat[0].Text, chat[1].Text, chat[2].Text, chat[49].Text }, Is.EqualTo(new[] { "Party 0", "Party 1", "All 452", "All 499" }));
            Add(ChatChannel.Party, 500);
            Add(ChatChannel.All, 500);
            Assert.That(Enumerable.Range(0, chat.Count).Count(i => chat[i].Channel == ChatChannel.Party), Is.EqualTo(ClientChat.Kept / 2));
            Assert.That(chat[24].Text, Is.EqualTo("Party 499"));
            Assert.That(chat[49].Text, Is.EqualTo("All 499"));
        }

        [Test]
        public void TheSameNoticeAgain_TakesNoOtherLine()
        {
            var chat = new ClientChat();
            for (var i = 0; i < 9; i++)
            {
                chat.Tell(ChatNotice.TooFast, i);
            }

            Assert.That(chat.Count, Is.EqualTo(1));
            Assert.That(chat[0].At, Is.EqualTo(8d));
            chat.Tell(ChatNotice.Muted, 9d);
            Assert.That(chat.Count, Is.EqualTo(2));
        }

        [Test]
        public void ANameThatComesLate_IsFilledIn_AndAnOldOneStays()
        {
            var chat = new ClientChat();
            var message = new ChatMessage { Writer = 3 };
            message.SetText("a");
            chat.Apply(message, "Bo", 0d);
            chat.Apply(message, null, 0d);
            chat.Apply(new ChatMessage { Notice = ChatNotice.Muted }, "Bo", 0d);
            chat.FindNames(_ => null);
            Assert.That(chat[1].Name, Is.Null);
            chat.FindNames(id => id == 3 ? "Eva" : throw new InvalidOperationException());
            Assert.That(chat[0].Name, Is.EqualTo("Bo"), "the id belongs to somebody else now");
            Assert.That(chat[1].Name, Is.EqualTo("Eva"));
            Assert.That(chat[2].Notice, Is.EqualTo(ChatNotice.Muted));
            Assert.That(chat[2].Name, Is.Null);
        }

        [Test]
        public void TheClient_IgnoresALineItDoesNotKnow()
        {
            var chat = new ClientChat();
            var message = new ChatMessage { Channel = (ChatChannel)9, Writer = 1 };
            message.SetText("a");
            chat.Apply(message, "Bo", 0d);
            chat.Apply(new ChatMessage { Writer = 1 }, "Bo", 0d);
            Assert.That(chat.Count, Is.Zero);
        }
    }
}
