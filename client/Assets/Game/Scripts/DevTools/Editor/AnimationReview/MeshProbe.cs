using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace Game.DevTools.AnimationReview
{
    /// <summary>
    /// Signed distance from points to a triangle mesh: closest triangle for the size, generalized winding number for the sign,
    /// so it works on models made of several closed pieces and on a body whose hands were cut away.
    /// </summary>
    public sealed class MeshProbe
    {
        private readonly List<Vector3> _a = new List<Vector3>();
        private readonly List<Vector3> _b = new List<Vector3>();
        private readonly List<Vector3> _c = new List<Vector3>();
        private Bounds _bounds;

        public int Triangles => _a.Count;

        public Bounds Bounds => _bounds;

        public void Clear()
        {
            _a.Clear();
            _b.Clear();
            _c.Clear();
        }

        /// <summary>False for a triangle without an area, which is left out.</summary>
        public bool Add(Vector3 a, Vector3 b, Vector3 c)
        {
            if (Vector3.Cross(b - a, c - a).sqrMagnitude < 1e-16f)
            {
                return false;
            }

            if (_a.Count == 0)
            {
                _bounds = new Bounds(a, Vector3.zero);
            }

            _bounds.Encapsulate(a);
            _bounds.Encapsulate(b);
            _bounds.Encapsulate(c);
            _a.Add(a);
            _b.Add(b);
            _c.Add(c);
            return true;
        }

        /// <summary>Metres to the surface, negative inside. Points further than <paramref name="far"/> from the bounds give <paramref name="far"/>.</summary>
        public float Distance(Vector3 p, float far = 0.25f)
        {
            if (_a.Count == 0 || _bounds.SqrDistance(p) > far * far)
            {
                return far;
            }

            var best = float.MaxValue;
            var winding = 0f;
            for (var i = 0; i < _a.Count; i++)
            {
                var a = _a[i] - p;
                var b = _b[i] - p;
                var c = _c[i] - p;
                best = Mathf.Min(best, ClosestSqr(a, b, c));
                float la = a.magnitude, lb = b.magnitude, lc = c.magnitude;
                var det = Vector3.Dot(a, Vector3.Cross(b, c));
                var div = la * lb * lc + Vector3.Dot(a, b) * lc + Vector3.Dot(b, c) * la + Vector3.Dot(c, a) * lb;
                winding += Mathf.Atan2(det, div);
            }

            var distance = Mathf.Sqrt(best);
            return Mathf.Abs(winding) / (2f * Mathf.PI) > 0.5f ? -distance : Mathf.Min(far, distance);
        }

        /// <summary>The deepest of <paramref name="points"/> inside this mesh (metres, 0 = none) and which one.</summary>
        public float Deepest(IReadOnlyList<Vector3> points, out Vector3 where)
        {
            var distances = new float[points.Count];
            Parallel.For(0, points.Count, i => distances[i] = _bounds.Contains(points[i]) ? Distance(points[i]) : 1f);
            var deepest = 0f;
            where = default;
            for (var i = 0; i < distances.Length; i++)
            {
                if (-distances[i] > deepest)
                {
                    deepest = -distances[i];
                    where = points[i];
                }
            }

            return deepest;
        }

        /// <summary>How deep each point is inside (metres, 0 = outside).</summary>
        public float[] Depths(IReadOnlyList<Vector3> points)
        {
            var depths = new float[points.Count];
            Parallel.For(0, points.Count, i => depths[i] = _bounds.Contains(points[i]) ? Mathf.Max(0f, -Distance(points[i])) : 0f);
            return depths;
        }

        /// <summary>The triangle nearest to <paramref name="p"/>.</summary>
        public int Nearest(Vector3 p)
        {
            var best = float.MaxValue;
            var nearest = 0;
            for (var i = 0; i < _a.Count; i++)
            {
                var d = ClosestSqr(_a[i] - p, _b[i] - p, _c[i] - p);
                if (d < best)
                {
                    best = d;
                    nearest = i;
                }
            }

            return nearest;
        }

        /// <summary>True when a triangle is between <paramref name="from"/> and <paramref name="to"/>.</summary>
        public bool Blocks(Vector3 from, Vector3 to)
        {
            var d = to - from;
            for (var i = 0; i < _a.Count; i++)
            {
                var e1 = _b[i] - _a[i];
                var e2 = _c[i] - _a[i];
                var p = Vector3.Cross(d, e2);
                var det = Vector3.Dot(e1, p);
                if (Mathf.Abs(det) < 1e-12f)
                {
                    continue;
                }

                var s = from - _a[i];
                var u = Vector3.Dot(s, p) / det;
                if (u < 0f || u > 1f)
                {
                    continue;
                }

                var q = Vector3.Cross(s, e1);
                var v = Vector3.Dot(d, q) / det;
                var t = Vector3.Dot(e2, q) / det;
                if (v >= 0f && u + v <= 1f && t > 1e-4f && t < 0.999f)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Squared distance from the origin to a triangle (Ericson).</summary>
        private static float ClosestSqr(Vector3 a, Vector3 b, Vector3 c)
        {
            var ab = b - a;
            var ac = c - a;
            float d1 = -Vector3.Dot(ab, a), d2 = -Vector3.Dot(ac, a);
            if (d1 <= 0f && d2 <= 0f)
            {
                return a.sqrMagnitude;
            }

            float d3 = -Vector3.Dot(ab, b), d4 = -Vector3.Dot(ac, b);
            if (d3 >= 0f && d4 <= d3)
            {
                return b.sqrMagnitude;
            }

            var vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f)
            {
                return (a + ab * (d1 / (d1 - d3))).sqrMagnitude;
            }

            float d5 = -Vector3.Dot(ab, c), d6 = -Vector3.Dot(ac, c);
            if (d6 >= 0f && d5 <= d6)
            {
                return c.sqrMagnitude;
            }

            var vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f)
            {
                return (a + ac * (d2 / (d2 - d6))).sqrMagnitude;
            }

            var va = d3 * d6 - d5 * d4;
            if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f)
            {
                return (b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6)))).sqrMagnitude;
            }

            var denominator = 1f / (va + vb + vc);
            return (a + ab * (vb * denominator) + ac * (vc * denominator)).sqrMagnitude;
        }
    }
}
