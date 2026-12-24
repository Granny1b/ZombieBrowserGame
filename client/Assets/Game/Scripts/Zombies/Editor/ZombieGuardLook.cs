using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core;
using Game.DevTools.Editor;
using UnityEditor;
using UnityEngine;

namespace Game.Zombies.Editor
{
    /// <summary>
    /// Makes the local copy of one of the artist's district characters that the game draws (ADR 038). The originals use a blood
    /// shader with a second texture and second UVs, which the page would have to load for a few zombies: the copy has URP's plain
    /// Lit material with the same picture, and meshes with only what that draws. All of them share one material.
    /// </summary>
    public static class ZombieGuardLook
    {
        private const string Folder = LocalAssetRegistrySetup.LocalFolder + "/Zombies";
        private const string Lit = "Universal Render Pipeline/Lit";

        public static AssetRegistry.Entry Build(string id, GameObject original)
        {
            Directory.CreateDirectory(Folder);
            var body = Object.Instantiate(original);
            try
            {
                body.name = id;
                var meshes = new Dictionary<Mesh, Mesh>();
                var file = $"{Folder}/{id}_Meshes.asset";
                AssetDatabase.DeleteAsset(file);
                foreach (var component in body.GetComponentsInChildren<Component>(true))
                {
                    if (component is Transform) continue;
                    using var data = new SerializedObject(component);
                    var changed = false;
                    for (var at = data.GetIterator(); at.Next(true);)
                    {
                        if (at.propertyType != SerializedPropertyType.ObjectReference) continue;
                        if (at.objectReferenceValue is Mesh mesh)
                        {
                            at.objectReferenceValue = Lighter(mesh, meshes, file);
                            changed = true;
                        }
                        else if (at.objectReferenceValue is Material material && material.shader.name != Lit)
                        {
                            at.objectReferenceValue = Plain(material);
                            changed = true;
                        }
                    }

                    if (changed) data.ApplyModifiedPropertiesWithoutUndo();
                }

                AssetDatabase.SaveAssets();
                var prefab = PrefabUtility.SaveAsPrefabAsset(body, $"{Folder}/{id}.prefab");
                return new AssetRegistry.Entry
                {
                    Id = id, Prefab = prefab, Scale = 1f, Data = ZombieMeshBankBuilder.Build(id, prefab, new[] { original }, plain: true),
                };
            }
            finally
            {
                Object.DestroyImmediate(body);
            }
        }

        private static Mesh Lighter(Mesh source, Dictionary<Mesh, Mesh> done, string file)
        {
            if (done.TryGetValue(source, out var copy)) return copy;
            done[source] = copy = ZombieMeshBankBuilder.Lighten(source, 0, bare: true); // near ones are drawn with two bones as well
            if (done.Count == 1) AssetDatabase.CreateAsset(copy, file);
            else AssetDatabase.AddObjectToAsset(copy, file);
            return copy;
        }

        /// <summary>The same picture without blood on it.</summary>
        private static Material Plain(Material source)
        {
            var path = $"{Folder}/{source.name}_Plain.mat";
            var plain = AssetDatabase.LoadAssetAtPath<Material>(path);
            var texture = new[] { "_Albedo_Map", "_BaseMap", "_MainTex" }.Where(source.HasTexture).Select(source.GetTexture).FirstOrDefault(t => t != null);
            if (texture == null) Debug.LogWarning($"[Zombies] {source.name} ({source.shader.name}) has no picture that is known here.");
            if (plain == null) AssetDatabase.CreateAsset(plain = new Material(Shader.Find(Lit)), path);
            plain.SetTexture("_BaseMap", texture);
            plain.SetFloat("_Smoothness", source.HasFloat("_Smoothness") ? source.GetFloat("_Smoothness") : 0.2f);
            plain.SetFloat("_Metallic", 0f);
            EditorUtility.SetDirty(plain);
            return plain;
        }
    }
}
