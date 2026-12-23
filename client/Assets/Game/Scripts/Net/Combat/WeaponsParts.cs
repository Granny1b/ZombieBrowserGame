using System;
using System.Collections.Generic;

namespace Game.Net.Combat
{
    /// <summary>
    /// What everybody is told about the parts on a player's four weapons (ADR 034): the slot in the hands, then the parts of
    /// each slot (<see cref="FittedParts"/>). Nothing at all for a player without parts.
    /// </summary>
    public static class WeaponsParts
    {
        private const int Slots = 4;

        /// <summary>Null when no weapon has a part. <paramref name="buffer"/> is used again.</summary>
        public static List<byte> Write(int slotInHands, ulong[] parts, List<byte> buffer)
        {
            if (Array.TrueForAll(parts, p => p == 0UL))
            {
                return null;
            }

            buffer.Clear();
            buffer.Add((byte)(slotInHands & 3));
            for (var slot = 0; slot < Slots; slot++)
            {
                FittedParts.Write(buffer, parts[slot]);
            }

            return buffer;
        }

        /// <summary>The slot in the hands, -1 when there is nothing (or nothing that can be read): then no weapon has parts.</summary>
        public static int TryRead(byte[] bytes, ulong[] parts)
        {
            Array.Clear(parts, 0, parts.Length);
            if (bytes == null || bytes.Length == 0 || bytes[0] >= Slots)
            {
                return -1;
            }

            var at = 1;
            for (var slot = 0; slot < Slots; slot++)
            {
                if (!FittedParts.TryRead(bytes, ref at, out parts[slot]))
                {
                    Array.Clear(parts, 0, parts.Length);
                    return -1;
                }
            }

            return bytes[0];
        }

        public static bool Same(List<byte> a, byte[] b)
        {
            if (a == null || b == null)
            {
                return a == null && b == null;
            }

            if (a.Count != b.Length)
            {
                return false;
            }

            for (var i = 0; i < b.Length; i++)
            {
                if (a[i] != b[i])
                {
                    return false;
                }
            }

            return true;
        }
    }
}
