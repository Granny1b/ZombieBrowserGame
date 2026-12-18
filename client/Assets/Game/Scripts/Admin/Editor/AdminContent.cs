using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.DevTools.Editor;
using Game.Inventory;
using Game.Inventory.Editor;
using UnityEditor;
using UnityEngine;

namespace Game.Admin.Editor
{
    /// <summary>The crates of the admin panel: the first ones, and the checks of the inspector.</summary>
    public static class AdminContent
    {
        public const string Folder = "Assets/Game/Content/Admin/Resources";
        public const string Path = Folder + "/" + AdminCrates.ResourcePath + ".asset";

        /// <summary>Creates them when they are missing. Crates that exist belong to the owner and stay as they are.</summary>
        [MenuItem("Tools/Setup/Create Admin Content", priority = 8)]
        public static AdminCrates Ensure()
        {
            var crates = AssetDatabase.LoadAssetAtPath<AdminCrates>(Path);
            if (crates != null)
            {
                return crates;
            }

            Directory.CreateDirectory(Folder);
            crates = ScriptableObject.CreateInstance<AdminCrates>();
            crates.Crates = new[]
            {
                Crate("Food and bandages", ("food.beans", 5), ("med.bandage", 5), ("med.medkit", 2), ("drink.water", 5)),
                Crate("Ammunition", ("ammo.9mm", 60), ("ammo.45acp", 60), ("ammo.556", 90), ("ammo.762", 60), ("ammo.12g", 30)),
                Crate("Carbine", ("weapon.ar_carbine", 1), ("ammo.556", 120)),
                Crate("Sniper rifle", ("weapon.sniper_bolt", 1), ("ammo.762", 40)),
                Crate("Shotgun and axe", ("weapon.shotgun_pump", 1), ("ammo.12g", 40), ("weapon.melee_fireaxe", 1)),
                Crate("Armor and backpack", ("helmet.combat", 1), ("armor.vest_light", 1), ("backpack.large", 1)),
            };
            AssetDatabase.CreateAsset(crates, Path);
            AssetDatabase.SaveAssets();
            return crates;
        }

        public static void CreateFromCommandLine() => EditorTaskRunner.Run("Create Admin Content", () =>
        {
            var problems = Problems(Ensure());
            if (problems.Count > 0)
            {
                throw new System.InvalidOperationException(string.Join("\n", problems));
            }
        });

        public static Dictionary<string, ItemDefinition> Items()
        {
            var items = ItemContentGenerator.LoadItems().Items;
            return items != null ? items.Items.Where(i => i != null).ToDictionary(i => i.Id) : new Dictionary<string, ItemDefinition>();
        }

        public static List<string> Problems(AdminCrates crates)
        {
            var items = Items();
            return crates.Validate(id => id != null && items.ContainsKey(id));
        }

        private static AdminCrate Crate(string name, params (string Id, int Amount)[] items) => new AdminCrate
        {
            Name = name, Items = items.Select(i => new AdminCrateItem { ItemId = i.Id, Amount = i.Amount }).ToArray(),
        };
    }

    /// <summary>Shows what each crate weighs and what is wrong with it.</summary>
    [CustomEditor(typeof(AdminCrates))]
    public sealed class AdminCratesEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            var crates = (AdminCrates)target;
            var items = AdminContent.Items();
            EditorGUILayout.Space();
            foreach (var crate in crates.Crates)
            {
                var grams = crate.Items.Sum(i => i.ItemId != null && items.TryGetValue(i.ItemId, out var item) ? (long)item.WeightGrams * i.Amount : 0L);
                EditorGUILayout.LabelField(crate.Name, $"{grams / 1000f:0.#} kg, {crate.Items.Length} things");
            }

            foreach (var problem in crates.Validate(id => id != null && items.ContainsKey(id)))
            {
                EditorGUILayout.HelpBox(problem, MessageType.Error);
            }
        }
    }
}
