using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.DevTools.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Zombies.Editor
{
    /// <summary>
    /// Makes the lighter meshes of one zombie type into one local asset (ADR 026): reads them from the artist's prefab
    /// variants <c>&lt;prefab&gt;_LOD1..3</c> and copies them without the vertex data the game never uses. Only the copies are
    /// referenced, so a build gets neither the variants nor a look that no definition wears.
    /// </summary>
    public static class ZombieMeshBankBuilder
    {
        private const string Folder = LocalAssetRegistrySetup.LocalFolder + "/Zombies";

        /// <param name="looks">The prefabs whose variants hold a style each.</param>
        /// <param name="plain">The prefab has a plain material whatever the variants have.</param>
        /// <returns>Null when this PC has none of the variants: the original meshes are drawn at every distance.</returns>
        public static ZombieMeshBank Build(string id, GameObject prefab, IReadOnlyList<GameObject> looks, bool plain = false)
        {
            var bodies = new Mesh[ZombieMeshBank.Levels * ZombieAnatomy.Styles * ZombieMeshBank.Slots];
            var gear = new Dictionary<Mesh, Mesh[]>();
            var copies = new Dictionary<Mesh, Mesh>();
            var bytes = new long[ZombieMeshBank.Levels + 1];
            for (var level = 1; level <= ZombieMeshBank.Levels; level++)
            {
                foreach (var look in looks)
                {
                    var variant = ZombieLocalLook.Find($"{look.name}_LOD{level}");
                    if (variant == null)
                    {
                        Debug.Log($"[Zombies] no {look.name}_LOD{level}: {id} keeps its original mesh there.");
                        continue;
                    }

                    var bare = plain || PlainMaterials(variant);
                    var meshes = Meshes(variant.GetComponent<ModularZombie>());
                    var originals = Meshes(look.GetComponent<ModularZombie>());
                    for (var at = 0; at < meshes.Length; at++)
                    {
                        // A variant holds the lighter meshes of the style it wears; the rest are still the originals.
                        if (meshes[at] == null || meshes[at] == originals[at]) continue;
                        if (originals[at] != null && !originals[at].bindposes.SequenceEqual(meshes[at].bindposes))
                        {
                            Debug.LogWarning($"[Zombies] {variant.name}: {meshes[at].name} has other bones than {originals[at].name}; the original stays.");
                            continue;
                        }

                        bodies[(level - 1) * meshes.Length + at] = Copy(meshes[at], level, bare, copies, ref bytes[level]);
                    }

                    if (look != prefab) continue;
                    foreach (var filter in look.GetComponentsInChildren<MeshFilter>(true))
                    {
                        var path = AnimationUtility.CalculateTransformPath(filter.transform, look.transform);
                        var lighter = variant.transform.Find(path)?.GetComponent<MeshFilter>()?.sharedMesh;
                        if (filter.sharedMesh == null || lighter == null || lighter == filter.sharedMesh) continue;
                        if (gear.TryGetValue(filter.sharedMesh, out var known) && known[level - 1] != null) continue; // a mesh worn twice
                        if (!gear.TryGetValue(filter.sharedMesh, out var levels)) gear[filter.sharedMesh] = levels = new Mesh[ZombieMeshBank.Levels];
                        levels[level - 1] = Copy(lighter, level, bare, copies, ref bytes[level]);
                    }
                }
            }

            if (copies.Count == 0)
            {
                return null;
            }

            // A new asset every time: values copied over an existing mesh can leave its old vertex buffer behind.
            Directory.CreateDirectory(Folder);
            var file = $"{Folder}/{id}.asset";
            AssetDatabase.DeleteAsset(file);
            var bank = ScriptableObject.CreateInstance<ZombieMeshBank>();
            bank.Configure(Meshes(prefab.GetComponent<ModularZombie>()), bodies, gear.Select(g => new ZombieMeshBank.Gear { Original = g.Key, Lighter = g.Value }).ToArray());
            AssetDatabase.CreateAsset(bank, file);
            foreach (var mesh in copies.Values) AssetDatabase.AddObjectToAsset(mesh, bank);
            EditorUtility.SetDirty(bank);
            Debug.Log($"[Zombies] {id}: {copies.Count} lighter meshes in {file}, " +
                      $"{string.Join(" + ", bytes.Skip(1).Select(b => $"{b / 1024}"))} KB before compression (local only)");
            return bank;
        }

        /// <summary>Its meshes in the order of <see cref="ZombieMeshBank.Index"/> for one level.</summary>
        private static Mesh[] Meshes(ModularZombie body)
        {
            var meshes = new Mesh[ZombieAnatomy.Styles * ZombieMeshBank.Slots];
            using var data = new SerializedObject(body);
            for (var style = 0; style < ZombieAnatomy.Styles; style++)
            {
                for (var part = 0; part < ZombieAnatomy.Count; part++)
                {
                    meshes[ZombieMeshBank.Index(1, style, part)] = data.FindProperty(
                        $"slots.Array.data[{part}].variants.Array.data[{style}]")?.objectReferenceValue as Mesh;
                }

                meshes[ZombieMeshBank.Index(1, style, ZombieAnatomy.Count)] = data.FindProperty(
                    $"presets.Array.data[{style}]")?.objectReferenceValue as Mesh;
            }

            return meshes;
        }

        /// <summary>Tangents are only read by a normal map, the second UVs only by a material that masks or bakes with them.</summary>
        private static bool PlainMaterials(GameObject look)
        {
            foreach (var material in look.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials).Where(m => m != null).Distinct())
            {
                if (material.shader.name == "Universal Render Pipeline/Lit" && material.shaderKeywords.Length == 0 && material.GetTexture("_BumpMap") == null) continue;
                Debug.LogWarning($"[Zombies] {look.name}: {material.name} ({material.shader.name}, {string.Join(" ", material.shaderKeywords)}) may use tangents or second UVs; its meshes keep them.");
                return false;
            }

            return true;
        }

        private static Mesh Copy(Mesh source, int level, bool bare, Dictionary<Mesh, Mesh> copies, ref long bytes)
        {
            if (copies.TryGetValue(source, out var copy)) return copy;
            copy = copies[source] = Lighten(source, level, bare);
            for (var stream = 0; stream < copy.vertexBufferCount; stream++) bytes += (long)copy.GetVertexBufferStride(stream) * copy.vertexCount;
            bytes += copy.triangles.Length * (copy.indexFormat == IndexFormat.UInt16 ? 2 : 4);
            return copy;
        }

        /// <summary>The same shape with only what is drawn. <paramref name="bare"/>: without tangents, second UVs and colours.</summary>
        public static Mesh Lighten(Mesh source, int level, bool bare)
        {
            var copy = new Mesh { name = source.name, indexFormat = source.vertexCount > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            copy.SetVertices(source.vertices);
            copy.SetNormals(source.normals);
            var uv = new List<Vector4>();
            for (var channel = 0; channel < (bare ? 1 : 2); channel++)
            {
                source.GetUVs(channel, uv);
                if (uv.Count > 0) copy.SetUVs(channel, uv.ConvertAll(v => (Vector2)v));
            }

            if (!bare && source.HasVertexAttribute(VertexAttribute.Tangent)) copy.SetTangents(source.tangents);
            if (!bare && source.HasVertexAttribute(VertexAttribute.Color)) copy.SetColors(source.colors32);
            if (source.bindposeCount > 0)
            {
                TrimBones(source, copy, ZombieMeshBank.BonesPerVertex(level));
                copy.bindposes = source.bindposes;
            }

            copy.subMeshCount = source.subMeshCount;
            for (var i = 0; i < source.subMeshCount; i++) copy.SetTriangles(source.GetTriangles(i), i, false);
            copy.bounds = source.bounds;
            copy.UploadMeshData(false); // stays readable: WebGL skins on the CPU
            return copy;
        }

        /// <summary>The strongest bones only, as many as the renderer uses at this level anyway.</summary>
        private static void TrimBones(Mesh source, Mesh copy, int most)
        {
            var counts = source.GetBonesPerVertex();
            var weights = source.GetAllBoneWeights();
            var newCounts = new Unity.Collections.NativeArray<byte>(counts.Length, Unity.Collections.Allocator.Temp);
            var kept = new List<BoneWeight1>(counts.Length * most);
            for (int vertex = 0, at = 0; vertex < counts.Length; at += counts[vertex++])
            {
                // Unity keeps them from strong to weak.
                var count = Mathf.Min(most, counts[vertex]);
                var sum = 0f;
                for (var i = 0; i < count; i++) sum += weights[at + i].weight;
                for (var i = 0; i < count; i++) kept.Add(new BoneWeight1 { boneIndex = weights[at + i].boneIndex, weight = weights[at + i].weight / sum });
                newCounts[vertex] = (byte)count;
            }

            using var all = new Unity.Collections.NativeArray<BoneWeight1>(kept.ToArray(), Unity.Collections.Allocator.Temp);
            copy.SetBoneWeights(newCounts, all);
            newCounts.Dispose();
        }
    }
}
