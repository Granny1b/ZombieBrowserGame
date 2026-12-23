using System;
using UnityEngine;

namespace Game.Zombies.Server
{
    /// <summary>
    /// Who stands near whom, for the zombies that push each other apart (ADR 025). Filled once per tick with where everybody
    /// is going; a zombie that takes its next step later in the same tick is found with <see cref="Margin"/> to spare. Nothing
    /// is allocated after <see cref="Begin"/>.
    /// </summary>
    internal sealed class ZombieGrid
    {
        private const float CellSize = 2f;

        /// <summary>Added to a search: further than one step of a zombie with a player near.</summary>
        private const float Margin = 1f;

        private int[] _first = Array.Empty<int>(); // of each bucket, -1 = none
        private int[] _next = Array.Empty<int>(); // of each zombie: the one after it in its bucket
        private int[] _x = Array.Empty<int>();
        private int[] _z = Array.Empty<int>();
        private int _mask;

        public void Begin(int capacity)
        {
            var buckets = 16;
            while (buckets < capacity * 2) buckets *= 2;
            _first = new int[buckets];
            _next = new int[capacity];
            _x = new int[capacity];
            _z = new int[capacity];
            _mask = buckets - 1;
            Clear();
        }

        public void Clear() => Array.Fill(_first, -1);

        public void Add(int index, Vector3 at)
        {
            var x = _x[index] = Cell(at.x);
            var z = _z[index] = Cell(at.z);
            var bucket = Bucket(x, z);
            _next[index] = _first[bucket];
            _first[bucket] = index;
        }

        /// <summary>The indexes of all that may be within <paramref name="radius"/> of a place, and some more; how many.</summary>
        public int Near(Vector3 at, float radius, int[] into)
        {
            var reach = radius + Margin;
            int x0 = Cell(at.x - reach), x1 = Cell(at.x + reach), z0 = Cell(at.z - reach), z1 = Cell(at.z + reach);
            var count = 0;
            for (var x = x0; x <= x1; x++)
            {
                for (var z = z0; z <= z1; z++)
                {
                    for (var i = _first[Bucket(x, z)]; i >= 0; i = _next[i])
                    {
                        // Two cells can share a bucket.
                        if (_x[i] == x && _z[i] == z) into[count++] = i;
                    }
                }
            }

            return count;
        }

        private static int Cell(float metres) => Mathf.FloorToInt(metres / CellSize);

        private int Bucket(int x, int z) => (x * 73856093 ^ z * 19349663) & _mask;
    }
}
