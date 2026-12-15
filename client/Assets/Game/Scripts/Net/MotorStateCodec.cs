using System;
using System.Runtime.InteropServices;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Net
{
    /// <summary>
    /// The byte layout of the owner's reconcile (<see cref="MotorState"/>, ADR 003 "Other messages", step S13), library-free
    /// so EditMode tests can round-trip it (the FishNet serializer only adapts its writer and reader, like
    /// <see cref="PlayerStateCodec"/>).
    /// <para>
    /// Lossless: every float goes as its raw IEEE 754 bits (4 bytes, little-endian), so the state the owner is reset to is
    /// the server's state bit for bit (NaN payloads, infinities and -0 included), and so is FishNet's local reconcile (it
    /// writes the owner's own predicted state through the same serializer and reads it back when the server's is missing).
    /// Nothing is quantized, so neither side has to canonicalize its state. The savings come from the layout only:
    /// </para>
    /// <list type="number">
    /// <item>flags, 1 byte (<see cref="Flags"/>): Grounded, Aiming, Sprinting, "vault block follows", Posture (2 bits),
    /// "vertical velocity omitted" (it is exactly +0, as on the ground and during a vault), "weapon block follows"
    /// (<see cref="MotorState.Armed"/>, ADR 005; this was the reserved bit);</item>
    /// <item>PostureTicks, 1 byte;</item>
    /// <item>Position x, y, z, 12 bytes; Yaw, 4 bytes;</item>
    /// <item>VerticalVelocity, 4 bytes, unless omitted;</item>
    /// <item>HorizontalVelocity x, y, 8 bytes; Pitch, 4 bytes;</item>
    /// <item>Stamina, 2 bytes; RegenDelayTicks, 1 byte;</item>
    /// <item>only while a vault runs (<see cref="MotorState.VaultTicksLeft"/> &gt; 0): VaultTicksLeft 1, VaultStart 12,
    /// VaultEnd 12, VaultArcHeight 4, VaultRise 4 bytes (review round 4). Without it the reader sets them to zero, which is
    /// what the simulation stores when no vault runs (and what it never reads then);</item>
    /// <item>only while armed: the weapon core, 3 bytes (ADR 005 "The model"): B0 = slot 2 b, fire mode 2 b, phase 2 b,
    /// "timer block follows" 1 b, 1 spare bit (must be 0); B1 = magazine; B2 = seen TriggerSeq 2 b, seen ReloadSeq 2 b,
    /// 4 spare bits (must be 0); then the timer block, 5 bytes, unless every timer field is at its rest value
    /// (<see cref="WeaponState.TimersAtRest"/>: credit exactly 1800, the others 0; the reader restores exactly those):
    /// phase ticks 1, credit 2 (little-endian), spray index 1, recovery sub-counter 6 b + stage/burstLeft 2 b.</item>
    /// </list>
    /// <para>
    /// Unarmed: 33 bytes on the ground (<see cref="MinBytes"/>), 37 in the air, 66 during a vault. Armed: 36 B idle on the
    /// ground, 41 B while firing, reloading or recovering (40 / 45 in the air, +3 / +8 on 66-70 while vaulting), at most
    /// <see cref="MaxBytes"/>. FishNet's auto-generated serializer wrote <see cref="AutoSerializedBytes"/> every tick
    /// before the vault rise.
    /// </para>
    /// <para>
    /// Postures: Stand, Crouch and the reserved Prone round-trip; any other value (the simulation never stores one, see
    /// <c>PlayerMotorSimulation.SimulatedPosture</c>) is written as Stand, the posture the simulation treats it as.
    /// The reader never trusts the data: it returns false without reading past <see cref="IStateByteReader.Remaining"/>
    /// when the bytes are cut short, the posture field holds the unused value 3, a vault block says 0 ticks, a weapon
    /// spare bit is set or the fire mode is the reserved 3 (the writer never writes any of these). A rejected reconcile is still read to the end of the size its
    /// flag byte implies (as far as the data goes; review round 4): FishNet does not skip to the end of a reconcile it
    /// handed to the reader, so stopping early would make it parse the rest as further messages.
    /// </para>
    /// </summary>
    public static class MotorStateCodec
    {
        /// <summary>The flag byte, first in every reconcile.</summary>
        [Flags]
        public enum Flags : byte
        {
            None = 0,
            Grounded = 1 << 0,
            Aiming = 1 << 1,
            Sprinting = 1 << 2,

            /// <summary>The vault block follows (<see cref="MotorState.VaultTicksLeft"/> &gt; 0).</summary>
            Vault = 1 << 3,

            /// <summary>Two bits: <see cref="Posture"/> (0 Stand, 1 Crouch, 2 Prone; 3 is invalid).</summary>
            PostureMask = 3 << PostureShift,

            /// <summary><see cref="MotorState.VerticalVelocity"/> is exactly +0 and not sent.</summary>
            NoVerticalVelocity = 1 << 6,

            /// <summary>The weapon block follows (<see cref="MotorState.Armed"/>; ADR 005 "The model").</summary>
            Weapon = 1 << 7,
        }

        /// <summary>The weapon core's first byte: "timer block follows".</summary>
        public const byte WeaponTimersBit = 1 << 6;

        /// <summary>The weapon core's first byte: spare, must be 0.</summary>
        public const byte WeaponCoreSpare0 = 1 << 7;

        /// <summary>The weapon core's third byte: spare bits, must be 0.</summary>
        public const byte WeaponCoreSpare2 = 0xF0;

        private const int PostureShift = 4;

        /// <summary>Flags 1, PostureTicks 1, Position 12, Yaw 4, HorizontalVelocity 8, Pitch 4, Stamina 2, RegenDelayTicks 1.</summary>
        public const int MinBytes = 1 + 1 + 12 + 4 + 8 + 4 + 2 + 1;

        /// <summary>VerticalVelocity when it is not +0.</summary>
        public const int VerticalVelocityBytes = 4;

        /// <summary>VaultTicksLeft 1, VaultStart 12, VaultEnd 12, VaultArcHeight 4, VaultRise 4.</summary>
        public const int VaultBlockBytes = 1 + 12 + 12 + 4 + 4;

        /// <summary>Slot/mode/phase byte, magazine, seen press counters (ADR 005: always with a weapon).</summary>
        public const int WeaponCoreBytes = 3;

        /// <summary>Phase ticks 1, credit 2, spray index 1, recovery sub-counter and stage 1 (omitted at rest).</summary>
        public const int WeaponTimerBytes = 5;

        /// <summary>The largest reconcile: armed and firing, in the air (or rising) during a vault.</summary>
        public const int MaxBytes = MinBytes + VerticalVelocityBytes + VaultBlockBytes + WeaponCoreBytes + WeaponTimerBytes;

        /// <summary>
        /// What FishNet's generated serializer wrote for <see cref="MotorState"/> before this codec (every field, the
        /// vault block always: Position 12, Yaw 4, VerticalVelocity 4, Grounded 1, HorizontalVelocity 8, Pitch 4, Posture 1,
        /// PostureTicks 1, Aiming 1, Sprinting 1, Stamina 2, RegenDelayTicks 1, VaultTicksLeft 1, VaultStart 12,
        /// VaultEnd 12, VaultArcHeight 4). For the budget comparison only.
        /// </summary>
        public const int AutoSerializedBytes = 69;

        /// <summary>Writes <paramref name="state"/> (see the class summary for the layout).</summary>
        public static void Write<TWriter>(ref TWriter writer, in MotorState state)
            where TWriter : struct, IStateByteWriter
        {
            var flags = FlagsOf(state);
            writer.WriteByte((byte)flags);
            writer.WriteByte(state.PostureTicks);
            WriteVector3(ref writer, state.Position);
            WriteFloat(ref writer, state.Yaw);
            if ((flags & Flags.NoVerticalVelocity) == 0)
            {
                WriteFloat(ref writer, state.VerticalVelocity);
            }

            WriteFloat(ref writer, state.HorizontalVelocity.x);
            WriteFloat(ref writer, state.HorizontalVelocity.y);
            WriteFloat(ref writer, state.Pitch);
            writer.WriteByte((byte)state.Stamina);
            writer.WriteByte((byte)(state.Stamina >> 8));
            writer.WriteByte(state.RegenDelayTicks);
            if ((flags & Flags.Vault) != 0)
            {
                writer.WriteByte(state.VaultTicksLeft);
                WriteVector3(ref writer, state.VaultStart);
                WriteVector3(ref writer, state.VaultEnd);
                WriteFloat(ref writer, state.VaultArcHeight);
                WriteFloat(ref writer, state.VaultRise);
            }

            if ((flags & Flags.Weapon) != 0)
            {
                var weapon = state.Weapon;
                var timers = !weapon.TimersAtRest;
                writer.WriteByte(WeaponCore0(weapon, timers));
                writer.WriteByte(weapon.Magazine);
                writer.WriteByte((byte)((weapon.SeenTriggerSeq & 3) | (weapon.SeenReloadSeq & 3) << 2));
                if (timers)
                {
                    writer.WriteByte(weapon.PhaseTicks);
                    writer.WriteByte((byte)weapon.Credit);
                    writer.WriteByte((byte)(weapon.Credit >> 8));
                    writer.WriteByte(weapon.SprayIndex);
                    writer.WriteByte((byte)((weapon.RecoverySub & 0x3F) | (weapon.Stage & 3) << 6));
                }
            }
        }

        /// <summary>The weapon core's first byte: slot, mode, phase, "timer block follows".</summary>
        private static byte WeaponCore0(in WeaponState weapon, bool timers) =>
            (byte)((weapon.Slot & 3) | ((int)weapon.Mode & 3) << 2 | ((int)weapon.Phase & 3) << 4 |
                   (timers ? WeaponTimersBit : 0));

        /// <summary>
        /// Reads one reconcile into <paramref name="state"/>. Returns false (and the default state) when the data is cut
        /// short or invalid (class summary); never reads past <see cref="IStateByteReader.Remaining"/>, and an invalid one
        /// is still consumed up to the size its flag byte implies (<see cref="ImpliedSize"/>).
        /// </summary>
        public static bool Read<TReader>(ref TReader reader, out MotorState state)
            where TReader : struct, IStateByteReader
        {
            state = default;
            if (reader.Remaining < 1)
            {
                return false;
            }

            var flags = (Flags)reader.ReadByte();
            var posture = (int)(flags & Flags.PostureMask) >> PostureShift;
            if (posture > (int)Posture.Prone)
            {
                SkipRest(ref reader, flags);
                return false;
            }

            var hasVerticalVelocity = (flags & Flags.NoVerticalVelocity) == 0;
            if (reader.Remaining < MinBytes - 1 + (hasVerticalVelocity ? VerticalVelocityBytes : 0))
            {
                SkipRest(ref reader, flags);
                return false;
            }

            var read = new MotorState
            {
                Grounded = (flags & Flags.Grounded) != 0,
                Aiming = (flags & Flags.Aiming) != 0,
                Sprinting = (flags & Flags.Sprinting) != 0,
                Posture = (Posture)posture,
                PostureTicks = reader.ReadByte(),
                Position = ReadVector3(ref reader),
                Yaw = ReadFloat(ref reader),
            };
            read.VerticalVelocity = hasVerticalVelocity ? ReadFloat(ref reader) : 0f;
            var hx = ReadFloat(ref reader);
            read.HorizontalVelocity = new Vector2(hx, ReadFloat(ref reader));
            read.Pitch = ReadFloat(ref reader);
            read.Stamina = (ushort)(reader.ReadByte() | reader.ReadByte() << 8);
            read.RegenDelayTicks = reader.ReadByte();
            if ((flags & Flags.Vault) != 0)
            {
                if (reader.Remaining < VaultBlockBytes)
                {
                    Skip(ref reader, VaultBlockBytes);
                    SkipWeapon(ref reader, flags);
                    return false;
                }

                read.VaultTicksLeft = reader.ReadByte();
                if (read.VaultTicksLeft == 0)
                {
                    Skip(ref reader, VaultBlockBytes - 1);
                    SkipWeapon(ref reader, flags);
                    return false;
                }

                read.VaultStart = ReadVector3(ref reader);
                read.VaultEnd = ReadVector3(ref reader);
                read.VaultArcHeight = ReadFloat(ref reader);
                read.VaultRise = ReadFloat(ref reader);
            }

            if ((flags & Flags.Weapon) != 0)
            {
                if (reader.Remaining < WeaponCoreBytes)
                {
                    Skip(ref reader, WeaponCoreBytes);
                    return false;
                }

                var core0 = reader.ReadByte();
                var magazine = reader.ReadByte();
                var core2 = reader.ReadByte();
                var timers = (core0 & WeaponTimersBit) != 0;
                if ((core0 & WeaponCoreSpare0) != 0 || (core2 & WeaponCoreSpare2) != 0 || ((core0 >> 2) & 3) == 3 ||
                    timers && reader.Remaining < WeaponTimerBytes)
                {
                    if (timers)
                    {
                        Skip(ref reader, WeaponTimerBytes);
                    }

                    return false;
                }

                var weapon = new WeaponState
                {
                    Slot = (byte)(core0 & 3),
                    Mode = (FireMode)((core0 >> 2) & 3),
                    Phase = (WeaponPhase)((core0 >> 4) & 3),
                    Magazine = magazine,
                    SeenTriggerSeq = (byte)(core2 & 3),
                    SeenReloadSeq = (byte)((core2 >> 2) & 3),
                    Credit = WeaponState.RestCredit,
                };
                if (timers)
                {
                    weapon.PhaseTicks = reader.ReadByte();
                    weapon.Credit = (ushort)(reader.ReadByte() | reader.ReadByte() << 8);
                    weapon.SprayIndex = reader.ReadByte();
                    var last = reader.ReadByte();
                    weapon.RecoverySub = (byte)(last & 0x3F);
                    weapon.Stage = (byte)(last >> 6);
                }

                read.Armed = true;
                read.Weapon = weapon;
            }

            state = read;
            return true;
        }

        /// <summary>
        /// Consumes the rest of a rejected reconcile whose flag byte was read: up to the size it implies (the weapon
        /// core's first byte says whether a timer block follows), as far as the data goes.
        /// </summary>
        private static void SkipRest<TReader>(ref TReader reader, Flags flags) where TReader : struct, IStateByteReader
        {
            Skip(ref reader, ImpliedSize(flags) - 1 - ((flags & Flags.Weapon) != 0 ? WeaponCoreBytes : 0));
            SkipWeapon(ref reader, flags);
        }

        /// <summary>Consumes the weapon block (if the flags have one): its core, and the timer block when the core says so.</summary>
        private static void SkipWeapon<TReader>(ref TReader reader, Flags flags) where TReader : struct, IStateByteReader
        {
            if ((flags & Flags.Weapon) == 0 || reader.Remaining < 1)
            {
                return;
            }

            var core0 = reader.ReadByte();
            Skip(ref reader, WeaponCoreBytes - 1 + ((core0 & WeaponTimersBit) != 0 ? WeaponTimerBytes : 0));
        }

        /// <summary>Bytes <see cref="Write{TWriter}"/> uses for <paramref name="state"/> (tests, budgets, server stats).</summary>
        public static int Size(in MotorState state) =>
            ImpliedSize(FlagsOf(state), state.Armed && !state.Weapon.TimersAtRest ? WeaponTimersBit : (byte)0);

        /// <summary>
        /// The size of a reconcile that starts with <paramref name="flags"/>, from its "vertical velocity omitted",
        /// "vault block follows" and "weapon block follows" bits, and, for the weapon block, the "timer block follows" bit
        /// of the weapon core's first byte <paramref name="weaponCore0"/> (also for data the reader rejects: that many bytes
        /// are consumed).
        /// </summary>
        public static int ImpliedSize(Flags flags, byte weaponCore0 = 0) =>
            MinBytes + ((flags & Flags.NoVerticalVelocity) == 0 ? VerticalVelocityBytes : 0) +
            ((flags & Flags.Vault) != 0 ? VaultBlockBytes : 0) +
            ((flags & Flags.Weapon) != 0
                ? WeaponCoreBytes + ((weaponCore0 & WeaponTimersBit) != 0 ? WeaponTimerBytes : 0)
                : 0);

        /// <summary>Reads and drops up to <paramref name="count"/> bytes, never past the end.</summary>
        private static void Skip<TReader>(ref TReader reader, int count) where TReader : struct, IStateByteReader
        {
            for (var i = 0; i < count && reader.Remaining > 0; i++)
            {
                reader.ReadByte();
            }
        }

        /// <summary>The flag byte <see cref="Write{TWriter}"/> starts with for <paramref name="state"/>.</summary>
        public static Flags FlagsOf(in MotorState state)
        {
            var flags = Flags.None;
            if (state.Grounded) flags |= Flags.Grounded;
            if (state.Aiming) flags |= Flags.Aiming;
            if (state.Sprinting) flags |= Flags.Sprinting;
            if (state.VaultTicksLeft > 0) flags |= Flags.Vault;
            if (state.Armed) flags |= Flags.Weapon;
            if (Bits(state.VerticalVelocity) == 0u) flags |= Flags.NoVerticalVelocity; // +0 only: -0 is sent as it is
            var posture = state.Posture <= Posture.Prone ? state.Posture : Posture.Stand;
            return flags | (Flags)((int)posture << PostureShift);
        }

        /// <summary>The raw IEEE 754 bits of <paramref name="value"/> (what goes on the wire).</summary>
        public static uint Bits(float value) => new FloatBits { Float = value }.Bits;

        /// <summary>The float with the raw bits <paramref name="bits"/>.</summary>
        public static float FromBits(uint bits) => new FloatBits { Bits = bits }.Float;

        /// <summary>Reinterprets a float's bits without allocating or unsafe code (like FishNet's own UIntFloat).</summary>
        [StructLayout(LayoutKind.Explicit)]
        private struct FloatBits
        {
            [FieldOffset(0)] public float Float;
            [FieldOffset(0)] public uint Bits;
        }

        // ------------------------------------------------------------------ primitives

        private static void WriteFloat<TWriter>(ref TWriter writer, float value) where TWriter : struct, IStateByteWriter
        {
            var bits = Bits(value);
            writer.WriteByte((byte)bits);
            writer.WriteByte((byte)(bits >> 8));
            writer.WriteByte((byte)(bits >> 16));
            writer.WriteByte((byte)(bits >> 24));
        }

        private static void WriteVector3<TWriter>(ref TWriter writer, Vector3 value) where TWriter : struct, IStateByteWriter
        {
            WriteFloat(ref writer, value.x);
            WriteFloat(ref writer, value.y);
            WriteFloat(ref writer, value.z);
        }

        /// <summary>The caller has checked that 4 bytes remain.</summary>
        private static float ReadFloat<TReader>(ref TReader reader) where TReader : struct, IStateByteReader =>
            FromBits(reader.ReadByte() | (uint)reader.ReadByte() << 8 | (uint)reader.ReadByte() << 16 |
                     (uint)reader.ReadByte() << 24);

        /// <summary>The caller has checked that 12 bytes remain.</summary>
        private static Vector3 ReadVector3<TReader>(ref TReader reader) where TReader : struct, IStateByteReader
        {
            var x = ReadFloat(ref reader);
            var y = ReadFloat(ref reader);
            return new Vector3(x, y, ReadFloat(ref reader));
        }
    }
}
