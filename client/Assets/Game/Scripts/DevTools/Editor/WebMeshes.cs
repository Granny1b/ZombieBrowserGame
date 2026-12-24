using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Lighter shapes for the browser's version of a scene (ADR 008, addition of 2026-12-24). A readable mesh stays in main
    /// memory after the graphics card has it, and the merged ones of a map carry tangents and texture coordinates their material
    /// never reads. The scene gets copies without both; the assets stay as they are. What a collider, a particle system or a
    /// script uses is left alone.
    /// </summary>
    public static class WebMeshes
    {
        /// <summary>Readable meshes of one file that nobody needs are worth a warning from here on, bytes in the build.</summary>
        public const long WorthAWarning = 2L * 1024 * 1024;

        /// <summary>
        /// What a shader graph may consist of so that we know what it reads of a mesh: its place, its normal, the first texture
        /// coordinates, and tangents only to turn a normal map. Another node (vertex colour, a sub graph, custom code) may read
        /// more. These are the ones of the packs' common graph, read on 2026-12-24. Add one only after looking at what it reads.
        /// </summary>
        private static readonly HashSet<string> PlainNodes = new HashSet<string>(StringComparer.Ordinal)
        {
            "BlockNode", "BranchNode", "MultiplyNode", "NormalStrengthNode", "PropertyNode", "SampleTexture2DNode", "SplitNode",
        };

        private static readonly Regex Node = new Regex("\"m_Type\": \"[\\w.]*?(\\w+Node)\"");
        private static readonly Regex OtherChannel = new Regex("\"m_Channel\": [1-9]");

        /// <summary>The readable meshes that had to stay in the scenes of this build: file and id in it.</summary>
        private static readonly HashSet<(string Path, long Id)> Kept = new HashSet<(string, long)>();

        /// <summary>What <see cref="Lighten"/> did.</summary>
        public sealed class Result
        {
            /// <summary>Meshes that no longer stay in main memory, and readable ones that something needs.</summary>
            public int Lightened, StillReadable;

            /// <summary>Size of the lightened meshes, bytes.</summary>
            public long Before, After;

            /// <summary>Shaders we know too little about: their meshes kept every channel.</summary>
            public readonly SortedSet<string> UnknownShaders = new SortedSet<string>(StringComparer.Ordinal);

            public override string ToString() =>
                $"{Lightened} meshes no longer stay in main memory ({Before / 1048576f:0.0} MB), {(Before - After) / 1048576f:0.0} MB of them were " +
                $"tangents, texture coordinates and colours nobody reads; {StillReadable} stay readable for colliders, particles or scripts" +
                (UnknownShaders.Count > 0 ? $"; every channel kept for {string.Join(", ", UnknownShaders)}" : string.Empty);
        }

        /// <summary>Gives the renderers below <paramref name="roots"/> lighter copies of their readable meshes.</summary>
        /// <param name="isPlain">Whether a shader reads no more of a mesh than <see cref="IsPlain(string)"/> allows.</param>
        public static Result Lighten(IReadOnlyCollection<GameObject> roots, Func<Shader, bool> isPlain)
        {
            var result = new Result();
            var needed = NeededReadable(roots);
            var users = new Dictionary<Mesh, List<MeshFilter>>();
            foreach (var filter in roots.SelectMany(r => r.GetComponentsInChildren<MeshFilter>(true)))
            {
                var mesh = filter.sharedMesh;
                if (mesh == null || !mesh.isReadable || !filter.TryGetComponent<MeshRenderer>(out _) || IsBuiltIn(mesh))
                {
                    continue;
                }

                if (!users.TryGetValue(mesh, out var list))
                {
                    users.Add(mesh, list = new List<MeshFilter>());
                }

                list.Add(filter);
            }

            var plain = new Dictionary<Shader, bool>();
            var pictures = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
            try
            {
                foreach (var (mesh, filters) in users)
                {
                    if (needed.Contains(mesh))
                    {
                        result.StillReadable++;
                        continue;
                    }

                    var renderers = filters.ConvertAll(f => f.GetComponent<MeshRenderer>());
                    var materials = renderers.SelectMany(r => r.sharedMaterials).Where(m => m != null).Distinct().ToList();
                    var onlyDrawn = materials.Count > 0 && !renderers.Any(HasLightmap);
                    foreach (var shader in materials.Select(m => m.shader).Distinct())
                    {
                        if (!plain.TryGetValue(shader, out var known))
                        {
                            plain.Add(shader, known = isPlain(shader));
                        }

                        onlyDrawn &= known;
                        if (!known && HasExtras(mesh))
                        {
                            result.UnknownShaders.Add(shader.name);
                        }
                    }

                    var tangents = !onlyDrawn || mesh.HasVertexAttribute(VertexAttribute.Tangent) && materials.Any(m => ShowsNormals(mesh, m, pictures));
                    var lighter = Lighter(mesh, tangents, !onlyDrawn);
                    filters.ForEach(f => f.sharedMesh = lighter);
                    result.Lightened++;
                    result.Before += Bytes(mesh);
                    result.After += Bytes(lighter);
                }
            }
            finally
            {
                foreach (var picture in pictures.Values.Where(p => p != null))
                {
                    Object.DestroyImmediate(picture);
                }
            }

            return result;
        }

        /// <summary>The same shape, no longer readable.</summary>
        /// <param name="others">Also with vertex colours and all texture coordinates after the first.</param>
        public static Mesh Lighter(Mesh source, bool tangents, bool others)
        {
            var mesh = Object.Instantiate(source);
            mesh.name = source.name;
            if (!tangents)
            {
                mesh.tangents = null;
            }

            if (!others)
            {
                mesh.colors32 = null;
                for (var channel = 1; channel < 8; channel++)
                {
                    mesh.SetUVs(channel, (List<Vector2>)null);
                }
            }

            using var data = new SerializedObject(mesh); // UploadMeshData would do it at once and may let go of what the build still has to write
            data.FindProperty("m_IsReadable").boolValue = false;
            data.ApplyModifiedPropertiesWithoutUndo();
            return mesh;
        }

        private static bool HasExtras(Mesh mesh) =>
            mesh.HasVertexAttribute(VertexAttribute.Tangent) || mesh.HasVertexAttribute(VertexAttribute.TexCoord1);

        private static bool HasLightmap(MeshRenderer renderer) =>
            IsLightmap(renderer.lightmapIndex) || IsLightmap(renderer.realtimeLightmapIndex) || renderer.additionalVertexStreams != null;

        private static bool IsLightmap(int index) => index >= 0 && index < 0xFFFE; // the last two mean none

        /// <summary>Unity's own cube, sphere and so on are in every build once: no copies of them.</summary>
        private static bool IsBuiltIn(Mesh mesh) => AssetDatabase.GetAssetPath(mesh).StartsWith("Library/", StringComparison.Ordinal);

        private static long Bytes(Mesh mesh)
        {
            long bytes = 0;
            for (var stream = 0; stream < mesh.vertexBufferCount; stream++)
            {
                bytes += (long)mesh.GetVertexBufferStride(stream) * mesh.vertexCount;
            }

            for (var part = 0; part < mesh.subMeshCount; part++)
            {
                bytes += mesh.GetIndexCount(part) * (mesh.indexFormat == IndexFormat.UInt16 ? 2 : 4);
            }

            return bytes;
        }

        /// <summary>
        /// The meshes that must stay readable: colliders are cooked in the browser, particles are spread over a shape there, and a
        /// script that refers to a mesh may read it.
        /// </summary>
        private static HashSet<Mesh> NeededReadable(IReadOnlyCollection<GameObject> roots)
        {
            var needed = new HashSet<Mesh>();
            foreach (var component in roots.SelectMany(r => r.GetComponentsInChildren<Component>(true)))
            {
                switch (component)
                {
                    case MeshCollider collider:
                        Need(collider.sharedMesh);
                        break;
                    case ParticleSystem particles:
                        var shape = particles.shape;
                        Need(shape.mesh);
                        Need(shape.meshRenderer != null && shape.meshRenderer.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null);
                        break;
                    case ParticleSystemRenderer particles:
                        var meshes = new Mesh[particles.meshCount];
                        particles.GetMeshes(meshes);
                        Array.ForEach(meshes, Need);
                        break;
                    case SkinnedMeshRenderer skin:
                        Need(skin.sharedMesh);
                        break;
                    case MonoBehaviour script when script != null:
                        using (var data = new SerializedObject(script))
                        {
                            for (var property = data.GetIterator(); property.Next(true);)
                            {
                                if (property.propertyType == SerializedPropertyType.ObjectReference)
                                {
                                    Need(property.objectReferenceValue as Mesh);
                                }
                            }
                        }

                        break;
                }
            }

            return needed;

            void Need(Mesh mesh)
            {
                if (mesh == null)
                {
                    return;
                }

                needed.Add(mesh);
                if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out _, out long id))
                {
                    Kept.Add((AssetDatabase.GetAssetPath(mesh), id));
                }
            }
        }

        // ---------------------------------------------------------------- what a material reads

        /// <summary>Whether we know that a shader reads nothing special: only a shader graph can be looked through.</summary>
        public static bool IsPlain(Shader shader)
        {
            var path = AssetDatabase.GetAssetPath(shader);
            return path.EndsWith(".shadergraph", StringComparison.OrdinalIgnoreCase) && File.Exists(path) && IsPlain(File.ReadAllText(path));
        }

        /// <summary>Looks through the text of a shader graph (<see cref="PlainNodes"/>).</summary>
        public static bool IsPlain(string graph)
        {
            var nodes = Node.Matches(graph);
            return nodes.Count > 0 && nodes.Cast<Match>().All(m => PlainNodes.Contains(m.Groups[1].Value)) && !OtherChannel.IsMatch(graph);
        }

        /// <summary>Whether a normal map shows anywhere on the mesh. In doubt it does.</summary>
        private static bool ShowsNormals(Mesh mesh, Material material, Dictionary<string, Texture2D> pictures)
        {
            var shader = material.shader;
            for (var i = 0; i < shader.GetPropertyCount(); i++)
            {
                var name = shader.GetPropertyName(i);
                if (shader.GetPropertyType(i) != ShaderPropertyType.Texture ||
                    (shader.GetPropertyFlags(i) & ShaderPropertyFlags.Normal) == 0 && !name.Contains("Normal") && !name.Contains("Bump"))
                {
                    continue;
                }

                var map = material.GetTexture(name);
                if (map == null)
                {
                    if (shader.GetPropertyTextureDefaultName(i) != "bump")
                    {
                        return true; // what it shows without a picture is not flat
                    }

                    continue;
                }

                if (!mesh.HasVertexAttribute(VertexAttribute.TexCoord0) || material.GetTextureScale(name) != Vector2.one || material.GetTextureOffset(name) != Vector2.zero)
                {
                    return true;
                }

                var path = AssetDatabase.GetAssetPath(map);
                if (!pictures.TryGetValue(path, out var picture))
                {
                    pictures.Add(path, picture = SlimMesh.Picture(path));
                }

                if (picture == null || !SlimMesh.FlatOn(mesh, picture))
                {
                    return true;
                }
            }

            return false;
        }

        // ---------------------------------------------------------------- after the build

        /// <summary>
        /// Warns about files whose readable meshes are in a browser build although nothing in its scenes needs them. Bodies do
        /// not count: the browser bends them on the processor, and zombies are cut from theirs.
        /// </summary>
        internal static void Check(BuildReport report, string tag)
        {
            var packed = report.packedAssets.SelectMany(f => f.contents).Where(c => c.type == typeof(Mesh) && !string.IsNullOrEmpty(c.sourceAssetPath))
                .GroupBy(c => c.sourceAssetPath).Select(g => (g.Key, g.Count(), g.Sum(c => (long)c.packedSize)));
            var kept = Kept.GroupBy(k => k.Path).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
            var found = Unneeded(packed, kept, HasReadable);
            Kept.Clear();
            if (found.Count > 0)
            {
                Debug.LogWarning($"{tag} readable meshes that nobody needs are in this browser build and stay in its main memory (ADR 008): {string.Join(", ", found)}");
            }
            else
            {
                Debug.Log($"{tag} no file has readable meshes of {WorthAWarning / 1048576} MB or more that nobody needs");
            }
        }

        /// <summary>The files with more meshes in the build than were kept on purpose, if that is worth a warning.</summary>
        public static List<string> Unneeded(IEnumerable<(string Path, int Count, long Bytes)> packed, IReadOnlyDictionary<string, int> kept, Func<string, bool> hasReadable)
        {
            var found = new List<string>();
            foreach (var (path, count, bytes) in packed)
            {
                var extra = count - (kept.TryGetValue(path, out var needed) ? needed : 0);
                var size = extra > 0 ? bytes * extra / count : 0;
                if (size >= WorthAWarning && !path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase) && hasReadable(path))
                {
                    found.Add($"{path} ({extra} meshes, {size / 1048576f:0.0} MB)");
                }
            }

            return found;
        }

        private static bool HasReadable(string path) => AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Any(m => m.isReadable && m.bindposeCount == 0);
    }
}
