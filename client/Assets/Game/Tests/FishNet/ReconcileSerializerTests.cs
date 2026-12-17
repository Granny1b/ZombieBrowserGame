using System;
using System.Reflection;
using Game.Net.FishNet;
using NUnit.Framework;

namespace Game.Net.FishNet.Tests
{
    /// <summary>
    /// ADR 003 step S13: FishNet's codegen picked up <see cref="FishNetReconcileSerializers"/> for the reconcile, so the
    /// reconcile is <see cref="MotorStateCodec"/>'s bytes. In a player, FishNet registers the serializers of each
    /// assembly from its generated <c>GeneratedWriters___Internal.InitializeOnce</c> (RuntimeInitializeOnLoadMethod);
    /// EditMode does not run those, so the test calls the adapter assembly's ones the same way and then runs the check
    /// the game logs at start-up (<see cref="FishNetReconcileSerializers.Verify"/>): the registered writer and reader are
    /// ours (not a generated field-by-field one), FishNet's generic Write/Read of sample states give exactly the codec's
    /// bytes and the same state bit for bit. Lives in its own assembly, because only <c>Game.Net.FishNet*</c> assemblies
    /// may reference FishNet (<c>AsmdefRulesTests</c>).
    /// </summary>
    public sealed class ReconcileSerializerTests
    {
        private static void RunGeneratedInitializer(string typeName)
        {
            var type = typeof(FishNetPredictedMotor).Assembly.GetType("FishNet.Serializing.Generated." + typeName);
            Assert.That(type, Is.Not.Null, $"{typeName} was generated in Game.Net.FishNet (FishNet codegen ran)");
            var initialize = type.GetMethod("InitializeOnce", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.That(initialize, Is.Not.Null, $"{typeName}.InitializeOnce");
            initialize.Invoke(null, Array.Empty<object>());
        }

        [Test]
        public void CodegenRegistersTheCustomSerializer_AndFishNetWritesTheCodecBytes()
        {
            RunGeneratedInitializer("GeneratedWriters___Internal");
            RunGeneratedInitializer("GeneratedReaders___Internal");

            var ok = FishNetReconcileSerializers.Verify(out var report);
            TestContext.WriteLine(report);
            Assert.That(ok, Is.True, report);
            Assert.That(report, Does.Contain("rest 33 B").And.Contain("run 33 B").And.Contain("air 37 B")
                .And.Contain("vault 66 B").And.Contain("odd 78 B").And.Contain("armed 36 B").And.Contain("firing 41 B"));
        }

        [Test]
        public void TheSlimFireRequest_Is12Bytes_ThroughFishNet()
        {
            // ADR 005 W2: the ServerRpc argument goes through FishNetFireSerializers (FireRequestCodec's 12 bytes), not a
            // generated writer that would pack the uints as varints.
            RunGeneratedInitializer("GeneratedWriters___Internal");
            RunGeneratedInitializer("GeneratedReaders___Internal");
            Assert.That(global::FishNet.Serializing.GenericWriter<FireRequestWire>.Write.Method.DeclaringType,
                Is.EqualTo(typeof(FishNetFireSerializers)));
            Assert.That(global::FishNet.Serializing.GenericReader<FireRequestWire>.Read.Method.DeclaringType,
                Is.EqualTo(typeof(FishNetFireSerializers)));

            var wire = new FireRequestWire
            {
                InputTick = 0xDEADBEEFu, DirectionU = 1234, DirectionV = 65000, ViewTickLow = 4321, Alpha = 200, Kind = 2,
            };
            var writer = global::FishNet.Serializing.WriterPool.Retrieve();
            try
            {
                writer.Write(wire);
                var segment = writer.GetArraySegment();
                Assert.That(segment.Count, Is.EqualTo(FireRequestCodec.Bytes).And.EqualTo(12));
                var reader = new global::FishNet.Serializing.Reader(segment, null);
                var back = reader.Read<FireRequestWire>();
                Assert.That(reader.Remaining, Is.Zero);
                Assert.That(back.InputTick, Is.EqualTo(wire.InputTick));
                Assert.That(back.DirectionU, Is.EqualTo(wire.DirectionU));
                Assert.That(back.DirectionV, Is.EqualTo(wire.DirectionV));
                Assert.That(back.ViewTickLow, Is.EqualTo(wire.ViewTickLow));
                Assert.That(back.Alpha, Is.EqualTo(wire.Alpha));
                Assert.That(back.Kind, Is.EqualTo(wire.Kind));
            }
            finally
            {
                global::FishNet.Serializing.WriterPool.Store(writer);
            }
        }

        [Test]
        public void TheRoster_GoesThroughItsOwnCodec_AndBrokenBytesAreNull()
        {
            RunGeneratedInitializer("GeneratedWriters___Internal");
            RunGeneratedInitializer("GeneratedReaders___Internal");
            var writer = global::FishNet.Serializing.WriterPool.Retrieve();
            try
            {
                var entries = new System.Collections.Generic.List<RosterEntry>
                {
                    new RosterEntry { ClientId = 3, Name = "Asa", Flags = RosterFlags.Together },
                    new RosterEntry { ClientId = 4, Name = string.Empty, Flags = RosterFlags.Gone },
                };
                writer.Write(new RosterBroadcast { Entries = entries });
                var segment = writer.GetArraySegment();
                Assert.That(segment.Count, Is.EqualTo(2 + 7 + 3), "the codec's bytes, not a generated writer's");
                var reader = new global::FishNet.Serializing.Reader(segment, null);
                Assert.That(reader.Read<RosterBroadcast>().Entries, Is.EqualTo(entries));
                Assert.That(reader.Remaining, Is.Zero);

                var broken = new global::FishNet.Serializing.Reader(new ArraySegment<byte>(segment.Array, segment.Offset, 5), null);
                Assert.That(broken.Read<RosterBroadcast>().Entries, Is.Null);
            }
            finally
            {
                global::FishNet.Serializing.WriterPool.Store(writer);
            }
        }

        [Test]
        public void ACorruptReconcile_IsMarked_NotApplied()
        {
            RunGeneratedInitializer("GeneratedReaders___Internal");
            var bytes = new byte[] { 0x30 }; // posture 3 (the reserved bit became the weapon flag in ADR 005 round 1)
            var reader = new global::FishNet.Serializing.Reader(new ArraySegment<byte>(bytes), null);
            var data = reader.Read<FishNetPredictedMotor.ReconcileData>();
            Assert.That(data.Corrupt, Is.True);

            var truncated = new global::FishNet.Serializing.Reader(new ArraySegment<byte>(new byte[] { 0x41, 0, 0 }), null);
            Assert.That(truncated.Read<FishNetPredictedMotor.ReconcileData>().Corrupt, Is.True);
            Assert.That(truncated.Remaining, Is.EqualTo(0), "consumed to the end of the data, never past it");

            // Review round 4: a rejected reconcile is still read to the size its flag byte implies, so whatever follows
            // it in the packet is not parsed as part of it (or it as further messages).
            var followed = new byte[MotorStateCodec.MinBytes + 4 + 7];
            followed[0] = 0x30; // posture 3, vertical velocity present: 37 B implied
            var rest = new global::FishNet.Serializing.Reader(new ArraySegment<byte>(followed), null);
            Assert.That(rest.Read<FishNetPredictedMotor.ReconcileData>().Corrupt, Is.True);
            Assert.That(rest.Remaining, Is.EqualTo(7));
        }
    }
}
