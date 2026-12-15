using Game.Net.Combat;
using UnityEngine;

namespace Game.Net
{
    /// <summary>
    /// The slim fire request as it goes on the wire (ADR 005 W2, "Other messages"): 12 bytes instead of the Phase 2
    /// request with origin and claim (about 60-70 B). Built from a <see cref="FireRequest"/> by
    /// <see cref="FireRequestCodec.Pack"/>; the server turns it back with <see cref="FireRequestCodec.Unpack"/>, which needs
    /// the server tick the request arrived in (the view tick is sent as its low 16 bits).
    /// </summary>
    public struct FireRequestWire
    {
        /// <summary>The owner's input tick (u32; FishNet's replicate tick of the input whose weapon step fired).</summary>
        public uint InputTick;

        /// <summary>Shot direction, octahedral encoding (<see cref="FireRequestCodec.EncodeDirection"/>), 2 x u16.</summary>
        public ushort DirectionU;

        public ushort DirectionV;

        /// <summary>The low 16 bits of the view tick (server-tick domain; unwrapped against the arrival tick).</summary>
        public ushort ViewTickLow;

        /// <summary>The view alpha in 1/256 (0..255, so always below 1).</summary>
        public byte Alpha;

        /// <summary>Low 2 bits: <see cref="ShotKind"/>; the other bits are spare and must be 0.</summary>
        public byte Kind;
    }

    /// <summary>
    /// Packs and unpacks <see cref="FireRequestWire"/> (pure, so EditMode tests cover it; the FishNet serializer only
    /// writes the bytes, <c>FishNetFireSerializers</c>). Byte layout, little-endian: InputTick 4, DirectionU 2,
    /// DirectionV 2, ViewTickLow 2, Alpha 1, Kind 1 = <see cref="Bytes"/>.
    /// <para>
    /// The client quantizes what it sends first (<see cref="Quantize"/>), so its tracer and debug claim use exactly the
    /// direction the server will check (about 0.005 degrees of octahedral resolution). The view tick cannot be a delta
    /// of the input tick: they are on different FishNet clocks (ADR 005 W2). Its low 16 bits are unwrapped to the tick
    /// nearest the arrival tick, which is exact because an honest view time lies a few ticks before the arrival; a value
    /// that would lie before tick 0 becomes <see cref="uint.MaxValue"/>, which the server rejects as a future view.
    /// </para>
    /// </summary>
    public static class FireRequestCodec
    {
        public const int Bytes = 4 + 2 + 2 + 2 + 1 + 1;

        private const float Scale = 65535f;

        public static FireRequestWire Pack(in FireRequest request)
        {
            EncodeDirection(request.Direction, out var u, out var v);
            return new FireRequestWire
            {
                InputTick = request.InputTick,
                DirectionU = u,
                DirectionV = v,
                ViewTickLow = (ushort)request.Tick,
                Alpha = QuantizeAlpha(request.Alpha),
                Kind = (byte)((int)request.Kind & 3),
            };
        }

        /// <summary>
        /// The request the server validates. Spare bits in the kind byte make it invalid (a zero direction, which the
        /// server rejects as <see cref="FireVerdict.RejectedInvalid"/>).
        /// </summary>
        public static FireRequest Unpack(in FireRequestWire wire, uint arrivalTick)
        {
            var valid = (wire.Kind & ~3) == 0;
            return new FireRequest
            {
                InputTick = wire.InputTick,
                Direction = valid ? DecodeDirection(wire.DirectionU, wire.DirectionV) : Vector3.zero,
                Tick = UnwrapTick(wire.ViewTickLow, arrivalTick),
                Alpha = wire.Alpha / 256f,
                Kind = (ShotKind)(wire.Kind & 3),
            };
        }

        /// <summary>
        /// What the server will see of <paramref name="request"/> (direction and alpha quantized, the view tick unwrapped
        /// against itself): the client fires with this, so its claim and tracer match the server's ray.
        /// </summary>
        public static FireRequest Quantize(in FireRequest request)
        {
            var quantized = request;
            EncodeDirection(request.Direction, out var u, out var v);
            quantized.Direction = DecodeDirection(u, v);
            quantized.Alpha = QuantizeAlpha(request.Alpha) / 256f;
            return quantized;
        }

        /// <summary>Alpha in 1/256, rounded to the nearest and kept below 1 (255 at most); non-finite or negative = 0.</summary>
        public static byte QuantizeAlpha(float alpha)
        {
            if (!(alpha > 0f))
            {
                return 0;
            }

            var q = Mathf.RoundToInt(alpha * 256f);
            return (byte)(q > 255 ? 255 : q);
        }

        /// <summary>The tick with the low 16 bits <paramref name="low"/> nearest <paramref name="reference"/> (within +-32768).</summary>
        public static uint UnwrapTick(ushort low, uint reference)
        {
            var delta = (short)(ushort)((reference & 0xFFFFu) - low); // reference - value, wrapped to +-32768
            var value = (long)reference - delta;
            return value < 0 ? uint.MaxValue : (uint)value;
        }

        /// <summary>
        /// Octahedral encoding of a direction (normalised first; a zero or non-finite one becomes +Z): the unit sphere
        /// folded onto a square, 16 bits per axis. Round-trip error about 0.005 degrees at worst.
        /// </summary>
        public static void EncodeDirection(Vector3 direction, out ushort u, out ushort v)
        {
            var x = direction.x;
            var y = direction.y;
            var z = direction.z;
            var l1 = Mathf.Abs(x) + Mathf.Abs(y) + Mathf.Abs(z);
            if (!(l1 > 0f) || float.IsInfinity(l1))
            {
                x = 0f;
                y = 0f;
                z = 1f;
                l1 = 1f;
            }

            // Project onto the octahedron |x| + |y| + |z| = 1 (x, z on the square; y picks the hemisphere).
            var px = x / l1;
            var pz = z / l1;
            if (y < 0f)
            {
                var fx = (1f - Mathf.Abs(pz)) * (px >= 0f ? 1f : -1f);
                var fz = (1f - Mathf.Abs(px)) * (pz >= 0f ? 1f : -1f);
                px = fx;
                pz = fz;
            }

            u = ToUnorm(px);
            v = ToUnorm(pz);
        }

        public static Vector3 DecodeDirection(ushort u, ushort v)
        {
            var px = u / Scale * 2f - 1f;
            var pz = v / Scale * 2f - 1f;
            var py = 1f - Mathf.Abs(px) - Mathf.Abs(pz);
            if (py < 0f)
            {
                var fx = (1f - Mathf.Abs(pz)) * (px >= 0f ? 1f : -1f);
                var fz = (1f - Mathf.Abs(px)) * (pz >= 0f ? 1f : -1f);
                px = fx;
                pz = fz;
            }

            return new Vector3(px, py, pz).normalized;
        }

        private static ushort ToUnorm(float value)
        {
            var q = Mathf.RoundToInt((Mathf.Clamp(value, -1f, 1f) * 0.5f + 0.5f) * Scale);
            return (ushort)(q < 0 ? 0 : q > 65535 ? 65535 : q);
        }

        /// <summary>Writes <see cref="Bytes"/> bytes.</summary>
        public static void Write<TWriter>(ref TWriter writer, in FireRequestWire wire) where TWriter : struct, IStateByteWriter
        {
            writer.WriteByte((byte)wire.InputTick);
            writer.WriteByte((byte)(wire.InputTick >> 8));
            writer.WriteByte((byte)(wire.InputTick >> 16));
            writer.WriteByte((byte)(wire.InputTick >> 24));
            WriteUShort(ref writer, wire.DirectionU);
            WriteUShort(ref writer, wire.DirectionV);
            WriteUShort(ref writer, wire.ViewTickLow);
            writer.WriteByte(wire.Alpha);
            writer.WriteByte(wire.Kind);
        }

        /// <summary>Reads <see cref="Bytes"/> bytes; false (and the default) when fewer remain (nothing is read then).</summary>
        public static bool Read<TReader>(ref TReader reader, out FireRequestWire wire) where TReader : struct, IStateByteReader
        {
            wire = default;
            if (reader.Remaining < Bytes)
            {
                return false;
            }

            wire.InputTick = reader.ReadByte() | (uint)reader.ReadByte() << 8 | (uint)reader.ReadByte() << 16 |
                             (uint)reader.ReadByte() << 24;
            wire.DirectionU = ReadUShort(ref reader);
            wire.DirectionV = ReadUShort(ref reader);
            wire.ViewTickLow = ReadUShort(ref reader);
            wire.Alpha = reader.ReadByte();
            wire.Kind = reader.ReadByte();
            return true;
        }

        private static void WriteUShort<TWriter>(ref TWriter writer, ushort value) where TWriter : struct, IStateByteWriter
        {
            writer.WriteByte((byte)value);
            writer.WriteByte((byte)(value >> 8));
        }

        private static ushort ReadUShort<TReader>(ref TReader reader) where TReader : struct, IStateByteReader =>
            (ushort)(reader.ReadByte() | reader.ReadByte() << 8);
    }
}
