using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Game.DevTools.ModelManager
{
    /// <summary>How heavy a model is and how large, counted from what it shows. Works on a prefab that is in no scene.</summary>
    public sealed class ModelFacts
    {
        public int Triangles;

        /// <summary>Different materials.</summary>
        public int Materials;

        /// <summary>Pieces the graphics card draws one after the other: every mesh counts once per material on it.</summary>
        public int Pieces;

        /// <summary>The pictures on it.</summary>
        public readonly HashSet<Texture> Pictures = new HashSet<Texture>();

        /// <summary>Metres: across, up, along.</summary>
        public Vector3 Size;

        /// <summary>Shown in pink, because a material or its shader is missing.</summary>
        public bool HasBrokenMaterial;

        public static ModelFacts Of(GameObject prefab)
        {
            var facts = new ModelFacts();
            var materials = new HashSet<Material>();
            var bounds = default(Bounds);
            var isFirst = true;
            var toRoot = prefab.transform.worldToLocalMatrix;
            foreach (var renderer in Shown(prefab))
            {
                var mesh = MeshOf(renderer);
                if (mesh != null)
                {
                    for (var i = 0; i < mesh.subMeshCount; i++)
                    {
                        facts.Triangles += (int)(mesh.GetIndexCount(i) / 3);
                    }

                    facts.Pieces += Mathf.Max(1, mesh.subMeshCount);

                    // A skin's own bounds are relative to its bone; its mesh lies as it was made, beside the root, but some are
                    // made in centimetres and only their bones bring them to metres.
                    var place = renderer is SkinnedMeshRenderer skin ? Matrix4x4.Scale(Vector3.one * SizeOf(skin, toRoot)) : toRoot * renderer.transform.localToWorldMatrix;
                    var box = GeometryUtility.CalculateBounds(Corners(mesh.bounds), place);
                    if (isFirst)
                    {
                        (bounds, isFirst) = (box, false);
                    }
                    else
                    {
                        bounds.Encapsulate(box);
                    }
                }
                else
                {
                    facts.Pieces++;
                }

                foreach (var material in renderer.sharedMaterials)
                {
                    if (material == null || material.shader == null || material.shader.name == "Hidden/InternalErrorShader")
                    {
                        facts.HasBrokenMaterial |= mesh != null;
                        continue;
                    }

                    if (materials.Add(material))
                    {
                        facts.Pictures.UnionWith(PicturesOf(material));
                    }
                }
            }

            facts.Materials = materials.Count;
            facts.Size = isFirst ? Vector3.zero : bounds.size;
            return facts;
        }

        /// <summary>
        /// Read from the file, never with Material.GetTexture: that makes URP work out the drawing order anew, and a material with
        /// an order of its own would be saved with another one (the blood stains are such).
        /// </summary>
        private static IEnumerable<Texture> PicturesOf(Material material)
        {
            using var file = new SerializedObject(material);
            var entries = file.FindProperty("m_SavedProperties.m_TexEnvs");
            for (var i = 0; i < entries.arraySize; i++)
            {
                var entry = entries.GetArrayElementAtIndex(i);
                if (entry.FindPropertyRelative("second.m_Texture").objectReferenceValue is Texture picture &&
                    material.shader.FindPropertyIndex(entry.FindPropertyRelative("first").stringValue) >= 0)
                {
                    yield return picture;
                }
            }
        }

        /// <summary>How much larger a skin is drawn than its mesh was made.</summary>
        private static float SizeOf(SkinnedMeshRenderer skin, Matrix4x4 toRoot)
        {
            var (bones, binds) = (skin.bones, skin.sharedMesh.bindposes);
            for (var i = 0; i < bones.Length && i < binds.Length; i++)
            {
                var size = bones[i] != null ? Mathf.Pow(Mathf.Abs((toRoot * bones[i].localToWorldMatrix * binds[i]).determinant), 1f / 3f) : 0f;
                if (size > 0f)
                {
                    return size;
                }
            }

            return 1f;
        }

        /// <summary>
        /// The longest side in pixels of the largest picture that is not in <paramref name="known"/>, as a browser gets it.
        /// </summary>
        public int LargestPicture(ICollection<Texture> known = null) =>
            Pictures.Where(p => p != null && (known == null || !known.Contains(p))).Select(InBrowser).DefaultIfEmpty(0).Max();

        private static int InBrowser(Texture picture)
        {
            var pixels = Mathf.Max(picture.width, picture.height);
            if (AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(picture)) is TextureImporter importer)
            {
                var web = importer.GetPlatformTextureSettings("WebGL");
                return Mathf.Min(pixels, web.overridden ? web.maxTextureSize : importer.maxTextureSize);
            }

            return pixels;
        }

        /// <summary>What a player would see of it: nothing that is switched off, and only the closest of several levels of detail.</summary>
        public static IEnumerable<Renderer> Shown(GameObject prefab)
        {
            var far = new HashSet<Renderer>(prefab.GetComponentsInChildren<LODGroup>(true)
                .SelectMany(g => g.GetLODs().Skip(1).SelectMany(l => l.renderers).Except(g.GetLODs().Take(1).SelectMany(l => l.renderers))));
            return prefab.GetComponentsInChildren<Renderer>(true).Where(r => r.enabled && !far.Contains(r) && IsOn(r.transform, prefab.transform));
        }

        private static bool IsOn(Transform t, Transform root)
        {
            for (; t != null; t = t.parent)
            {
                if (!t.gameObject.activeSelf && t != root)
                {
                    return false;
                }

                if (t == root)
                {
                    return true;
                }
            }

            return true;
        }

        public static Mesh MeshOf(Renderer renderer) => renderer is SkinnedMeshRenderer skin ? skin.sharedMesh
            : renderer is MeshRenderer && renderer.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;

        private static Vector3[] Corners(Bounds b)
        {
            var corners = new Vector3[8];
            for (var i = 0; i < 8; i++)
            {
                corners[i] = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2 & 1) * 2 - 1));
            }

            return corners;
        }
    }
}
