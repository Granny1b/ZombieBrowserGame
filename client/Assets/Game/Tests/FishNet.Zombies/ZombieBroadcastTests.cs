using System;
using System.Reflection;
using FishNet.Serializing;
using Game.Zombies;
using NUnit.Framework;
using UnityEngine;

namespace Game.Net.FishNet.Zombies.Tests
{
    /// <summary>FishNet uses our codec for the crowd message, not a generated field-by-field serializer.</summary>
    public sealed class ZombieBroadcastTests
    {
        private static void RunGeneratedInitializer(string typeName)
        {
            var type = typeof(ZombieBroadcast).Assembly.GetType("FishNet.Serializing.Generated." + typeName);
            Assert.That(type, Is.Not.Null, $"{typeName} was generated (FishNet codegen ran)");
            var initialize = type.GetMethod("InitializeOnce", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.That(initialize, Is.Not.Null);
            initialize.Invoke(null, Array.Empty<object>());
        }

        [Test]
        public void AMove_CostsFourOrFiveBytes_ThroughFishNet_AndCorruptDataGivesNoMessage()
        {
            RunGeneratedInitializer("GeneratedWriters___Internal");
            RunGeneratedInitializer("GeneratedReaders___Internal");
            var message = new ZombieMessage { Tick = 123456 };
            for (var i = 0; i < 10; i++)
            {
                message.Moves.Add(new ZombieMove
                {
                    Index = i * 40, Step = new Vector3Int(i + 1, 0, -i), KeepsYaw = i >= 5, Yaw = i < 5 ? (byte)9 : (byte)0, Flags = ZombieKeyFlags.Moving,
                });
            }

            var writer = WriterPool.Retrieve();
            try
            {
                writer.Write(new ZombieBroadcast { Message = message });
                var bytes = writer.GetArraySegment();
                Assert.That(bytes.Count, Is.EqualTo(4 + 1 + 1 + 5 * 5 + 5 * 4));
                var back = new Reader(bytes, null).Read<ZombieBroadcast>().Message;
                Assert.That(back.Tick, Is.EqualTo(123456));
                Assert.That(back.Moves, Is.EqualTo(message.Moves));
                var cut = new ArraySegment<byte>(bytes.Array, bytes.Offset, bytes.Count - 3);
                Assert.That(new Reader(cut, null).Read<ZombieBroadcast>().Message, Is.Null);
            }
            finally
            {
                writer.Store();
            }
        }
    }
}
