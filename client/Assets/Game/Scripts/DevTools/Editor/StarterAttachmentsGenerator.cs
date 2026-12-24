using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Net.Combat;
using Game.Weapons;
using UnityEditor;
using UnityEngine;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Makes the first attachments and their catalog (ADR 031) under <see cref="Folder"/>. Only what is missing: an existing
    /// asset keeps its values, and an existing catalog only gets new parts at its end.
    /// </summary>
    public static class StarterAttachmentsGenerator
    {
        public const string Folder = "Assets/Game/Content/Attachments";
        public const string CatalogPath = Folder + "/Resources/" + AttachmentCatalog.ResourcePath + ".asset";

        public const string VisualsPath = Folder + "/AttachmentVisuals.asset";

        /// <summary>In catalog order: append only.</summary>
        public static readonly string[] Ids =
        {
            "attachment.scope_long", "attachment.scope_medium", "attachment.sight_red_dot", "attachment.silencer",
            "attachment.brake", "attachment.grip_vertical", "attachment.magazine_large", "attachment.stock_metal",
        };

        [MenuItem("Tools/Setup/Create Starter Attachments", priority = 4)]
        public static void CreateFromMenu() => EditorTaskRunner.Run("Create Starter Attachments", () => Ensure());

        public static void CreateFromCommandLine() => EditorTaskRunner.Run("Create Starter Attachments", () =>
        {
            var weapons = AssetDatabase.LoadAssetAtPath<WeaponCatalog>(StarterWeaponsGenerator.CatalogPath);
            var problems = Ensure().Validate(weapons);
            foreach (var problem in problems)
            {
                Debug.LogWarning("[Attachments] " + problem);
            }

            Debug.Log($"[Attachments] {Ids.Length} starter parts, {problems.Count} problem(s)");
        });

        public static AttachmentCatalog Ensure()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CatalogPath) ?? Folder);
            AssetDatabase.Refresh();
            var parts = new List<AttachmentDefinition>();
            foreach (var id in Ids)
            {
                var path = $"{Folder}/{id}.asset";
                var part = AssetDatabase.LoadAssetAtPath<AttachmentDefinition>(path);
                if (part == null)
                {
                    part = ScriptableObject.CreateInstance<AttachmentDefinition>();
                    Fill(part, id);
                    AssetDatabase.CreateAsset(part, path);
                }

                parts.Add(part);
            }

            var catalog = AssetDatabase.LoadAssetAtPath<AttachmentCatalog>(CatalogPath);
            var isNew = catalog == null;
            if (isNew)
            {
                catalog = ScriptableObject.CreateInstance<AttachmentCatalog>();
                catalog.Standards = new[] { new AttachmentCatalog.Standard { Class = WeaponClass.Sniper, Part = parts[0] } };
                AssetDatabase.CreateAsset(catalog, CatalogPath);
            }

            catalog.Attachments = catalog.Attachments.Concat(parts.Except(catalog.Attachments)).ToArray();
            catalog.Visuals = EnsureVisuals();
            EditorUtility.SetDirty(catalog);
            AssetDatabase.SaveAssets();
            return catalog;
        }

        // The models, by name in the owner's packs (paid art is never referenced), and the places on the weapons' models.
        private const string Military = "PolygonMilitary", Apocalypse = "PolygonApocalypse";

        private static readonly AttachmentVisualDefinition.Model[] Models =
        {
            Look("attachment.scope_long", Apocalypse, "SM_Wep_Mod_Attach_Scope_05"),
            Look("attachment.scope_medium", Military, "SM_Wep_Mod_Scope_02"),
            Look("attachment.sight_red_dot", Military, "SM_Wep_Mod_Reddot_03"),
            Look("attachment.silencer", Apocalypse, "SM_Wep_Mod_Attach_Silencer_03"),
            Look("attachment.brake", Military, "SM_Wep_Mod_MuzzleBrake_01"),
            Look("attachment.grip_vertical", Apocalypse, "SM_Wep_Mod_Attach_Handle_07"),
            Look("attachment.magazine_large", Military, "SM_Wep_Mod_A_Mag_02"),
            Look("attachment.stock_metal", Apocalypse, "SM_Wep_Mod_Stock_04"),
        };

        private static readonly AttachmentVisualDefinition.Mount[] Mounts =
        {
            On("weapon.pistol_light", AttachmentSlotFlags.Optic, 0.071f, 0.005f, 0.7f),
            On("weapon.pistol_light", AttachmentSlotFlags.Muzzle, 0.055f, 0.2f, 0.75f),
            On("weapon.pistol_heavy", AttachmentSlotFlags.Optic, 0.092f, 0.14f, 0.7f),
            On("weapon.pistol_heavy", AttachmentSlotFlags.Muzzle, 0.075f, 0.315f, 0.8f),
            On("weapon.shotgun_pump", AttachmentSlotFlags.Optic, 0.082f, 0.17f),
            On("weapon.shotgun_pump", AttachmentSlotFlags.Stock, -0.012f, 0f),
            On("weapon.ar_carbine", AttachmentSlotFlags.Optic, 0.147f, 0.08f),
            On("weapon.ar_carbine", AttachmentSlotFlags.Muzzle, 0.102f, 0.62f),
            On("weapon.ar_carbine", AttachmentSlotFlags.Grip, 0.073f, 0.42f),
            On("weapon.ar_carbine", AttachmentSlotFlags.Magazine, 0.05f, 0.165f),
            On("weapon.ar_battle", AttachmentSlotFlags.Optic, 0.138f, 0.08f),
            On("weapon.ar_battle", AttachmentSlotFlags.Muzzle, 0.088f, 0.705f),
            On("weapon.ar_battle", AttachmentSlotFlags.Grip, 0.021f, 0.38f),
            On("weapon.ar_battle", AttachmentSlotFlags.Magazine, 0.03f, 0.19f),
            On("weapon.sniper_bolt", AttachmentSlotFlags.Optic, 0.044f, 0.145f), // where the model's own scope was
            On("weapon.sniper_bolt", AttachmentSlotFlags.Muzzle, 0.045f, 0.95f),
        };

        private static AttachmentVisualDefinition.Model Look(string id, string pack, string prefab, float scale = 0f) =>
            new AttachmentVisualDefinition.Model { ModelId = id, PackName = pack, PrefabName = prefab, Scale = scale };

        private static AttachmentVisualDefinition.Mount On(string weapon, AttachmentSlotFlags slot, float y, float z, float scale = 0f) =>
            new AttachmentVisualDefinition.Mount { WeaponModelId = weapon, Slot = slot, Position = new Vector3(0f, y, z), Scale = scale };

        /// <summary>Like the parts: what is there keeps its values, what is missing is added.</summary>
        private static AttachmentVisualDefinition EnsureVisuals()
        {
            var visuals = AssetDatabase.LoadAssetAtPath<AttachmentVisualDefinition>(VisualsPath);
            if (visuals == null)
            {
                visuals = ScriptableObject.CreateInstance<AttachmentVisualDefinition>();
                AssetDatabase.CreateAsset(visuals, VisualsPath);
            }

            visuals.Models = visuals.Models.Concat(Models.Where(m => !visuals.Models.Any(v => v.ModelId == m.ModelId))).ToArray();
            visuals.Mounts = visuals.Mounts.Concat(Mounts.Where(m => !visuals.TryFindMount(m.WeaponModelId, m.Slot, out _))).ToArray();
            EditorUtility.SetDirty(visuals);
            return visuals;
        }

        public static void Fill(AttachmentDefinition a, string id)
        {
            var guns = new[] { WeaponClass.Pistol, WeaponClass.Shotgun, WeaponClass.AssaultRifle, WeaponClass.Sniper };
            var rifles = new[] { WeaponClass.AssaultRifle, WeaponClass.Sniper };
            a.Id = id;
            a.ModelId = id;
            a.IconId = "icon." + id;
            switch (id)
            {
                case "attachment.scope_long":
                    Part(a, "Long-range scope", AttachmentSlotFlags.Optic, WeaponClass.Sniper);
                    a.Zooms = new[] { 4f, 8f };
                    a.Effects.Handling = 100;
                    break;
                case "attachment.scope_medium":
                    Part(a, "Rifle scope", AttachmentSlotFlags.Optic, rifles);
                    a.Zooms = new[] { 2.5f };
                    break;
                case "attachment.sight_red_dot":
                    Part(a, "Red dot sight", AttachmentSlotFlags.Optic, guns);
                    a.Effects.Spread = -100;
                    a.Effects.Handling = -50;
                    break;
                case "attachment.silencer":
                    Part(a, "Silencer", AttachmentSlotFlags.Muzzle, WeaponClass.Pistol, WeaponClass.AssaultRifle, WeaponClass.Sniper);
                    a.Effects.Noise = -700;
                    a.Effects.Damage = -80;
                    a.Effects.Handling = 50;
                    a.Effects.Silenced = true;
                    break;
                case "attachment.brake":
                    Part(a, "Muzzle brake", AttachmentSlotFlags.Muzzle, rifles);
                    a.Effects.Recoil = -200;
                    a.Effects.Noise = 200;
                    break;
                case "attachment.grip_vertical":
                    Part(a, "Vertical grip", AttachmentSlotFlags.Grip, WeaponClass.AssaultRifle);
                    a.Effects.Recoil = -120;
                    a.Effects.Bloom = -100;
                    break;
                case "attachment.magazine_large":
                    Part(a, "Large magazine", AttachmentSlotFlags.Magazine, WeaponClass.AssaultRifle);
                    a.Effects.MagazineRounds = 10;
                    a.Effects.Reload = 150;
                    break;
                case "attachment.stock_metal": // the rifles have one that is part of their model
                    Part(a, "Metal stock", AttachmentSlotFlags.Stock, WeaponClass.Shotgun);
                    a.Effects.Recoil = -150;
                    a.Effects.Handling = 80;
                    break;
            }
        }

        private static void Part(AttachmentDefinition a, string name, AttachmentSlotFlags slot, params WeaponClass[] classes)
        {
            a.DisplayName = name;
            a.Slot = slot;
            a.Classes = classes;
        }
    }
}
