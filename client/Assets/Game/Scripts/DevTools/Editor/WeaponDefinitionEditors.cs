using System.Collections.Generic;
using Game.Net;
using Game.Net.Combat;
using Game.Weapons;
using UnityEditor;
using UnityEngine;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Inspectors for the weapon content (ADR 005, round 1): the default fields plus validation, the hash and, for
    /// weapons, the baked tick timings and a shots-to-kill / TTK table computed by the game's own models
    /// (<see cref="TtkModel"/>). The full Weapon Creator window with plots, publish and pull is round 3.
    /// </summary>
    [CustomEditor(typeof(WeaponDefinition))]
    public sealed class WeaponDefinitionEditor : UnityEditor.Editor
    {
        private static readonly int[] TableDistancesCm = { 1000, 3000, 8000 };

        public override void OnInspectorGUI()
        {
            var weapon = (WeaponDefinition)target;
            var catalog = WeaponInspectors.CatalogOf(weapon);
            var rules = catalog != null ? catalog.BakeRules() : CombatRulesSettings.Default;
            var ammo = catalog != null ? catalog.FindAmmo(weapon.AmmoId) : WeaponInspectors.FindAmmo(weapon.AmmoId);

            EditorGUILayout.HelpBox(
                "Shared weapon content (ADR 005): integer units (ms, permille, millidegrees, cm, centi-HP). Its gameplay " +
                "values are part of the weapon content hash in the [Defs] line; presentation ids are not. " +
                (catalog != null ? $"Checked against '{catalog.name}'." : "Not in any catalog: checked against the default rules."),
                MessageType.Info);
            EditorGUILayout.LabelField($"Hash {StableHash.Format(weapon.ComputeHash())}", EditorStyles.boldLabel);
            WeaponInspectors.Problems(weapon.Validate(rules, ammo));
            EditorGUILayout.Space();

            serializedObject.Update();
            DrawDefaultInspector();
            serializedObject.ApplyModifiedProperties();

            EditorGUILayout.Space();
            var s = weapon.Bake(rules, ammo);
            EditorGUILayout.LabelField("Baked (30 Hz ticks)", EditorStyles.boldLabel);
            using (new EditorGUI.IndentLevelScope())
            {
                EditorGUILayout.LabelField("Semi / burst rate", $"{s.SemiRpm} / {s.BurstRpm} RPM, burst cooldown {s.BurstCooldownTicks} ticks");
                EditorGUILayout.LabelField("Reload", s.PerShellReload
                    ? $"per shell: {s.ReloadStartTicks} + {s.ReloadPerRoundTicks} per round + {s.ReloadEndTicks} ticks"
                    : $"tactical {s.ReloadTacticalTicks}, empty {s.ReloadEmptyTicks} ticks");
                EditorGUILayout.LabelField("Equip / holster", $"{s.EquipTicks} / {s.HolsterTicks} ticks");
                if (s.IsMelee)
                {
                    EditorGUILayout.LabelField("Swing", $"windup {s.WindupTicks}, active {s.ActiveTicks}, recovery {s.RecoveryTicks} ticks");
                }

                if (s.Projectile)
                {
                    EditorGUILayout.LabelField("Projectile",
                        $"flight to 100 m {ProjectileModel.TicksToReach(s, 10000)} ticks, max {s.MaxFlightTicks} ticks, " +
                        $"zero rise {ProjectileModel.ZeroRiseCmPerS(s)} cm/s");
                }
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField($"Torso / head shots to kill and TTK ({rules.MaxHealthCentiHp / 100} HP, no armor)", EditorStyles.boldLabel);
            using (new EditorGUI.IndentLevelScope())
            {
                foreach (var d in TableDistancesCm)
                {
                    var fraction = s.PelletCount > 1 ? rules.PelletHitPermille(d) : 1000;
                    var torso = TtkModel.ShotsToKill(s, rules.MaxHealthCentiHp, HitboxRegion.Torso, d, fraction);
                    var head = TtkModel.ShotsToKill(s, rules.MaxHealthCentiHp, HitboxRegion.Head, d, fraction);
                    var ttk = TtkModel.MinTtkMs(s, rules.MaxHealthCentiHp, HitboxRegion.Torso, d, fraction);
                    EditorGUILayout.LabelField($"{d / 100} m" + (s.PelletCount > 1 ? $" ({fraction / 10f:0.#}% pellets)" : string.Empty),
                        $"torso {Shots(torso)} ({(ttk >= 0 ? ttk + " ms" : "not within a magazine")}), head {Shots(head)}");
                }
            }

            EditorGUILayout.Space();
            if (GUILayout.Button("Reset to ADR starter values") &&
                System.Array.IndexOf(StarterWeaponsGenerator.WeaponIds, weapon.Id) >= 0 &&
                EditorUtility.DisplayDialog("Reset", $"Reset {weapon.Id} to the ADR 005 starter values?", "Reset", "Cancel"))
            {
                Undo.RecordObject(weapon, "Reset weapon");
                StarterWeaponsGenerator.FillWeapon(weapon, weapon.Id);
                EditorUtility.SetDirty(weapon);
            }
        }

        private static string Shots(int shots) => shots == int.MaxValue ? "never" : shots.ToString();
    }

    [CustomEditor(typeof(AmmoDefinition))]
    public sealed class AmmoDefinitionEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var ammo = (AmmoDefinition)target;
            EditorGUILayout.LabelField($"Hash {StableHash.Format(ammo.ComputeHash())}", EditorStyles.boldLabel);
            WeaponInspectors.Problems(ammo.Validate());
            serializedObject.Update();
            DrawDefaultInspector();
            serializedObject.ApplyModifiedProperties();
        }
    }

    [CustomEditor(typeof(CombatRulesDefinition))]
    public sealed class CombatRulesDefinitionEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var rules = (CombatRulesDefinition)target;
            EditorGUILayout.HelpBox("Combat rules (ADR 005 W29): part of the weapon content hash.", MessageType.Info);
            EditorGUILayout.LabelField($"Hash {StableHash.Format(rules.ComputeHash())}", EditorStyles.boldLabel);
            WeaponInspectors.Problems(rules.Validate());
            serializedObject.Update();
            DrawDefaultInspector();
            serializedObject.ApplyModifiedProperties();
            if (GUILayout.Button("Reset to defaults") &&
                EditorUtility.DisplayDialog("Reset to defaults", $"Reset {rules.name} to the ADR 005 values?", "Reset", "Cancel"))
            {
                Undo.RecordObject(rules, "Reset to defaults");
                rules.ResetToDefaults();
                EditorUtility.SetDirty(rules);
            }
        }
    }

    [CustomEditor(typeof(WeaponCatalog))]
    public sealed class WeaponCatalogEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var catalog = (WeaponCatalog)target;
            EditorGUILayout.HelpBox(
                "The weapon content the bootstrap references. Append new weapons at the end: the index is what the wire " +
                "carries. The hash covers weapons and ammo (sorted by id) and the rules.", MessageType.Info);
            EditorGUILayout.LabelField(WeaponCatalog.Describe(catalog), EditorStyles.boldLabel);
            WeaponInspectors.Problems(catalog.Validate());
            serializedObject.Update();
            DrawDefaultInspector();
            serializedObject.ApplyModifiedProperties();
        }
    }

    [CustomEditor(typeof(StarterKitDefinition))]
    public sealed class StarterKitDefinitionEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var kit = (StarterKitDefinition)target;
            WeaponInspectors.Problems(kit.Validate(WeaponInspectors.CatalogOf(kit)));
            serializedObject.Update();
            DrawDefaultInspector();
            serializedObject.ApplyModifiedProperties();
        }
    }

    [CustomEditor(typeof(WeaponVisualDefinition))]
    public sealed class WeaponVisualDefinitionEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            EditorGUILayout.HelpBox("Client-only presentation, not hashed. Prefab names only, never paths or GUIDs.", MessageType.Info);
            WeaponInspectors.Problems(((WeaponVisualDefinition)target).Validate());
            serializedObject.Update();
            DrawDefaultInspector();
            serializedObject.ApplyModifiedProperties();
        }
    }

    internal static class WeaponInspectors
    {
        public static void Problems(List<string> problems)
        {
            if (problems.Count == 0)
            {
                EditorGUILayout.HelpBox("Valid.", MessageType.None);
                return;
            }

            foreach (var problem in problems)
            {
                EditorGUILayout.HelpBox(problem, MessageType.Warning);
            }
        }

        /// <summary>The first catalog in the project that lists <paramref name="weapon"/>.</summary>
        public static WeaponCatalog CatalogOf(WeaponDefinition weapon)
        {
            foreach (var catalog in Catalogs())
            {
                if (catalog.Weapons != null && System.Array.IndexOf(catalog.Weapons, weapon) >= 0)
                {
                    return catalog;
                }
            }

            return null;
        }

        public static WeaponCatalog CatalogOf(StarterKitDefinition kit)
        {
            foreach (var catalog in Catalogs())
            {
                if (catalog.StarterKit == kit)
                {
                    return catalog;
                }
            }

            return null;
        }

        public static AmmoDefinition FindAmmo(string id)
        {
            foreach (var guid in AssetDatabase.FindAssets("t:" + nameof(AmmoDefinition)))
            {
                var ammo = AssetDatabase.LoadAssetAtPath<AmmoDefinition>(AssetDatabase.GUIDToAssetPath(guid));
                if (ammo != null && ammo.Id == id)
                {
                    return ammo;
                }
            }

            return null;
        }

        private static IEnumerable<WeaponCatalog> Catalogs()
        {
            foreach (var guid in AssetDatabase.FindAssets("t:" + nameof(WeaponCatalog)))
            {
                var catalog = AssetDatabase.LoadAssetAtPath<WeaponCatalog>(AssetDatabase.GUIDToAssetPath(guid));
                if (catalog != null)
                {
                    yield return catalog;
                }
            }
        }
    }
}
