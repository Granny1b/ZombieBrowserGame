using System;
using System.Reflection;
using FishNet.Serializing;
using Game.Chat;
using NUnit.Framework;

namespace Game.Net.FishNet.Chat.Tests
{
    /// <summary>FishNet uses our codec for the chat, and the message after a line starts where the line ends.</summary>
    public sealed class ChatBroadcastTests
    {
        [OneTimeSetUp]
        public void RegisterSerializers()
        {
            foreach (var name in new[] { "GeneratedWriters___Internal", "GeneratedReaders___Internal" })
            {
                var type = typeof(ChatLineBroadcast).Assembly.GetType("FishNet.Serializing.Generated." + name);
                Assert.That(type, Is.Not.Null, $"{name} was generated (FishNet codegen ran)");
                type.GetMethod("InitializeOnce", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
                    .Invoke(null, Array.Empty<object>());
            }
        }

        private static ChatMessage Message(string text)
        {
            var message = new ChatMessage { Channel = ChatChannel.Near, Writer = 12 };
            message.SetText(text);
            return message;
        }

        private static void WithWriter(Action<PooledWriter> use)
        {
            var writer = WriterPool.Retrieve();
            try
            {
                use(writer);
            }
            finally
            {
                writer.Store();
            }
        }

        [Test]
        public void ALine_IsThreeBytesMoreThanItsTextAndLength_AndLeavesWhatFollows() => WithWriter(writer =>
        {
            writer.WriteUInt8Unpacked(77);
            writer.Write(new ChatLineBroadcast { Message = Message("åk hit") });
            writer.WriteUInt8Unpacked(99);
            var bytes = writer.GetArraySegment();
            Assert.That(bytes.Count, Is.EqualTo(1 + 3 + 1 + 7 + 1));
            var reader = new Reader(bytes, null);
            Assert.That(reader.ReadUInt8Unpacked(), Is.EqualTo(77));
            var back = reader.Read<ChatLineBroadcast>().Message;
            Assert.That(back.TextString(), Is.EqualTo("åk hit"));
            Assert.That(back.Writer, Is.EqualTo(12));
            Assert.That(reader.ReadUInt8Unpacked(), Is.EqualTo(99));
        });

        [Test]
        public void ASend_CarriesNoWriter_AndACutOneIsNull() => WithWriter(writer =>
        {
            writer.Write(new ChatSendBroadcast { Message = Message("hej") });
            var bytes = writer.GetArraySegment();
            Assert.That(bytes.Count, Is.EqualTo(5));
            var back = new Reader(bytes, null).Read<ChatSendBroadcast>().Message;
            Assert.That(back.TextString(), Is.EqualTo("hej"));
            Assert.That(back.Channel, Is.EqualTo(ChatChannel.Near));
            Assert.That(back.Writer, Is.EqualTo(-1));
            var cut = new ArraySegment<byte>(bytes.Array, bytes.Offset, 4);
            Assert.That(new Reader(cut, null).Read<ChatSendBroadcast>().Message, Is.Null);
        });

        [Test]
        public void AReaderInTheMiddleOfABuffer_ReadsItsOwnPartOnly() => WithWriter(writer =>
        {
            writer.Write(new ChatSendBroadcast { Message = Message("hej") });
            var bytes = writer.GetArraySegment();
            var larger = new byte[64];
            Array.Copy(bytes.Array, bytes.Offset, larger, 20, bytes.Count);
            Assert.That(new Reader(new ArraySegment<byte>(larger, 20, 5), null).Read<ChatSendBroadcast>().Message.TextString(), Is.EqualTo("hej"));
            Assert.That(new Reader(new ArraySegment<byte>(larger, 20, 4), null).Read<ChatSendBroadcast>().Message, Is.Null,
                "what lies behind the end belongs to somebody else");
        });
    }
}
