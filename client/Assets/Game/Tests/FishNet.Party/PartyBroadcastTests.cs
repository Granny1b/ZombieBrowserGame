using System;
using System.Collections.Generic;
using System.Reflection;
using FishNet.Serializing;
using Game.Social;
using NUnit.Framework;
using UnityEngine;

namespace Game.Net.FishNet.Party.Tests
{
    /// <summary>FishNet uses our codec for the party message, not a generated field-by-field serializer.</summary>
    public sealed class PartyBroadcastTests
    {
        private static void RunGeneratedInitializer(string typeName)
        {
            var type = typeof(PartyPositionsBroadcast).Assembly.GetType("FishNet.Serializing.Generated." + typeName);
            Assert.That(type, Is.Not.Null, $"{typeName} was generated (FishNet codegen ran)");
            type.GetMethod("InitializeOnce", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).Invoke(null, Array.Empty<object>());
        }

        [Test]
        public void TheMessage_GoesThroughOurCodec_AndCorruptDataGivesNone()
        {
            RunGeneratedInitializer("GeneratedWriters___Internal");
            RunGeneratedInitializer("GeneratedReaders___Internal");
            var entries = new List<PartyEntry>();
            for (var i = 0; i < 3; i++)
            {
                entries.Add(new PartyEntry { Name = new string((char)('a' + i), 20), Health = 50, Place = new Vector3(i, 2f, -700f) });
            }

            var writer = WriterPool.Retrieve();
            try
            {
                writer.Write(new PartyPositionsBroadcast { Entries = entries });
                var bytes = writer.GetArraySegment();
                Assert.That(bytes.Count, Is.EqualTo(1 + 3 * 29), "three members with the longest names");
                Assert.That(new Reader(bytes, null).Read<PartyPositionsBroadcast>().Entries, Is.EqualTo(entries));
                var cut = new ArraySegment<byte>(bytes.Array, bytes.Offset, bytes.Count - 1);
                Assert.That(new Reader(cut, null).Read<PartyPositionsBroadcast>().Entries, Is.Null);
            }
            finally
            {
                writer.Store();
            }
        }
    }
}
