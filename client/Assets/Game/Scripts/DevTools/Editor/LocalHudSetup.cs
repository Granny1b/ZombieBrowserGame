using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Maps the owner's Field Kit HUD art in the git-ignored local registry override (<see cref="HudSkinIds.FieldKit"/> and
    /// the starter weapons' <c>icon.weapon.*</c> ids), so <see cref="GameHud"/> uses it on this PC. Writes only under
    /// <see cref="HudFolder"/>: a copy of the art prefab without the parts the game does not bind
    /// (<see cref="FieldKitView.Strip"/>; their pictures then stay out of the WebGL download) and one small UI prefab per
    /// weapon and item icon. The art is found by name in the paid folders; nothing committed references it, and the dedicated
    /// server build moves the override aside as for the character (<see cref="LocalAssetBuildRules"/>). Run it again after
    /// the art prefab changed. <c>Tools &gt; Setup &gt; Create Local Asset Registry</c> runs it too.
    /// </summary>
    public static class LocalHudSetup
    {
        public const string HudFolder = LocalAssetRegistrySetup.LocalFolder + "/Hud";

        /// <summary>The art prefab's name (looked up under the paid folders).</summary>
        public const string FieldKitPrefabName = "HUD_FieldKit";

        /// <summary>Icon id -> sprite name in Synty Interface Apocalypse HUD (names only, looked up locally).</summary>
        public static readonly (string IconId, string Sprite)[] WeaponIcons =
        {
            ("icon.weapon.ar_carbine", "ICON_SM_Wep_AssaultRifle_03"),
            ("icon.weapon.ar_battle", "ICON_SM_Wep_AssaultRifle_01"),
            ("icon.weapon.pistol_light", "ICON_SM_Wep_Pistol_01"),
            ("icon.weapon.pistol_heavy", "ICON_SM_Wep_Pistol_Heavy_01"),
            ("icon.weapon.shotgun_pump", "ICON_SM_Wep_Shotgun_01_Heist"),
            ("icon.weapon.sniper_bolt", "ICON_SM_Wep_HuntingRifle_01"),
            ("icon.weapon.melee_fireaxe", "ICON_SM_Wep_FireAxe_01"),
        };

        /// <summary>The same for the items that are not weapons.</summary>
        public static readonly (string IconId, string Sprite)[] ItemIcons =
        {
            ("icon.ammo.9mm", "ICON_SM_Wep_Pistol_Ammo_Box_01"),
            ("icon.ammo.45acp", "ICON_SM_Item_Ammo_9mm_Open_01"),
            ("icon.ammo.12g", "ICON_SM_Wep_Shotgun_Ammo_Box_01"),
            ("icon.ammo.556", "ICON_SM_Prop_Ammo_Box_01"),
            ("icon.ammo.762", "ICON_SM_Prop_AmmoBox_04"),
            ("icon.backpack.small", "ICON_SM_Chr_Attach_Backpack_Small_01"),
            ("icon.backpack.medium", "ICON_SM_Chr_Attach_Backpack_01"),
            ("icon.backpack.large", "ICON_SM_Chr_Attach_Backpack_Large_01"),
            ("icon.armor.vest_light", "ICON_SM_PickUp_Armor_01"),
            ("icon.helmet.combat", "ICON_SM_Char_Attach_Helmet_01"),
            ("icon.med.bandage", "ICON_SM_Item_HealthKit_01"),
            ("icon.food.beans", "ICON_SM_Item_Can_04"),
        };

        /// <summary>Icons are drawn about 100 pixels large: a small copy saves most of the download and the memory.</summary>
        private const int IconPixels = 256;

        private const string Tag = "[Local HUD]";

        [MenuItem("Tools/Setup/Add Field Kit HUD To Local Registry", priority = 5)]
        public static void CreateFromMenu() => EditorTaskRunner.Run("Add Field Kit HUD", Create);

        /// <summary>Batch-mode entry point.</summary>
        public static void CreateFromCommandLine() => EditorTaskRunner.Run("Add Field Kit HUD", Create);

        private static void Create()
        {
            LocalAssetBuildRules.RestoreAfterServerBuild();
            LocalAssetRegistrySetup.EnsureFolder(LocalAssetRegistrySetup.ResourcesFolder);
            var registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>(LocalAssetRegistrySetup.RegistryPath);
            if (registry == null)
            {
                registry = ScriptableObject.CreateInstance<AssetRegistry>();
                AssetDatabase.CreateAsset(registry, LocalAssetRegistrySetup.RegistryPath);
            }

            if (!AddTo(registry))
            {
                throw new InvalidOperationException(
                    $"No usable {FieldKitPrefabName}.prefab under {string.Join(", ", LocalAssetBuildRules.PaidAssetRoots)} (see the warnings above).");
            }
        }

        /// <summary>Adds or refreshes the HUD entries; false (with a warning) when the art is missing or does not fit.</summary>
        internal static bool AddTo(AssetRegistry registry)
        {
            var source = LocalAssetRegistrySetup.FindByName<GameObject>(FieldKitPrefabName, "t:Prefab", ".prefab");
            if (source == null)
            {
                Debug.LogWarning($"{Tag} {FieldKitPrefabName}.prefab is not on this PC: {WithoutNewKit(registry)}.");
                return false;
            }

            var problem = FieldKitView.Problem(source.transform);
            if (problem != null)
            {
                Debug.LogWarning($"{Tag} {AssetDatabase.GetAssetPath(source)}: {problem}; {WithoutNewKit(registry)}.");
                return false;
            }

            LocalAssetRegistrySetup.EnsureFolder(HudFolder);
            Set(registry, HudSkinIds.FieldKit, SaveStrippedCopy(source));

            var missing = new List<string>();
            var icons = WeaponIcons.Concat(ItemIcons).ToArray();
            LocalAssetRegistrySetup.EnsureFolder(HudFolder + "/Icons");
            foreach (var (iconId, spriteName) in icons)
            {
                var sprite = LocalAssetRegistrySetup.FindByName<Sprite>(spriteName, "t:Sprite", ".png");
                if (sprite == null)
                {
                    missing.Add(spriteName);
                    continue;
                }

                Set(registry, iconId, SaveIcon(iconId, SmallCopy(iconId, sprite)));
            }

            EditorUtility.SetDirty(registry);
            AssetDatabase.SaveAssets();
            AssetRegistry.ResetLocalOverrideCache();
            Debug.Log($"{Tag} {LocalAssetRegistrySetup.RegistryPath}: {HudSkinIds.FieldKit} -> {source.name} (stripped copy in {HudFolder}), " +
                      $"{icons.Length - missing.Count} of {icons.Length} item icons" +
                      (missing.Count > 0 ? $"; not found: {string.Join(", ", missing)}" : string.Empty) + ". All of it is git-ignored.");
            return true;
        }

        private static string WithoutNewKit(AssetRegistry registry) =>
            registry.TryGet(HudSkinIds.FieldKit, out var entry) && entry.Prefab != null
                ? "the copy made earlier stays in use"
                : "the HUD stays plain";

        private static void Set(AssetRegistry registry, string id, GameObject prefab) =>
            registry.Set(new AssetRegistry.Entry { Id = id, Prefab = prefab, Scale = 1f });

        private static GameObject SaveStrippedCopy(GameObject source)
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(source);
            try
            {
                PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                FieldKitView.Strip(instance);

                // The example items: the game puts its own weapon icons in these.
                foreach (var image in instance.GetComponentsInChildren<Image>(true))
                {
                    if (image.name == "Icon")
                    {
                        image.sprite = null;
                        image.enabled = false;
                    }
                }

                foreach (var splash in instance.GetComponentsInChildren<RawImage>(true))
                {
                    if (splash.texture == null)
                    {
                        Debug.LogWarning($"{Tag} '{splash.name}' has lost its texture: the injury flash shows without it.");
                    }
                }

                return Save(instance, HudSkinIds.FieldKit);
            }
            finally
            {
                Object.DestroyImmediate(instance);
            }
        }

        private static Sprite SmallCopy(string iconId, Sprite sprite)
        {
            var path = $"{HudFolder}/Icons/{iconId}.png";
            AssetDatabase.DeleteAsset(path);
            if (!AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(sprite), path) || !(AssetImporter.GetAtPath(path) is TextureImporter importer))
            {
                throw new InvalidOperationException($"Could not copy {sprite.name} to {path}.");
            }

            importer.maxTextureSize = IconPixels;
            importer.mipmapEnabled = true; // drawn smaller than it is
            foreach (var platform in new[] { "Standalone", "WebGL" })
            {
                var settings = importer.GetPlatformTextureSettings(platform);
                settings.maxTextureSize = IconPixels;
                importer.SetPlatformTextureSettings(settings);
            }

            importer.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Sprite>(path);
        }

        private static GameObject SaveIcon(string iconId, Sprite sprite)
        {
            var go = new GameObject(iconId, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            try
            {
                var image = go.GetComponent<Image>();
                image.sprite = sprite;
                image.preserveAspect = true;
                image.raycastTarget = false;
                return Save(go, iconId);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        private static GameObject Save(GameObject instance, string id)
        {
            var path = $"{HudFolder}/{id}.prefab";
            var prefab = PrefabUtility.SaveAsPrefabAsset(instance, path, out var saved);
            if (!saved || prefab == null)
            {
                throw new InvalidOperationException($"Could not save {path}.");
            }

            return prefab;
        }
    }
}
