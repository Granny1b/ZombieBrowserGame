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
        public void AMove_CostsSevenBytes_ThroughFishNet_AndCorruptDataGivesNoMessage()
        {
            RunGeneratedInitializer("GeneratedWriters___Internal");
            RunGeneratedInitializer("GeneratedReaders___Internal");
            var message = new ZombieMessage { Tick = 123456 };
            for (var i = 0; i < 10; i++)
            {
                message.Moves.Add(new ZombieMove { Index = i, Step = new Vector3Int(i, 0, -i), Yaw = 9, Flags = ZombieKeyFlags.Moving });
            }

            var writer = WriterPool.Retrieve();
            try
            {
                writer.Write(new ZombieBroadcast { Message = message });
                var bytes = writer.GetArraySegment();
                Assert.That(bytes.Count, Is.EqualTo(4 + 1 + 1 + 10 * ZombieCodec.MoveBytes));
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
