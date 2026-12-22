using System;
using Game.Net;
using UnityEngine;

namespace Game.Zombies
{
    [Flags]
    public enum ZombieKeyFlags : byte
    {
        None = 0,
        Moving = 1,
        Running = 2,

        /// <summary>It is after a player (sounds and animation variety).</summary>
        Alert = 4,

        /// <summary>The segment to this keyframe takes <see cref="ZombieKey.FarTicks"/> instead of <see cref="ZombieKey.NearTicks"/>.</summary>
        Far = 8,

        /// <summary>... takes <see cref="ZombieKey.RareTicks"/>: idle, and nobody is anywhere near (ADR 025).</summary>
        Rare = 16,
        Known = Moving | Running | Alert | Far | Rare,
    }

    /// <summary>
    /// Where a zombie is at a tick, on the wire's grid. Its true position is the straight line between two keyframes
    /// (ADR 006 Z5), so the server's history and the client's drawing come from the same few numbers. The flags describe the
    /// way to this keyframe.
    /// </summary>
    public struct ZombieKey
    {
        public const int NearTicks = 3;
        public const int FarTicks = 6;
        public const int RareTicks = 12;

        /// <summary>Faster zombies could leave the one-byte-per-axis step of the wire format at <see cref="FarTicks"/>, which is
        /// allowed but costs more.</summary>
        public const int MaxSpeedCmPerS = 400;

        public uint Tick;
        public Vector3Int Feet;
        public byte Yaw;
        public ZombieKeyFlags Flags;

        public Vector3 Position => PoseQuantization.FromGrid(Feet);
        public float YawDegrees => UnpackYaw(Yaw);

        public static byte PackYaw(float degrees) => (byte)Mathf.RoundToInt(Mathf.Repeat(degrees, 360f) * (256f / 360f));
        public static float UnpackYaw(byte yaw) => yaw * (360f / 256f);

        public static int Interval(ZombieKeyFlags flags) =>
            (flags & ZombieKeyFlags.Rare) != 0 ? RareTicks : (flags & ZombieKeyFlags.Far) != 0 ? FarTicks : NearTicks;

        public bool SameAs(in ZombieKey other) => Feet == other.Feet && Yaw == other.Yaw && Flags == other.Flags;

        /// <summary>The state at a whole tick on the way from one keyframe to the next (clamped at both ends).</summary>
        public static void Sample(in ZombieKey from, in ZombieKey to, uint tick, out Vector3 feet, out float yaw, out ZombieKeyFlags flags)
        {
            if (tick <= from.Tick)
            {
                feet = from.Position;
                yaw = from.YawDegrees;
                flags = from.Flags;
                return;
            }

            flags = to.Flags;
            if (tick >= to.Tick)
            {
                feet = to.Position;
                yaw = to.YawDegrees;
                return;
            }

            var t = (tick - from.Tick) / (float)(to.Tick - from.Tick);
            feet = PoseInterpolation.Feet(from.Position, to.Position, t);
            yaw = PoseInterpolation.Yaw(from.YawDegrees, to.YawDegrees, t);
        }

        /// <summary>The hitbox pose of a zombie at a whole tick: what the server records and the client aims at.</summary>
        public static HitboxPose Pose(int index, int definition, in ZombieKey from, in ZombieKey to, LimbLoss loss, uint tick)
        {
            Sample(from, to, tick, out var feet, out var yaw, out var flags);
            return new HitboxPose
            {
                EntityId = CrowdIds.ToEntity(index),
                Feet = feet,
                Yaw = yaw,
                Body = ZombieHitShapes.Body(definition, ZombieSettings.Stance(loss, (flags & ZombieKeyFlags.Running) != 0)),
                Missing = (ushort)loss,
            };
        }
    }
}
