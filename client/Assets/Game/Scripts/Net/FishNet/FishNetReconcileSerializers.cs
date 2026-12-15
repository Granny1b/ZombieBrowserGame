using System;
using System.Text;
using FishNet.Serializing;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Net.FishNet
{
    /// <summary>
    /// Custom FishNet serializer for the owner's reconcile (<see cref="FishNetPredictedMotor.ReconcileData"/>): the byte
    /// layout is <see cref="MotorStateCodec"/> (library-free, lossless, covered by EditMode tests); this class only adapts
    /// FishNet's writer and reader to it (ADR 003, "Other messages", step S13).
    /// <para>
    /// FishNet's codegen registers <c>Write*</c>/<c>Read*</c> extension methods of a top-level static class in the same
    /// assembly as the type's serializer (<c>CustomSerializerProcessor</c>), replacing the generated one, and every
    /// reconcile path goes through <c>GenericWriter&lt;T&gt;</c>/<c>GenericReader&lt;T&gt;</c>: the server's
    /// <c>WriteReconcile</c>, the client's <c>ReadReconcile</c>, and the owner's local reconcile history
    /// (<c>LocalReconcile.Initialize</c> writes its predicted state, <c>Reconcile_Reader_Local</c> reads it back).
    /// <see cref="Verify"/> checks at run time that this serializer is the registered one and produces the codec's bytes.
    /// The reconcile tick is not part of the data: FishNet takes it from the packet (<c>SetTick</c>).
    /// </para>
    /// </summary>
    public static class FishNetReconcileSerializers
    {
        private struct ByteWriter : IStateByteWriter
        {
            public Writer Writer;
            public void WriteByte(byte value) => Writer.WriteUInt8Unpacked(value);
        }

        private struct ByteReader : IStateByteReader
        {
            public Reader Reader;
            public int Remaining => Reader.Remaining;
            public byte ReadByte() => Reader.ReadUInt8Unpacked();
        }

        public static void WriteReconcileData(this Writer writer, FishNetPredictedMotor.ReconcileData value)
        {
            var adapter = new ByteWriter { Writer = writer };
            MotorStateCodec.Write(ref adapter, value.State);
        }

        /// <summary>
        /// A corrupt reconcile comes back marked (<see cref="FishNetPredictedMotor.ReconcileData.Corrupt"/>), consumed to the
        /// size its flag byte implies; the motor resets to its own predicted state of that tick instead.
        /// </summary>
        public static FishNetPredictedMotor.ReconcileData ReadReconcileData(this Reader reader)
        {
            var adapter = new ByteReader { Reader = reader };
            var ok = MotorStateCodec.Read(ref adapter, out var state);
            return new FishNetPredictedMotor.ReconcileData(state, corrupt: !ok);
        }

        /// <summary>
        /// True when FishNet's registered reconcile writer and reader are this class's (not a generated field-by-field
        /// serializer) and a set of sample states (at rest, running, airborne, mid-vault, odd floats) goes through
        /// FishNet's generic <c>Writer.Write</c>/<c>Reader.Read</c> as exactly <see cref="MotorStateCodec"/>'s bytes and
        /// back bit for bit. <paramref name="report"/> says what was found (sizes per sample, or what failed). Called once
        /// per process when the first player spawns (logged) and by the FishNet EditMode tests.
        /// </summary>
        public static bool Verify(out string report)
        {
            var text = new StringBuilder();
            var ok = true;
            var write = GenericWriter<FishNetPredictedMotor.ReconcileData>.Write;
            var read = GenericReader<FishNetPredictedMotor.ReconcileData>.Read;
            if (write == null || write.Method.DeclaringType != typeof(FishNetReconcileSerializers))
            {
                ok = false;
                text.Append("writer is ").Append(write == null ? "missing" : write.Method.DeclaringType + "." + write.Method.Name).Append("; ");
            }

            if (read == null || read.Method.DeclaringType != typeof(FishNetReconcileSerializers))
            {
                ok = false;
                text.Append("reader is ").Append(read == null ? "missing" : read.Method.DeclaringType + "." + read.Method.Name).Append("; ");
            }

            if (!ok)
            {
                report = text.ToString();
                return false;
            }

            text.Append("MotorStateCodec via FishNet:");
            foreach (var (name, state) in Samples())
            {
                var writer = WriterPool.Retrieve();
                try
                {
                    writer.Write(new FishNetPredictedMotor.ReconcileData(state));
                    var segment = writer.GetArraySegment();
                    var expected = new CodecBytes(MotorStateCodec.MaxBytes);
                    MotorStateCodec.Write(ref expected, state);
                    var same = segment.Count == expected.Count;
                    for (var i = 0; same && i < segment.Count; i++)
                    {
                        same = segment.Array[segment.Offset + i] == expected.Bytes[i];
                    }

                    var reader = new Reader(segment, null);
                    var back = reader.Read<FishNetPredictedMotor.ReconcileData>();
                    var exact = !back.Corrupt && reader.Remaining == 0 && BitIdentical(back.State, state);
                    text.Append(' ').Append(name).Append(' ').Append(segment.Count).Append(" B");
                    if (!same || !exact)
                    {
                        ok = false;
                        text.Append(same ? " (round trip differs)" : $" (codec writes {expected.Count} B)");
                    }
                }
                finally
                {
                    WriterPool.Store(writer);
                }
            }

            text.Append($"; was {MotorStateCodec.AutoSerializedBytes} B auto-serialized");
            report = text.ToString();
            return ok;
        }

        /// <summary>Every field compared by its bits (NaN, -0 included).</summary>
        public static bool BitIdentical(in MotorState a, in MotorState b) =>
            Same(a.Position, b.Position) && Same(a.Yaw, b.Yaw) && Same(a.VerticalVelocity, b.VerticalVelocity) &&
            a.Grounded == b.Grounded && Same(a.HorizontalVelocity.x, b.HorizontalVelocity.x) &&
            Same(a.HorizontalVelocity.y, b.HorizontalVelocity.y) && Same(a.Pitch, b.Pitch) && a.Posture == b.Posture &&
            a.PostureTicks == b.PostureTicks && a.Aiming == b.Aiming && a.Sprinting == b.Sprinting &&
            a.Stamina == b.Stamina && a.RegenDelayTicks == b.RegenDelayTicks && a.VaultTicksLeft == b.VaultTicksLeft &&
            Same(a.VaultStart, b.VaultStart) && Same(a.VaultEnd, b.VaultEnd) && Same(a.VaultArcHeight, b.VaultArcHeight) &&
            Same(a.VaultRise, b.VaultRise) && a.Armed == b.Armed && (!a.Armed || a.Weapon.Equals(b.Weapon));

        private static bool Same(float a, float b) => MotorStateCodec.Bits(a) == MotorStateCodec.Bits(b);
        private static bool Same(Vector3 a, Vector3 b) => Same(a.x, b.x) && Same(a.y, b.y) && Same(a.z, b.z);

        private static (string, MotorState)[] Samples() => new[]
        {
            ("rest", new MotorState { Position = new Vector3(3.25f, 0.08f, -12.5f), Yaw = 91.5f, Grounded = true, Stamina = 10000 }),
            ("run", new MotorState
            {
                Position = new Vector3(-40.1f, 1.2f, 7.7f), Yaw = 359.9f, Grounded = true,
                HorizontalVelocity = new Vector2(3.1f, -3.2f), Pitch = 12.3f, PostureTicks = 255, Sprinting = true,
                Stamina = 4350, RegenDelayTicks = 30,
            }),
            ("air", new MotorState
            {
                Position = new Vector3(1f, 2.5f, 3f), Yaw = 10f, VerticalVelocity = -3.75f,
                HorizontalVelocity = new Vector2(-0f, 4.5f), Pitch = -59.9f, Posture = Posture.Crouch, Aiming = true,
                Stamina = 9000, RegenDelayTicks = 12,
            }),
            ("vault", new MotorState
            {
                Position = new Vector3(5f, 0.9f, 32f), Yaw = 90f, HorizontalVelocity = new Vector2(4.5f, 0f),
                Pitch = 5f, PostureTicks = 40, Stamina = 8000, RegenDelayTicks = 30, VaultTicksLeft = 7,
                VaultStart = new Vector3(4.2f, 0f, 32f), VaultEnd = new Vector3(6.3f, 0f, 32f), VaultArcHeight = 1.15f,
                VaultRise = 0.35f,
            }),
            ("odd", new MotorState
            {
                Position = new Vector3(float.NaN, float.PositiveInfinity, -0f), Yaw = float.NegativeInfinity,
                VerticalVelocity = -0f, HorizontalVelocity = new Vector2(float.Epsilon, -float.MaxValue),
                Pitch = MotorStateCodec.FromBits(0x7FC00001u), Posture = Posture.Prone, Stamina = ushort.MaxValue,
                RegenDelayTicks = byte.MaxValue, VaultTicksLeft = byte.MaxValue, VaultArcHeight = float.NaN,
                VaultRise = -0f, Armed = true,
                Weapon = new WeaponState
                {
                    Slot = 3, Mode = FireMode.Burst, Phase = WeaponPhase.Swing, Magazine = 255, SeenTriggerSeq = 3,
                    SeenReloadSeq = 3, PhaseTicks = 255, Credit = ushort.MaxValue, SprayIndex = 255, RecoverySub = 63,
                    Stage = 3,
                },
            }),
            // ADR 005 round 1: armed idle on the ground (36 B) and firing (41 B).
            ("armed", new MotorState
            {
                Position = new Vector3(3.25f, 0.08f, -12.5f), Yaw = 91.5f, Grounded = true, Stamina = 10000, Armed = true,
                Weapon = new WeaponState
                {
                    Slot = 0, Mode = FireMode.Auto, Magazine = 30, Credit = WeaponState.RestCredit,
                },
            }),
            ("firing", new MotorState
            {
                Position = new Vector3(-40.1f, 1.2f, 7.7f), Yaw = 359.9f, Grounded = true,
                HorizontalVelocity = new Vector2(1.1f, -1.2f), Pitch = 2.3f, Aiming = true, Stamina = 4350, Armed = true,
                Weapon = new WeaponState
                {
                    Slot = 1, Mode = FireMode.Auto, Magazine = 17, SeenTriggerSeq = 2, SeenReloadSeq = 1,
                    Credit = 1230, SprayIndex = 13, RecoverySub = 4,
                },
            }),
        };

        private struct CodecBytes : IStateByteWriter
        {
            public readonly byte[] Bytes;
            public int Count;

            public CodecBytes(int capacity)
            {
                Bytes = new byte[capacity];
                Count = 0;
            }

            public void WriteByte(byte value) => Bytes[Count++] = value;
        }
    }
}
