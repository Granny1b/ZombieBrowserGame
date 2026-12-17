using System;
using System.Reflection;
using FishNet.Serializing;
using Game.Missions;
using NUnit.Framework;

namespace Game.Net.FishNet.Missions.Tests
{
    /// <summary>FishNet uses our codec for the mission messages, not generated field-by-field serializers.</summary>
    public sealed class MissionBroadcastTests
    {
        private static void RunGeneratedInitializer(string typeName)
        {
            var type = typeof(MissionBroadcast).Assembly.GetType("FishNet.Serializing.Generated." + typeName);
            Assert.That(type, Is.Not.Null, $"{typeName} was generated (FishNet codegen ran)");
            type.GetMethod("InitializeOnce", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).Invoke(null, Array.Empty<object>());
        }

        [Test]
        public void BothMessages_GoThroughOurCodec_AndCorruptDataGivesNone()
        {
            RunGeneratedInitializer("GeneratedWriters___Internal");
            RunGeneratedInitializer("GeneratedReaders___Internal");
            var message = new MissionMessage();
            message.States.Add(new MissionState { Mission = 1, Step = 2, Runs = true, Progress = 200 });
            var writer = WriterPool.Retrieve();
            try
            {
                writer.Write(new MissionBroadcast { Message = message });
                var bytes = writer.GetArraySegment();
                Assert.That(bytes.Count, Is.LessThanOrEqualTo(8));
                Assert.That(new Reader(bytes, null).Read<MissionBroadcast>().Message.States, Is.EqualTo(message.States));
                var cut = new ArraySegment<byte>(bytes.Array, bytes.Offset, bytes.Count - 1);
                Assert.That(new Reader(cut, null).Read<MissionBroadcast>().Message, Is.Null);

                writer.Clear();
                writer.Write(new MissionRequestBroadcast { Request = new MissionRequest { Holds = true, Mission = 7 }, Valid = true });
                bytes = writer.GetArraySegment();
                Assert.That(bytes.Count, Is.EqualTo(2));
                var back = new Reader(bytes, null).Read<MissionRequestBroadcast>();
                Assert.That(back.Valid && back.Request.Holds && back.Request.Mission == 7);
                cut = new ArraySegment<byte>(bytes.Array, bytes.Offset, 1);
                Assert.That(new Reader(cut, null).Read<MissionRequestBroadcast>().Valid, Is.False);
            }
            finally
            {
                writer.Store();
            }
        }
    }
}
