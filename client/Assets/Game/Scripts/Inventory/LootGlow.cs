using System.Collections.Generic;
using Game.Player;
using UnityEngine;

namespace Game.Inventory
{
    /// <summary>
    /// The beam and the ring that show from afar where loot lies, in the colour of its kind. One small mesh per colour and
    /// size, one shared material (<see cref="GameFeel.Beam"/>, which also makes it pulse and fade with the distance).
    /// </summary>
    public static class LootGlow
    {
        private const int RingSteps = 24;

        private static readonly Dictionary<(Color32, int), Mesh> Meshes = new Dictionary<(Color32, int), Mesh>();
        private static Material _material;

        /// <summary>One colour per kind, on the ground and on the inventory screen.</summary>
        public static Color ColourOf(ItemCategory category) => category switch
        {
            ItemCategory.Weapon => new Color(1f, 0.42f, 0.12f),
            ItemCategory.Ammo => new Color(1f, 0.85f, 0.25f),
            ItemCategory.Medical => new Color(1f, 0.3f, 0.35f),
            ItemCategory.Food => new Color(0.4f, 1f, 0.35f),
            ItemCategory.Drink => new Color(0.35f, 0.75f, 1f),
            ItemCategory.Backpack => new Color(0.3f, 0.6f, 1f),
            ItemCategory.Attachment => new Color(1f, 0.62f, 0.3f),
            ItemCategory.Armor => new Color(0.3f, 0.6f, 1f),
            ItemCategory.Helmet => new Color(0.3f, 0.6f, 1f),
            _ => new Color(0.8f, 0.9f, 1f),
        };

        /// <summary>Null without the effect material.</summary>
        public static GameObject Create(Transform parent, Color colour, float height, float radius)
        {
            var beam = GameFeel.Active.Beam;
            if (beam == null)
            {
                return null;
            }

            if (_material == null)
            {
                _material = new Material(beam) { mainTexture = FxTextures.Soft, hideFlags = HideFlags.HideAndDontSave };
            }

            var go = new GameObject("Glow");
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = MeshOf(colour, height, radius);
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = _material;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            r.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            return go;
        }

        private static Mesh MeshOf(Color32 colour, float height, float radius)
        {
            var key = (colour, Mathf.RoundToInt(height * 100f) * 1000 + Mathf.RoundToInt(radius * 100f));
            if (Meshes.TryGetValue(key, out var mesh) && mesh != null)
            {
                return mesh;
            }

            var points = new List<Vector3>();
            var colours = new List<Color32>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();

            void Point(Vector3 at, float alpha, Vector2 uv)
            {
                points.Add(at);
                colours.Add(new Color32(colour.r, colour.g, colour.b, (byte)Mathf.RoundToInt(255f * alpha)));
                uvs.Add(uv);
            }

            void Quad(int first)
            {
                triangles.AddRange(new[] { first, first + 1, first + 2, first + 2, first + 1, first + 3 });
            }

            // Two upright sheets, crossed: soft at the sides (the texture), gone at the top (the vertices).
            foreach (var side in new[] { Vector3.right, Vector3.forward })
            {
                var first = points.Count;
                foreach (var (y, alpha) in new[] { (0.02f, 0.6f), (0.35f, 0.32f), (1f, 0f) })
                {
                    var width = side * (radius * Mathf.Lerp(0.5f, 0.28f, y));
                    Point(Vector3.up * (y * height) - width, alpha, new Vector2(0f, 0.5f));
                    Point(Vector3.up * (y * height) + width, alpha, new Vector2(1f, 0.5f));
                }

                Quad(first);
                Quad(first + 2);
            }

            // A thin ring and a soft spot of light on the ground.
            foreach (var (inner, middle, outer, alpha) in new[] { (0.8f, 0.92f, 1f, 0.75f), (0f, 0.02f, 1.15f, 0.28f) })
            {
                var first = points.Count;
                for (var i = 0; i <= RingSteps; i++)
                {
                    var way = Quaternion.Euler(0f, 360f * i / RingSteps, 0f) * Vector3.forward * radius;
                    var lift = Vector3.up * 0.03f;
                    Point(way * inner + lift, inner > 0f ? 0f : alpha, new Vector2(0.5f, 0.5f));
                    Point(way * middle + lift, alpha, new Vector2(0.5f, 0.5f));
                    Point(way * outer + lift, 0f, new Vector2(0.5f, 0.5f));
                }

                for (var i = 0; i < RingSteps; i++)
                {
                    var a = first + i * 3;
                    foreach (var k in new[] { 0, 1 })
                    {
                        triangles.AddRange(new[] { a + k, a + k + 1, a + k + 3, a + k + 3, a + k + 1, a + k + 4 });
                    }
                }
            }

            mesh = new Mesh { name = "Loot glow", hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(points);
            mesh.SetColors(colours);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            mesh.UploadMeshData(true);
            Meshes[key] = mesh;
            return mesh;
        }
    }
}
