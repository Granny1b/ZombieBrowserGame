using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using Game.Player;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// The owner's reconcile layout (<see cref="MotorStateCodec"/>, ADR 003 step S13): lossless round trip of every field
    /// (raw float bits, with and without the vault block, NaN, infinities, -0), the sizes (33/37/62/66 B vs 69 B
    /// auto-serialized; armed +3 B, +8 B with the weapon timers, ADR 005 round 1: 36 B idle and 41 B firing on the
    /// ground), truncation at every length, the invalid patterns (posture 3, weapon spare bits, fire mode 3), which never
    /// read past the data. The FishNet serializer only adapts its writer and reader to this codec (checked by the FishNet tests).
    /// </summary>
    public sealed class MotorStateCodecTests
    {
        private const float Dt = NetworkTimings.ServerTickInterval;
        private static readonly PlayerMotorSettings Settings = PlayerMotorSettings.Default;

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

        internal static byte[] Encode(in MotorState state)
        {
            var writer = new ByteWriter { Bytes = new List<byte>() };
            MotorStateCodec.Write(ref writer, state);
            return writer.Bytes.ToArray();
        }

        private static bool Decode(byte[] bytes, int length, out MotorState state, out int read)
        {
            var reader = new ByteReader { Bytes = bytes, Length = length };
            var ok = MotorStateCodec.Read(ref reader, out state);
            read = reader.Position;
            return ok;
        }

        /// <summary>What the owner is reset to when the server sends <paramref name="state"/>: encoded and decoded.</summary>
        internal static MotorState RoundTrip(in MotorState state)
        {
            var bytes = Encode(state);
            Assert.That(Decode(bytes, bytes.Length, out var back, out var read), Is.True, "decodes");
            Assert.That(read, Is.EqualTo(bytes.Length), "reads exactly what was written");
            return back;
        }

        /// <summary>Every field by its bits (float.Equals treats -0 and +0 as equal and every NaN as equal).</summary>
        internal static void AssertBitwise(in MotorState actual, in MotorState expected, string at)
        {
            Assert.That(Bits(actual), Is.EqualTo(Bits(expected)), at);
        }

        private static string Bits(in MotorState s) =>
            $"pos {B(s.Position)} yaw {B(s.Yaw)} vv {B(s.VerticalVelocity)} grounded {s.Grounded} " +
            $"hv {B(s.HorizontalVelocity.x)},{B(s.HorizontalVelocity.y)} pitch {B(s.Pitch)} posture {(int)s.Posture} " +
            $"pt {s.PostureTicks} aim {s.Aiming} sprint {s.Sprinting} stamina {s.Stamina} regen {s.RegenDelayTicks} " +
            $"vault {s.VaultTicksLeft} {B(s.VaultStart)} {B(s.VaultEnd)} {B(s.VaultArcHeight)} {B(s.VaultRise)} " +
            $"armed {s.Armed} {(s.Armed ? s.Weapon.ToString() : "-")}";

        private static string B(float f) => MotorStateCodec.Bits(f).ToString("X8");
        private static string B(Vector3 v) => $"{B(v.x)},{B(v.y)},{B(v.z)}";

        private static MotorState Running() => new MotorState
        {
            Position = new Vector3(-123.456f, 7.89f, 1024.125f),
            Yaw = 271.3f,
            Grounded = true,
            HorizontalVelocity = new Vector2(-3.3f, 2.9f),
            Pitch = -12.75f,
            Posture = Posture.Crouch,
            PostureTicks = 17,
            Aiming = true,
            Stamina = 4321,
            RegenDelayTicks = 29,
        };

        private static MotorState Vaulting() => new MotorState
        {
            Position = new Vector3(4.6f, 1.1f, 32f),
            Yaw = 90f,
            VerticalVelocity = 0f,
            HorizontalVelocity = new Vector2(4.5f, 0f),
            Pitch = 3f,
            PostureTicks = 255,
            Sprinting = true,
            Stamina = 7000,
            RegenDelayTicks = 30,
            VaultTicksLeft = 5,
            VaultStart = new Vector3(4.2f, 0f, 32f),
            VaultEnd = new Vector3(5.85f, 0f, 32f),
            VaultArcHeight = 1.15f,
            VaultRise = 0.25f,
        };

        [Test]
        public void RoundTrip_EveryField_WithAndWithoutVault()
        {
            var running = Running();
            AssertBitwise(RoundTrip(running), running, "running crouched, aiming");

            var airborne = running;
            airborne.Grounded = false;
            airborne.VerticalVelocity = -4.25f;
            airborne.Aiming = false;
            airborne.Sprinting = true;
            airborne.Posture = Posture.Stand;
            AssertBitwise(RoundTrip(airborne), airborne, "airborne, sprinting");

            var vaulting = Vaulting();
            AssertBitwise(RoundTrip(vaulting), vaulting, "mid-vault");
            vaulting.VaultTicksLeft = byte.MaxValue;
            vaulting.VerticalVelocity = 1e-30f;
            AssertBitwise(RoundTrip(vaulting), vaulting, "vault ticks 255, tiny vertical velocity");

            var prone = running;
            prone.Posture = Posture.Prone;
            AssertBitwise(RoundTrip(prone), prone, "the reserved Prone round-trips too");

            var extremes = new MotorState
            {
                Position = new Vector3(float.MaxValue, -float.MaxValue, float.Epsilon),
                Yaw = -float.Epsilon,
                VerticalVelocity = float.MinValue,
                Grounded = true,
                HorizontalVelocity = new Vector2(1e-45f, -1e-38f),
                Pitch = 89.99999f,
                PostureTicks = byte.MaxValue,
                Aiming = true,
                Sprinting = true,
                Stamina = ushort.MaxValue,
                RegenDelayTicks = byte.MaxValue,
            };
            AssertBitwise(RoundTrip(extremes), extremes, "extremes and denormals");
            AssertBitwise(RoundTrip(default), default, "default");
        }

        [Test]
        public void NonFiniteAndNegativeZero_RoundTripBitForBit_SoStepAndSanitizeSeeTheServersValues()
        {
            // The codec never changes a value: whatever the server holds, the owner is reset to (Sanitize keeps NaN out of
            // the yaw and pitch from input; if a non-finite value ever reached the state, both sides would continue from
            // the same bits). -0 is not +0 for the omitted vertical velocity: it is sent explicitly.
            var odd = new MotorState
            {
                Position = new Vector3(float.NaN, float.PositiveInfinity, -0f),
                Yaw = float.NaN,
                VerticalVelocity = -0f,
                HorizontalVelocity = new Vector2(float.NegativeInfinity, -0f),
                Pitch = MotorStateCodec.FromBits(0xFFC01234u), // a negative quiet NaN with a payload
                Grounded = true,
                Stamina = 10000,
                VaultTicksLeft = 3,
                VaultStart = new Vector3(-0f, float.NaN, 1f),
                VaultEnd = new Vector3(float.PositiveInfinity, 0f, -0f),
                VaultArcHeight = MotorStateCodec.FromBits(0x7FC0BEEFu),
                VaultRise = -0f,
                Armed = true,
                Weapon = Firing(),
            };
            var back = RoundTrip(odd);
            AssertBitwise(back, odd, "non-finite");
            Assert.That(MotorStateCodec.FlagsOf(odd) & MotorStateCodec.Flags.NoVerticalVelocity, Is.EqualTo(MotorStateCodec.Flags.None), "-0 is sent");
            Assert.That(Encode(odd).Length, Is.EqualTo(MotorStateCodec.MaxBytes));

            // A step from the decoded state is the step from the server's (Sanitize falls back to state yaw/pitch alike).
            var settled = new MotorState { Position = Vector3.zero, Yaw = float.NaN, Pitch = float.NaN, Grounded = true, Stamina = 10000 };
            var input = new PlayerInput { Move = Vector2.up, Yaw = float.NaN, Pitch = float.PositiveInfinity };
            AssertBitwise(PlayerMotorSimulation.Step(RoundTrip(settled), input, Dt, Settings, null),
                PlayerMotorSimulation.Step(settled, input, Dt, Settings, null), "step after the round trip");
        }

        [Test]
        public void Sizes_33OnTheGround_37InTheAir_66To70Vaulting_Versus69AutoSerialized()
        {
            Assert.That(MotorStateCodec.MinBytes, Is.EqualTo(33));
            Assert.That(MotorStateCodec.MaxBytes, Is.EqualTo(78), "armed, firing, in the air during a vault");
            Assert.That(MotorStateCodec.VaultBlockBytes, Is.EqualTo(33));

            var grounded = PlayerMotorSimulation.Spawn(new Vector3(1f, 0f, 1f), 45f, Settings);
            Assert.That(Encode(grounded).Length, Is.EqualTo(33).And.EqualTo(MotorStateCodec.Size(grounded)), "spawned / standing");

            var walking = PlayerMotorSimulation.Step(grounded, new PlayerInput { Move = Vector2.up, Yaw = 45f }, Dt, Settings, null);
            Assert.That(walking.Grounded, Is.True);
            Assert.That(MotorStateCodec.Bits(walking.VerticalVelocity), Is.EqualTo(0u), "the simulation stores +0 on the ground");
            Assert.That(Encode(walking).Length, Is.EqualTo(33).And.EqualTo(MotorStateCodec.Size(walking)), "walking on the ground");

            var jumping = PlayerMotorSimulation.Step(walking, new PlayerInput { Move = Vector2.up, Yaw = 45f, Buttons = PlayerButtons.Jump }, Dt, Settings, null);
            Assert.That(jumping.Grounded, Is.False);
            Assert.That(Encode(jumping).Length, Is.EqualTo(37).And.EqualTo(MotorStateCodec.Size(jumping)), "in the air");

            var vaulting = Vaulting();
            Assert.That(Encode(vaulting).Length, Is.EqualTo(66).And.EqualTo(MotorStateCodec.Size(vaulting)), "vaulting (vertical velocity 0)");
            vaulting.VerticalVelocity = 1f;
            Assert.That(Encode(vaulting).Length, Is.EqualTo(70).And.EqualTo(MotorStateCodec.Size(vaulting)));

            Assert.That(MotorStateCodec.AutoSerializedBytes - Encode(walking).Length, Is.EqualTo(36), "saved per reconcile on the ground");

            // ADR 005 round 1 (the R1 gate): 36 B idle on the ground, at most 41 B firing on the ground.
            var armed = Armed(grounded, Idle());
            Assert.That(Encode(armed).Length, Is.EqualTo(36).And.EqualTo(MotorStateCodec.Size(armed)), "armed idle");
            var firing = Armed(walking, Firing());
            Assert.That(Encode(firing).Length, Is.EqualTo(41).And.EqualTo(MotorStateCodec.Size(firing)), "armed firing");
            Assert.That(Encode(Armed(jumping, Idle())).Length, Is.EqualTo(40), "armed idle in the air");
            Assert.That(Encode(Armed(jumping, Firing())).Length, Is.EqualTo(45), "armed firing in the air");
            Assert.That(Encode(Armed(Vaulting(), Idle())).Length, Is.EqualTo(69), "armed vaulting");
            Assert.That(Encode(Armed(Vaulting(), Firing())).Length, Is.EqualTo(74), "armed vaulting, timers running");
        }

        private static WeaponState Idle() => new WeaponState
        {
            Slot = 0, Mode = FireMode.Auto, Magazine = 30, SeenTriggerSeq = 1, SeenReloadSeq = 2,
            Credit = WeaponState.RestCredit,
        };

        private static WeaponState Firing() => new WeaponState
        {
            Slot = 1, Mode = FireMode.Auto, Magazine = 19, SeenTriggerSeq = 3, Credit = 1234, SprayIndex = 11,
            RecoverySub = 29, Stage = 0,
        };

        private static MotorState Armed(MotorState state, in WeaponState weapon)
        {
            state.Armed = true;
            state.Weapon = weapon;
            return state;
        }

        [Test]
        public void WeaponBlock_RoundTripsEveryField_AndOmitsTheTimersOnlyAtRest()
        {
            var phases = new[] { WeaponPhase.Ready, WeaponPhase.Reloading, WeaponPhase.Switching, WeaponPhase.Swing };
            var modes = new[] { FireMode.Semi, FireMode.Burst, FireMode.Auto };
            foreach (var phase in phases)
            foreach (var mode in modes)
            for (var slot = 0; slot < 4; slot++)
            {
                var weapon = new WeaponState
                {
                    Slot = (byte)slot, Mode = mode, Phase = phase, Magazine = (byte)(slot * 77), SeenTriggerSeq = (byte)slot,
                    SeenReloadSeq = (byte)(3 - slot), PhaseTicks = (byte)(slot * 60), Credit = (ushort)(slot * 20000),
                    SprayIndex = (byte)(255 - slot), RecoverySub = (byte)(slot * 20), Stage = (byte)(3 - slot),
                };
                var state = Armed(Running(), weapon);
                AssertBitwise(RoundTrip(state), state, $"{phase} {mode} slot {slot}");
                var atRest = Armed(Running(), new WeaponState
                {
                    Slot = (byte)slot, Mode = mode, Phase = phase, Magazine = 255, SeenTriggerSeq = 3, SeenReloadSeq = 3,
                    Credit = WeaponState.RestCredit,
                });
                Assert.That(Encode(atRest).Length, Is.EqualTo(Encode(Running()).Length + MotorStateCodec.WeaponCoreBytes));
                AssertBitwise(RoundTrip(atRest), atRest, "at rest: the reader restores the rest values");
            }

            // Any single timer field off its rest value sends the timer block (credit 0 is not rest: 1800 is).
            var core = Encode(Running()).Length + MotorStateCodec.WeaponCoreBytes;
            foreach (var tweak in new System.Func<WeaponState, WeaponState>[]
                     {
                         w => { w.Credit = 0; return w; }, w => { w.Credit = 1801; return w; },
                         w => { w.PhaseTicks = 1; return w; }, w => { w.SprayIndex = 1; return w; },
                         w => { w.RecoverySub = 1; return w; }, w => { w.Stage = 1; return w; },
                     })
            {
                var state = Armed(Running(), tweak(Idle()));
                Assert.That(Encode(state).Length, Is.EqualTo(core + MotorStateCodec.WeaponTimerBytes), state.Weapon.ToString());
                AssertBitwise(RoundTrip(state), state, state.Weapon.ToString());
            }

            // Layout: after the vault block (none here), B0 = slot | mode << 2 | phase << 4 | timers << 6.
            var bytes = Encode(Armed(Running(), Firing()));
            var at = Encode(Running()).Length;
            Assert.That(bytes[0] & 0x80, Is.EqualTo(0x80), "flag bit 7 = weapon block");
            Assert.That(bytes[at], Is.EqualTo(1 | 2 << 2 | 0 << 4 | 1 << 6));
            Assert.That(bytes[at + 1], Is.EqualTo(19), "magazine");
            Assert.That(bytes[at + 2], Is.EqualTo(3), "seen counters");
            Assert.That(bytes[at + 3], Is.EqualTo(0), "phase ticks");
            Assert.That(bytes[at + 4] | bytes[at + 5] << 8, Is.EqualTo(1234), "credit, little-endian");
            Assert.That(bytes[at + 6], Is.EqualTo(11), "spray index");
            Assert.That(bytes[at + 7], Is.EqualTo(29), "recovery sub-counter | stage << 6");
        }

        [Test]
        public void WeaponBlock_SpareBitsAndMode3_AreRejected_AndConsumeTheImpliedSize()
        {
            foreach (var weapon in new[] { Idle(), Firing() })
            {
                var good = Encode(Armed(Running(), weapon));
                var at = Encode(Running()).Length;
                foreach (var (index, value, what) in new[]
                         {
                             (at, (byte)(good[at] | 0x80), "B0 spare bit"),
                             (at, (byte)(good[at] | 3 << 2), "fire mode 3"),
                             (at + 2, (byte)(good[at + 2] | 0x10), "B2 spare bit"),
                             (at + 2, (byte)(good[at + 2] | 0x80), "B2 top spare bit"),
                         })
                {
                    var bad = (byte[])good.Clone();
                    bad[index] = value;
                    var followed = new byte[bad.Length + 6];
                    bad.CopyTo(followed, 0);
                    Assert.That(Decode(followed, followed.Length, out var state, out var read), Is.False, what);
                    Assert.That(read, Is.EqualTo(good.Length), $"{what}: consumed to the implied size, nothing after it");
                    AssertBitwise(state, default, "a failed read gives the default state");
                }

                // A posture-3 flag byte on an armed reconcile still consumes the weapon block (and its timers).
                var posture3 = (byte[])good.Clone();
                posture3[0] |= 0x30;
                var tail = new byte[posture3.Length + 4];
                posture3.CopyTo(tail, 0);
                Assert.That(Decode(tail, tail.Length, out _, out var readPosture), Is.False);
                Assert.That(readPosture, Is.EqualTo(good.Length));
            }
        }

        [Test]
        public void Layout_IsAsDocumented()
        {
            var state = Running();
            state.VerticalVelocity = 1f;
            var bytes = Encode(state);
            Assert.That(bytes[0], Is.EqualTo((byte)(MotorStateCodec.Flags.Grounded | MotorStateCodec.Flags.Aiming | (MotorStateCodec.Flags)(1 << 4))));
            Assert.That(bytes[1], Is.EqualTo(17), "PostureTicks");
            Assert.That(System.BitConverter.ToSingle(bytes, 2), Is.EqualTo(state.Position.x), "little-endian raw floats");
            Assert.That(System.BitConverter.ToSingle(bytes, 14), Is.EqualTo(state.Yaw));
            Assert.That(System.BitConverter.ToSingle(bytes, 18), Is.EqualTo(1f), "vertical velocity");
            Assert.That(System.BitConverter.ToSingle(bytes, 22), Is.EqualTo(state.HorizontalVelocity.x));
            Assert.That(System.BitConverter.ToSingle(bytes, 30), Is.EqualTo(state.Pitch));
            Assert.That(bytes[34] | bytes[35] << 8, Is.EqualTo(4321), "stamina");
            Assert.That(bytes[36], Is.EqualTo(29), "regen delay");
            Assert.That(bytes.Length, Is.EqualTo(37));
        }

        [Test]
        public void UnknownPosture_IsWrittenAsStand_LikeTheSimulationTreatsIt()
        {
            var state = Running();
            state.Posture = (Posture)7;
            Assert.That(RoundTrip(state).Posture, Is.EqualTo(Posture.Stand));
            Assert.That(PlayerMotorSimulation.SimulatedPosture((Posture)7), Is.EqualTo(Posture.Stand));

            // Every posture the simulation can store round-trips (Prone included, should it ever be produced).
            for (var p = 0; p < 256; p++)
            {
                var simulated = PlayerMotorSimulation.SimulatedPosture((Posture)p);
                state.Posture = simulated;
                Assert.That(RoundTrip(state).Posture, Is.EqualTo(simulated), $"posture {p}");
            }
        }

        [Test]
        public void Truncated_AtEveryLength_FailsWithoutReadingPastTheEnd()
        {
            var vaulting = Vaulting();
            vaulting.VerticalVelocity = -2f;
            foreach (var state in new[]
                     {
                         Running(), Vaulting(), vaulting, default, Armed(Running(), Idle()), Armed(Running(), Firing()),
                         Armed(vaulting, Firing()),
                     })
            {
                var bytes = Encode(state);
                for (var length = 0; length < bytes.Length; length++)
                {
                    Assert.That(Decode(bytes, length, out var partial, out var read), Is.False, $"{bytes.Length} B cut to {length}");
                    Assert.That(read, Is.LessThanOrEqualTo(length));
                    AssertBitwise(partial, default, "a failed read gives the default state");
                }

                // Extra bytes after it are left for whatever follows.
                var longer = new byte[bytes.Length + 5];
                bytes.CopyTo(longer, 0);
                Assert.That(Decode(longer, longer.Length, out var back, out var readLonger), Is.True);
                Assert.That(readLonger, Is.EqualTo(bytes.Length));
                AssertBitwise(back, state, "followed by other data");
            }
        }

        [Test]
        public void EveryFlagPattern_ButPosture3_IsValid()
        {
            var bytes = Encode(Running());
            var valid = 0;
            for (var flags = 0; flags < 256; flags++)
            {
                var copy = (byte[])bytes.Clone();
                copy[0] = (byte)flags;
                // Padded with 1s, so a vault block (if the flags ask for one) has a valid tick count of 1.
                var padded = new byte[MotorStateCodec.MaxBytes + 8];
                for (var i = 0; i < padded.Length; i++) padded[i] = 1;
                copy.CopyTo(padded, 0);
                // Bit 7 (reserved until ADR 005 round 1) is the weapon block: the 1s read as slot 1, Semi, Ready, no
                // timers, magazine 1, seen trigger 1: valid.
                var weapon = (flags & 0x80) != 0;
                var posture3 = ((flags >> 4) & 3) == 3;
                var ok = Decode(padded, padded.Length, out var state, out var read);
                if (posture3)
                {
                    // Rejected, but read to the end of the size the flag byte implies: FishNet does not skip to the end of
                    // a reconcile it handed to the reader (review round 4), so the rest must not look like more messages.
                    Assert.That(ok, Is.False, $"flags 0x{flags:X2}");
                    Assert.That(read, Is.EqualTo(MotorStateCodec.ImpliedSize((MotorStateCodec.Flags)flags)), $"flags 0x{flags:X2}: consumed");
                    AssertBitwise(state, default, "a failed read gives the default state");
                    continue;
                }

                Assert.That(ok, Is.True, $"flags 0x{flags:X2}");
                Assert.That(read, Is.EqualTo(MotorStateCodec.MinBytes + ((flags & 0x40) == 0 ? 4 : 0) +
                                             ((flags & 8) != 0 ? MotorStateCodec.VaultBlockBytes : 0) +
                                             (weapon ? MotorStateCodec.WeaponCoreBytes : 0)), $"flags 0x{flags:X2}: size");
                Assert.That(state.Armed, Is.EqualTo(weapon));
                Assert.That(state.VaultTicksLeft, Is.EqualTo((flags & 8) != 0 ? 1 : 0));
                valid++;
                Assert.That(state.Grounded, Is.EqualTo((flags & 1) != 0));
                Assert.That(state.Aiming, Is.EqualTo((flags & 2) != 0));
                Assert.That(state.Sprinting, Is.EqualTo((flags & 4) != 0));
                Assert.That((int)state.Posture, Is.EqualTo((flags >> 4) & 3));
                if ((flags & 0x40) != 0)
                {
                    Assert.That(MotorStateCodec.Bits(state.VerticalVelocity), Is.EqualTo(0u), "omitted = +0");
                }
            }

            Assert.That(valid, Is.EqualTo(192), "every pattern but posture 3");

            // The writer never sets the weapon bit for an unarmed state, nor a vault block with 0 ticks.
            var vault = Encode(Vaulting());
            Assert.That(vault[0] & 0x80, Is.Zero);
            vault[MotorStateCodec.MinBytes] = 0; // VaultTicksLeft (vertical velocity omitted)
            var followed = new byte[vault.Length + 5];
            vault.CopyTo(followed, 0);
            Assert.That(Decode(followed, followed.Length, out _, out var readZero), Is.False, "vault block with 0 ticks");
            Assert.That(readZero, Is.EqualTo(vault.Length), "the whole vault block is consumed, nothing after it");

            // Cut short: consumed to the end of the data, never past it.
            Assert.That(Decode(vault, 20, out _, out var readShort), Is.False);
            Assert.That(readShort, Is.EqualTo(20));
        }

        [Test]
        public void IdleStateWithLeftoverVaultFields_DropsThem_AndStepsTheSame()
        {
            // The simulation clears the vault fields when a vault ends; even if it did not, Step never reads them while
            // VaultTicksLeft is 0, so a replay from the decoded state is the same.
            var state = PlayerMotorSimulation.Spawn(Vector3.zero, 0f, Settings);
            state.VaultEnd = new Vector3(1f, 2f, 3f);
            var back = RoundTrip(state);
            Assert.That(back.VaultEnd, Is.EqualTo(Vector3.zero));
            var input = new PlayerInput { Move = Vector2.up, Buttons = PlayerButtons.Jump };
            AssertBitwise(PlayerMotorSimulation.Step(back, input, Dt, Settings, null), PlayerMotorSimulation.Step(state, input, Dt, Settings, null), "step");
        }
    }
}
