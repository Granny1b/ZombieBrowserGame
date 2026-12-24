using System;
using System.Reflection;
using FishNet.Serializing;
using Game.Admin;
using NUnit.Framework;

namespace Game.Net.FishNet.Admin.Tests
{
    /// <summary>FishNet uses our codec for the admin messages, not generated field-by-field serializers.</summary>
    public sealed class AdminBroadcastTests
    {
        private static void RunGeneratedInitializer(string typeName)
        {
            var type = typeof(AdminRequestBroadcast).Assembly.GetType("FishNet.Serializing.Generated." + typeName);
            Assert.That(type, Is.Not.Null, $"{typeName} was generated (FishNet codegen ran)");
            type.GetMethod("InitializeOnce", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).Invoke(null, Array.Empty<object>());
        }

        [Test]
        public void EveryMessage_GoesThroughOurCodec_AndCorruptDataGivesNone()
        {
            RunGeneratedInitializer("GeneratedWriters___Internal");
            RunGeneratedInitializer("GeneratedReaders___Internal");
            var writer = WriterPool.Retrieve();
            try
            {
                var who = Guid.NewGuid();
                writer.Write(new AdminRequestBroadcast { Request = new AdminRequest { Action = AdminAction.Kick, Number = 3, Player = who }, Valid = true });
                var bytes = writer.GetArraySegment();
                Assert.That(bytes.Count, Is.EqualTo(19));
                var back = new Reader(bytes, null).Read<AdminRequestBroadcast>();
                Assert.That(back.Valid && back.Request.Player == who && back.Request.Action == AdminAction.Kick);
                var cut = new ArraySegment<byte>(bytes.Array, bytes.Offset, 18);
                Assert.That(new Reader(cut, null).Read<AdminRequestBroadcast>().Valid, Is.False);

                writer.Clear();
                var message = new AdminMessage { GodMode = true };
                message.Answers.Add((3, AdminAnswer.Gone));
                writer.Write(new AdminStateBroadcast { Message = message });
                bytes = writer.GetArraySegment();
                Assert.That(new Reader(bytes, null).Read<AdminStateBroadcast>().Message.Answers, Is.EqualTo(message.Answers));
                cut = new ArraySegment<byte>(bytes.Array, bytes.Offset, bytes.Count - 1);
                Assert.That(new Reader(cut, null).Read<AdminStateBroadcast>().Message, Is.Null);

                writer.Clear();
                writer.Write(new ServerNewsBroadcast { News = new ServerNews { Kind = ServerNewsKind.Restart, Seconds = 30 }, Valid = true });
                bytes = writer.GetArraySegment();
                Assert.That(bytes.Count, Is.EqualTo(2));
                var news = new Reader(bytes, null).Read<ServerNewsBroadcast>();
                Assert.That(news.Valid && news.News.Kind == ServerNewsKind.Restart && news.News.Seconds == 30);
                cut = new ArraySegment<byte>(bytes.Array, bytes.Offset, 1);
                Assert.That(new Reader(cut, null).Read<ServerNewsBroadcast>().Valid, Is.False);
            }
            finally
            {
                writer.Store();
            }
        }
    }
}
