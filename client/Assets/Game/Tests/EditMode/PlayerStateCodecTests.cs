using System;
using System.Collections.Generic;
using Game.Net;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// The remote-player state message layout (<see cref="PlayerStateCodec"/>, ADR 003 step S5): round trip of every
    /// field, entry sizes (11 bytes on level ground, at most 13), and corrupt or truncated input that must never read
    /// past the data. The FishNet serializer only adapts its writer and reader to this codec.
    /// </summary>
    public sealed class PlayerStateCodecTests
    {
        private struct ByteWriter : IStateByteWriter
        {
            public List<byte> Bytes;
            public void WriteByte(byte value) => Bytes.Add(value);
        }

        /// <summary>Reads at most <see cref="Length"/> bytes and fails the test on any read past them.</summary>
        private struct ByteReader : IStateByteReader
        {
            public byte[] Bytes;
            public int Length;
            public int Position;
            public int Remaining => Length - Position;

            public byte ReadByte()
            {
                if (Position >= Length)
                {
                    throw new AssertionException($"read past the end ({Length} bytes)");
                }

                return Bytes[Position++];
            }
        }

        private static byte[] Encode(uint tick, List<QuantizedPose> states)
        {
            var writer = new ByteWriter { Bytes = new List<byte>() };
            PlayerStateCodec.Write(ref writer, tick, states);
            return writer.Bytes.ToArray();
        }

        private static bool Decode(byte[] bytes, int length, List<QuantizedPose> states, out uint tick)
        {
            var reader = new ByteReader { Bytes = bytes, Length = length };
            return PlayerStateCodec.Read(ref reader, states, out tick);
        }

        private static QuantizedPose Entry(int id, Vector3 feet, float yaw, float pitch, PoseFlags flags) => new QuantizedPose
        {
            ObjectId = id,
            Feet = PoseQuantization.ToGrid(feet),
            Yaw = PoseQuantization.PackYaw(yaw),
            Pitch = PoseQuantization.PackPitch(pitch),
            Flags = flags,
        };

        private static List<QuantizedPose> RandomStates(int count, int seed)
        {
            var random = new System.Random(seed);
            var states = new List<QuantizedPose>();
            var centre = new Vector3(1200f, 35f, -800f);
            for (var i = 0; i < count; i++)
            {
                // Within +-120 m of each other: one message's offset range (TakeChunk keeps it so).
                var feet = centre + new Vector3((float)random.NextDouble() * 240f - 120f, (float)random.NextDouble() * 60f - 30f,
                    (float)random.NextDouble() * 240f - 120f);
                states.Add(new QuantizedPose
                {
                    ObjectId = random.Next(0, ushort.MaxValue),
                    Feet = PoseQuantization.ToGrid(feet),
                    Yaw = (ushort)random.Next(0, 0x10000),
                    Pitch = (byte)random.Next(0, 256),
                    Flags = (PoseFlags)random.Next(0, 256) & PoseFlags.Known,
                });
            }

            return states;
        }

        [Test]
        public void RoundTrip_KeepsEveryField()
        {
            var states = RandomStates(40, 3);
            var bytes = Encode(987654321u, states);
            var read = new List<QuantizedPose>();
            Assert.That(Decode(bytes, bytes.Length, read, out var tick), Is.True);
            Assert.That(tick, Is.EqualTo(987654321u));
            Assert.That(read.Count, Is.EqualTo(states.Count));
            for (var i = 0; i < states.Count; i++)
            {
                Assert.That(read[i].ObjectId, Is.EqualTo(states[i].ObjectId), $"entry {i}");
                Assert.That(read[i].Feet, Is.EqualTo(states[i].Feet), $"entry {i}");
                Assert.That(read[i].Yaw, Is.EqualTo(states[i].Yaw), $"entry {i}");
                Assert.That(read[i].Pitch, Is.EqualTo(states[i].Pitch), $"entry {i}");
                Assert.That(read[i].Flags, Is.EqualTo(states[i].Flags), $"entry {i}");
            }
        }

        [Test]
        public void RoundTrip_GivesTheSamplesTheServerRecords()
        {
            // What the client stores (decode, then dequantize) equals what the server records for the same state
            // (dequantize the entry it sent): bit for bit, every field.
            var flags = PoseFlagBits.Pack(Posture.Crouch, aiming: true, airborne: false, vaulting: false, sprinting: false);
            var sent = new List<QuantizedPose> { Entry(12, new Vector3(10.3f, 2.01f, -4.4f), 271.3f, 33.3f, flags) };
            var read = new List<QuantizedPose>();
            var bytes = Encode(77, sent);
            Decode(bytes, bytes.Length, read, out var tick);
            var client = PoseQuantization.Dequantize(tick, read[0]);
            var server = HitboxPose.FromSample(12, PoseQuantization.Dequantize(77, sent[0]));
            Assert.That(client.Feet, Is.EqualTo(server.Feet));
            Assert.That(client.Yaw, Is.EqualTo(server.Yaw));
            Assert.That(client.Pitch, Is.EqualTo(server.Pitch));
            Assert.That(client.Posture, Is.EqualTo(server.Posture));
            Assert.That(client.Posture, Is.EqualTo(Posture.Crouch));
            Assert.That(client.Aiming, Is.True);
            Assert.That(client.Pitch, Is.EqualTo(33.3f).Within(0.36f));
        }

        [Test]
        public void EntrySize_Is11BytesOnLevelGround_AtMost13()
        {
            var origin = Entry(1, new Vector3(50f, 3f, 50f), 0f, 0f, PoseFlags.None);
            var header = PlayerStateCodec.Size(1u, new List<QuantizedPose> { origin }) - PlayerStateCodec.MinEntryBytes;
            Assert.That(header, Is.LessThanOrEqualTo(PlayerStateCodec.MaxHeaderBytes));

            var level = new List<QuantizedPose> { origin, Entry(2, new Vector3(-30f, 3.4f, 80f), 10f, 5f, PoseFlags.Aiming) };
            Assert.That(PlayerStateCodec.Size(1u, level) - PlayerStateCodec.Size(1u, new List<QuantizedPose> { origin }),
                Is.EqualTo(PlayerStateCodec.MinEntryBytes), "11 bytes within +-0.49 m height");

            // The largest offsets in every axis (+-255 m) still fit the maximum, entry by entry.
            var single = PlayerStateCodec.Size(1u, new List<QuantizedPose> { origin });
            foreach (var dy in new[] { -255f, -3f, -0.5f, 0.6f, 255f })
            {
                var far = Entry(2, new Vector3(50f + 255f, 3f + dy, 50f - 255f), 359f, -90f, PoseFlags.Known);
                var size = PlayerStateCodec.Size(1u, new List<QuantizedPose> { origin, far }) - single;
                Assert.That(size, Is.InRange(PlayerStateCodec.MinEntryBytes, PlayerStateCodec.MaxEntryBytes), $"dy {dy}");
            }

            // Worst case: header and every entry at their maxima still fit header + n x MaxEntryBytes.
            var worst = new List<QuantizedPose>
            {
                new QuantizedPose { ObjectId = ushort.MaxValue, Feet = new Vector3Int(PoseQuantization.MaxGrid, -PoseQuantization.MaxGrid, PoseQuantization.MaxGrid) },
                new QuantizedPose { ObjectId = 1, Feet = new Vector3Int(PoseQuantization.MaxGrid - 32768, 0, PoseQuantization.MaxGrid - 32768) },
            };
            Assert.That(PlayerStateCodec.Size(uint.MaxValue, worst),
                Is.LessThanOrEqualTo(PlayerStateCodec.MaxHeaderBytes + worst.Count * PlayerStateCodec.MaxEntryBytes));
        }

        [Test]
        public void EmptyMessage_RoundTrips()
        {
            var bytes = Encode(5u, null);
            Assert.That(bytes.Length, Is.EqualTo(5), "tick + count");
            var read = new List<QuantizedPose> { default };
            Assert.That(Decode(bytes, bytes.Length, read, out var tick), Is.True);
            Assert.That(tick, Is.EqualTo(5u));
            Assert.That(read, Is.Empty, "the list is cleared");
        }

        [Test]
        public void CorruptCount_ReadsOnlyWhatIsThere()
        {
            // A message whose count says 1000 entries but carries 3: the guard cuts the count, nothing reads past the end.
            var states = RandomStates(3, 9);
            var bytes = Encode(42u, states);
            Assert.That(bytes[4], Is.EqualTo(3), "the count is the fifth byte");
            var corrupt = new List<byte>(bytes);
            corrupt.RemoveAt(4);
            corrupt.InsertRange(4, new byte[] { 0xE8, 0x07 }); // varint 1000
            var read = new List<QuantizedPose>();
            Assert.That(Decode(corrupt.ToArray(), corrupt.Count, read, out var tick), Is.False);
            Assert.That(tick, Is.EqualTo(42u));
            Assert.That(read.Count, Is.LessThanOrEqualTo(3));

            // A count beyond int range, and a varint that never ends.
            var huge = new List<byte>(bytes);
            huge.RemoveAt(4);
            huge.InsertRange(4, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x01 });
            Assert.That(Decode(huge.ToArray(), huge.Count, read, out _), Is.False);
            var endless = new byte[] { 1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF };
            Assert.That(Decode(endless, endless.Length, read, out _), Is.False);
            Assert.That(read, Is.Empty);
        }

        [Test]
        public void TruncatedMessage_NeverReadsPastTheEnd_AndKeepsWholeEntries()
        {
            var states = RandomStates(6, 21);
            var bytes = Encode(7u, states);
            var read = new List<QuantizedPose>();
            for (var length = 0; length < bytes.Length; length++)
            {
                Assert.DoesNotThrow(() => Decode(bytes, length, read, out _), $"cut at {length} of {bytes.Length}");
                Assert.That(read.Count, Is.LessThan(states.Count), $"cut at {length}");
                for (var i = 0; i < read.Count; i++)
                {
                    Assert.That(read[i].Feet, Is.EqualTo(states[i].Feet), $"cut at {length}, entry {i}");
                    Assert.That(read[i].Flags, Is.EqualTo(states[i].Flags), $"cut at {length}, entry {i}");
                }
            }

            Assert.That(Decode(bytes, bytes.Length, read, out _), Is.True);
            Assert.That(read.Count, Is.EqualTo(states.Count));
        }

        [Test]
        public void EveryFlagBit_IsSentAndRead_FiredAndReloadingIncluded()
        {
            // ADR 005 W11: bit 6 = fired this tick, bit 7 = reloading; since then no bit is spare (Known = 0xFF).
            Assert.That((byte)PoseFlags.Known, Is.EqualTo(0xFF));
            Assert.That((byte)PoseFlags.Fired, Is.EqualTo(64));
            Assert.That((byte)PoseFlags.Reloading, Is.EqualTo(128));
            foreach (var flags in new[] { PoseFlags.Fired, PoseFlags.Reloading, PoseFlags.Fired | PoseFlags.Reloading | PoseFlags.Aiming, (PoseFlags)0xFF })
            {
                var sent = new List<QuantizedPose> { new QuantizedPose { ObjectId = 3, Flags = flags } };
                var bytes = Encode(1u, sent);
                Assert.That(bytes[bytes.Length - 1], Is.EqualTo((byte)flags), "written");
                var read = new List<QuantizedPose>();
                Assert.That(Decode(bytes, bytes.Length, read, out _), Is.True);
                Assert.That(read[0].Flags, Is.EqualTo(flags), "read");
                Assert.That(PoseQuantization.Dequantize(1u, read[0]).Flags, Is.EqualTo(flags), "dequantized");
            }
        }

        [Test]
        public void Quantize_SetsFired_OnlyWhenAsked_AndReloading_FromTheWeaponPhase()
        {
            var state = new MotorState { Grounded = true, Armed = true };
            Assert.That(PoseQuantization.Quantize(1, state).Flags & (PoseFlags.Fired | PoseFlags.Reloading), Is.EqualTo(PoseFlags.None));
            Assert.That(PoseFlagBits.Has(PoseQuantization.Quantize(1, state, fired: true).Flags, PoseFlags.Fired), Is.True);
            state.Weapon.Phase = Game.Net.Combat.WeaponPhase.Reloading;
            var reloading = PoseQuantization.Quantize(1, state);
            Assert.That(PoseFlagBits.Has(reloading.Flags, PoseFlags.Reloading), Is.True);
            Assert.That(PoseQuantization.Dequantize(5u, reloading).Reloading, Is.True);
            state.Armed = false; // an unarmed state never shows a reload
            Assert.That(PoseFlagBits.Has(PoseQuantization.Quantize(1, state).Flags, PoseFlags.Reloading), Is.False);
        }

        [Test]
        public void FiredFlag_IsADiscreteField_ThatPicksOneSideOfABlend()
        {
            var a = new PoseSample { Tick = 10, Flags = PoseFlags.Fired };
            var b = new PoseSample { Tick = 11, Flags = PoseFlags.None };
            Assert.That(PoseInterpolation.Sample(a, b, 0.25f).Fired, Is.True);
            Assert.That(PoseInterpolation.Sample(a, b, 0.75f).Fired, Is.False);
        }

        [Test]
        public void OffsetsBeyondTheRange_AreClamped_NotWrapped()
        {
            // TakeChunk never sends these together; if it ever did, the far entry is clamped to the edge of the range.
            var sent = new List<QuantizedPose>
            {
                new QuantizedPose { ObjectId = 1, Feet = Vector3Int.zero },
                new QuantizedPose { ObjectId = 2, Feet = new Vector3Int(100000, -100000, 40000) },
            };
            var bytes = Encode(1u, sent);
            var read = new List<QuantizedPose>();
            Decode(bytes, bytes.Length, read, out _);
            Assert.That(read[1].Feet, Is.EqualTo(new Vector3Int(short.MaxValue, short.MinValue, short.MaxValue)));
            Assert.That(Math.Abs(read[1].Feet.x), Is.LessThan(100000));
        }
    }
}
