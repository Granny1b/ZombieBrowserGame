using System.Collections.Generic;
using System.Linq;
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

        /// <summary>The longest side of the largest picture on it, in pixels.</summary>
        public int LargestPicture;

        /// <summary>Metres: across, up, along.</summary>
        public Vector3 Size;

        /// <summary>Shown in pink, because a material or its shader is missing.</summary>
        public bool HasBrokenMaterial;

        public static ModelFacts Of(GameObject prefab)
        {
            var facts = new ModelFacts();
            var materials = new HashSet<Material>();
            var pictures = new HashSet<Texture>();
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

                    // A skin's own bounds are relative to its bone; its mesh lies as it was made, beside the root.
                    var place = renderer is SkinnedMeshRenderer ? Matrix4x4.identity : toRoot * renderer.transform.localToWorldMatrix;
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
                        pictures.UnionWith(material.GetTexturePropertyNameIDs().Select(material.GetTexture).Where(t => t != null));
                    }
                }
            }

            facts.Materials = materials.Count;
            facts.LargestPicture = pictures.Count == 0 ? 0 : pictures.Max(p => Mathf.Max(p.width, p.height));
            facts.Size = isFirst ? Vector3.zero : bounds.size;
            return facts;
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
