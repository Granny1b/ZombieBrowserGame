using System.Collections.Generic;
using System.IO;
using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// A copy of a body mesh with only what the game draws with. A browser bends every vertex on the processor, so what is in
    /// the mesh but not used costs time for each body: tangents, further texture coordinates, a third and fourth bone (ADR 028).
    /// </summary>
    public static class SlimMesh
    {
        /// <summary>Bones a vertex keeps, the strongest first.</summary>
        public const int Bones = 2;

        public static Mesh Of(Mesh source, bool tangents)
        {
            var mesh = Object.Instantiate(source);
            mesh.name = source.name;
            var perVertex = source.GetBonesPerVertex();
            var all = source.GetAllBoneWeights();
            var counts = new byte[perVertex.Length];
            var weights = new List<BoneWeight1>(perVertex.Length * Bones);
            var start = 0;
            for (var v = 0; v < perVertex.Length; v++)
            {
                // Unity keeps them sorted, the strongest first.
                var keep = Mathf.Min(perVertex[v], Bones);
                var sum = 0f;
                for (var i = 0; i < keep; i++)
                {
                    sum += all[start + i].weight;
                }

                for (var i = 0; i < keep; i++)
                {
                    var weight = all[start + i];
                    weight.weight /= sum;
                    weights.Add(weight);
                }

                counts[v] = (byte)keep;
                start += perVertex[v];
            }

            using (var c = new NativeArray<byte>(counts, Allocator.Temp))
            using (var w = new NativeArray<BoneWeight1>(weights.ToArray(), Allocator.Temp))
            {
                mesh.SetBoneWeights(c, w);
            }

            if (!tangents)
            {
                mesh.tangents = null;
            }

            for (var channel = 1; channel < 8; channel++)
            {
                mesh.SetUVs(channel, (List<Vector2>)null);
            }

            mesh.colors32 = null;
            MeshUtility.Optimize(mesh);
            return mesh;
        }

        /// <summary>
        /// Whether a normal map shows anywhere on the mesh: only that needs tangents. An atlas often has one that is flat almost
        /// everywhere. A map that cannot be read counts as one that shows.
        /// </summary>
        public static bool NeedsTangents(Mesh mesh, IEnumerable<Material> materials)
        {
            foreach (var material in materials)
            {
                foreach (var name in material != null ? material.GetTexturePropertyNames() : System.Array.Empty<string>())
                {
                    var map = name.Contains("Normal") || name.Contains("Bump") ? material.GetTexture(name) : null;
                    if (map != null && !FlatOn(mesh, AssetDatabase.GetAssetPath(map)))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool FlatOn(Mesh mesh, string path)
        {
            var picture = Picture(path);
            try
            {
                return picture != null && FlatOn(mesh, picture);
            }
            finally
            {
                Object.DestroyImmediate(picture);
            }
        }

        /// <summary>The picture in the file itself: the import may have packed it. Null when it cannot be read. Destroy it after use.</summary>
        public static Texture2D Picture(string path)
        {
            var picture = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            if (File.Exists(path) && picture.LoadImage(File.ReadAllBytes(path)))
            {
                return picture;
            }

            Object.DestroyImmediate(picture);
            return null;
        }

        /// <summary>Looks at a grid of points on every triangle.</summary>
        public static bool FlatOn(Mesh mesh, Texture2D map)
        {
            const int steps = 5, noise = 6;
            var uv = mesh.uv;
            var triangles = mesh.triangles;
            for (var i = 0; i + 2 < triangles.Length; i += 3)
            {
                Vector2 a = uv[triangles[i]], b = uv[triangles[i + 1]] - a, c = uv[triangles[i + 2]] - a;
                for (var u = 0; u <= steps; u++)
                {
                    for (var v = 0; u + v <= steps; v++)
                    {
                        var at = a + b * (u / (float)steps) + c * (v / (float)steps);
                        Color32 pixel = map.GetPixel(Mathf.FloorToInt(Mathf.Repeat(at.x, 1f) * map.width), Mathf.FloorToInt(Mathf.Repeat(at.y, 1f) * map.height));
                        if (Mathf.Abs(pixel.r - 127) > noise || Mathf.Abs(pixel.g - 127) > noise)
                        {
                            return false;
                        }
                    }
                }
            }

            return true;
        }
    }
}
