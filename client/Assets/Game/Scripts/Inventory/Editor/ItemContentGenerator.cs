using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.DevTools.Editor;
using Game.Inventory.Match;
using Game.Inventory.Server;
using Game.Net;
using Game.Weapons;
using UnityEditor;
using UnityEngine;

namespace Game.Inventory.Editor
{
    /// <summary>
    /// Creates the items and loot tables of ADR 007 ("Starting values") when they are missing. An asset that exists keeps
    /// its values (a weapon's item follows its weapon, <see cref="WeaponItemSync"/>), and an existing catalog only gets the
    /// items it lacks, at the end. ADR 023: a usable item whose use values are all zero gets the ADR's (D7 to D10), and the
    /// loot rows of a new item are added to the existing tables in the run that adds the item to the catalog. Batch (also
    /// creates the survival rules): <c>-executeMethod Game.Inventory.Editor.ItemContentGenerator.CreateFromCommandLine</c>.
    /// </summary>
    public static class ItemContentGenerator
    {
        public const string Folder = "Assets/Game/Content/Items";
        public const string TableFolder = "Assets/Game/Content/LootTables";
        public const string CatalogPath = Folder + "/Resources/" + ItemCatalogDefinition.ResourcePath + ".asset";

        /// <summary>The tables <see cref="Ensure"/> makes: a deleted one comes back with its first values.</summary>
        public static readonly string[] StarterTables = { "loot.ammo", "loot.house", "loot.military", "loot.clinic" };

        /// <summary>
        /// <c>SurvivalDefinition.AssetPath</c> (ADR 023). This assembly does not reference the survival feature, so the type is
        /// found by name.
        /// </summary>
        public const string SurvivalRulesPath = "Assets/Game/Content/Survival/Resources/SurvivalRules.asset";

        public const string SurvivalDefinitionType = "Game.Survival.SurvivalDefinition";

        [MenuItem("Tools/Setup/Create Item Content", priority = 5)]
        public static ItemCatalogDefinition Ensure()
        {
            Directory.CreateDirectory(Folder + "/Resources");
            Directory.CreateDirectory(TableFolder);
            AssetDatabase.Refresh();
            var weapons = StarterWeaponsGenerator.Ensure();
            var items = new List<ItemDefinition>();
            foreach (var weapon in weapons.Weapons.Where(w => w != null))
            {
                var item = Item(weapon.Id, d =>
                {
                    d.WeightGrams = WeaponGrams(weapon.Id);
                    WeaponItemSync.Copy(weapon, d);
                });
                if (!WeaponItemSync.Matches(weapon, item))
                {
                    WeaponItemSync.Copy(weapon, item);
                    EditorUtility.SetDirty(item);
                }

                items.Add(item);
            }

            foreach (var ammo in weapons.Ammo)
            {
                items.Add(Item(ammo.Id, d =>
                {
                    d.DisplayName = ammo.DisplayName;
                    d.Category = ItemCategory.Ammo;
                    (d.MaxStack, d.WeightGrams) = AmmoValues(ammo.Id);
                    d.ModelId = ammo.ModelId;
                }));
            }

            items.Add(Backpack("backpack.small", "Small backpack", 500, 8, 5000));
            items.Add(Backpack("backpack.medium", "Medium backpack", 1200, 16, 12000));
            items.Add(Backpack("backpack.large", "Large backpack", 2000, 24, 20000));
            items.Add(Armor("armor.vest_light", "Light vest", ItemCategory.Armor, EquipSlotFlags.Armor, 4000, 100, 200));
            items.Add(Armor("helmet.combat", "Combat helmet", ItemCategory.Helmet, EquipSlotFlags.Helmet, 1500, 60, 250));
            items.Add(Effects(Item("med.bandage", d =>
            {
                d.DisplayName = "Bandage";
                d.Category = ItemCategory.Medical;
                d.MaxStack = 5;
                d.WeightGrams = 50;
                d.Usable = true;
            }), 3f, 5, true, 0, 0));
            items.Add(Effects(Item("food.beans", d =>
            {
                d.DisplayName = "Canned beans";
                d.Category = ItemCategory.Food;
                d.MaxStack = 4;
                d.WeightGrams = 400;
                d.Usable = true;
            }), 2f, 0, false, 35, 0));

            // ADR 023, appended: the catalog's order is the wire's.
            items.Add(Effects(Item("med.medkit", d =>
            {
                d.DisplayName = "Medkit";
                d.Category = ItemCategory.Medical;
                d.MaxStack = 3;
                d.WeightGrams = 400;
                d.Usable = true;
            }), 6f, 40, true, 0, 0));
            items.Add(Effects(Item("drink.water", d =>
            {
                d.DisplayName = "Water bottle";
                d.Category = ItemCategory.Drink;
                d.MaxStack = 4;
                d.WeightGrams = 550;
                d.Usable = true;
            }), 2f, 0, false, 0, 40));

            // ADR 034, appended: every part of ADR 031 as a thing to find.
            foreach (var part in StarterAttachmentsGenerator.Ensure().Attachments.Where(a => a != null))
            {
                items.Add(Item(part.Id, d =>
                {
                    d.DisplayName = part.DisplayName;
                    d.Category = ItemCategory.Attachment;
                    d.WeightGrams = PartGrams(part.Id);
                    d.ModelId = part.ModelId;
                    d.IconId = part.IconId;
                }));
            }

            var catalog = AssetDatabase.LoadAssetAtPath<ItemCatalogDefinition>(CatalogPath);
            if (catalog == null)
            {
                catalog = ScriptableObject.CreateInstance<ItemCatalogDefinition>();
                AssetDatabase.CreateAsset(catalog, CatalogPath);
            }

            if (catalog.PlaceholderMaterial == null)
            {
                catalog.PlaceholderMaterial =
                    AssetDatabase.LoadAssetAtPath<Material>("Assets/Game/Placeholders/Materials/GreyBox_Dummy.mat");
                EditorUtility.SetDirty(catalog);
            }

            var missing = items.Where(i => !catalog.Items.Contains(i)).ToArray();
            if (missing.Length > 0)
            {
                catalog.Items = catalog.Items.Concat(missing).ToArray();
                EditorUtility.SetDirty(catalog);
            }

            EnsureTables();
            AddLootOfNewItems(missing.Select(i => i.Id).ToList());
            AssetDatabase.SaveAssets();
            Debug.Log($"[Inventory] item content ready, hash {StableHash.Format(catalog.ComputeHash())}, {FindTables().Length} loot tables");
            return catalog;
        }

        public static LootTableDefinition[] FindTables() =>
            AssetDatabase.FindAssets("t:" + nameof(LootTableDefinition), new[] { TableFolder })
                .Select(guid => AssetDatabase.LoadAssetAtPath<LootTableDefinition>(AssetDatabase.GUIDToAssetPath(guid)))
                .Where(t => t != null)
                .OrderBy(t => t.Id, StringComparer.Ordinal)
                .ToArray();

        /// <summary>
        /// Everything wrong with the items and the loot tables, empty = fine. One broken table would leave the whole map
        /// without loot, so the Loot Editor shows this and a server build stops on it (ADR 012 E4).
        /// </summary>
        public static List<string> LootProblems()
        {
            var (catalog, weapons) = LoadItems();
            if (catalog == null || weapons == null)
            {
                return new List<string> { "The list of items is missing. Use the menu Tools > Setup > Create Item Content." };
            }

            var problems = catalog.Validate(weapons);
            if (problems.Count == 0)
            {
                problems.AddRange(LootCatalog.Validate(new ItemCatalog(catalog.Bake(weapons)), LootTableDefinition.Bake(FindTables())));
            }

            return problems;
        }

        /// <summary>The items and weapons as they are saved, without making any. Null when missing.</summary>
        public static (ItemCatalogDefinition Items, WeaponCatalog Weapons) LoadItems() => (
            AssetDatabase.LoadAssetAtPath<ItemCatalogDefinition>(CatalogPath),
            AssetDatabase.LoadAssetAtPath<WeaponCatalog>(StarterWeaponsGenerator.CatalogPath));

        public static void CreateFromCommandLine()
        {
            Ensure();
            CreateSurvivalRulesIfMissing();
            var problems = LootProblems();
            foreach (var problem in problems)
            {
                Debug.LogError("[Inventory] " + problem);
            }

            if (problems.Count > 0 && Application.isBatchMode)
            {
                EditorApplication.Exit(1);
            }
        }

        /// <summary>
        /// The survival rules with the ADR's values (ADR 023 D2 to D6) at <see cref="SurvivalRulesPath"/>, when missing. Batch:
        /// part of <see cref="CreateFromCommandLine"/>, or alone
        /// <c>-executeMethod Game.Inventory.Editor.ItemContentGenerator.CreateSurvivalRulesIfMissing</c>.
        /// </summary>
        [MenuItem("Tools/Setup/Create Survival Rules", priority = 6)]
        public static void CreateSurvivalRulesIfMissing()
        {
            if (AssetDatabase.LoadMainAssetAtPath(SurvivalRulesPath) != null)
            {
                return;
            }

            var type = TypeCache.GetTypesDerivedFrom<ScriptableObject>().FirstOrDefault(t => t.FullName == SurvivalDefinitionType);
            if (type == null)
            {
                Debug.LogWarning($"[Survival] no {SurvivalDefinitionType} in this project: no survival rules made.");
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(SurvivalRulesPath));
            AssetDatabase.Refresh();
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance(type), SurvivalRulesPath); // the code's values are the ADR's
            AssetDatabase.SaveAssets();
            Debug.Log($"[Survival] made {SurvivalRulesPath}");
        }

        // ------------------------------------------------------------------ values

        /// <summary>
        /// ADR 023 D7 to D10: what using the item does, set only while all of it is still zero, so the owner's own values
        /// stay. The item may be older than the effects.
        /// </summary>
        internal static ItemDefinition Effects(ItemDefinition item, float seconds, int healHp, bool stopsBleeding,
            int foodPercent, int waterPercent)
        {
            if (item.UseSeconds != 0f || item.HealHp != 0 || item.StopsBleeding || item.FoodPercent != 0 || item.WaterPercent != 0)
            {
                return item;
            }

            item.UseSeconds = seconds;
            item.HealHp = healHp;
            item.StopsBleeding = stopsBleeding;
            item.FoodPercent = foodPercent;
            item.WaterPercent = waterPercent;
            EditorUtility.SetDirty(item);
            return item;
        }

        /// <summary>The first weight of a weapon's item; the owner changes it in the Weapon Creator.</summary>
        internal static int WeaponGrams(string id) => id switch
        {
            "weapon.ar_carbine" => 3200,
            "weapon.ar_battle" => 4300,
            "weapon.sniper_bolt" => 5500,
            "weapon.shotgun_pump" => 3400,
            "weapon.pistol_light" => 900,
            "weapon.pistol_heavy" => 1100,
            "weapon.melee_fireaxe" => 2500,
            _ => 3000,
        };

        private static (int Stack, int Grams) AmmoValues(string id) => id switch
        {
            "ammo.9mm" => (60, 8),
            "ammo.45acp" => (60, 15),
            "ammo.556" => (60, 12),
            "ammo.762" => (60, 25),
            "ammo.12g" => (20, 45),
            _ => (60, 12),
        };

        private static int PartGrams(string id) => id switch
        {
            "attachment.scope_long" => 700,
            "attachment.scope_medium" => 450,
            "attachment.sight_red_dot" => 150,
            "attachment.silencer" => 400,
            "attachment.brake" => 150,
            "attachment.grip_vertical" => 120,
            "attachment.magazine_large" => 200,
            "attachment.stock_metal" => 600,
            _ => 250,
        };

        private static ItemDefinition Backpack(string id, string name, int grams, int slots, int carryGrams) => Item(id, d =>
        {
            d.DisplayName = name;
            d.Category = ItemCategory.Backpack;
            d.WeightGrams = grams;
            d.EquipSlots = EquipSlotFlags.Backpack;
            d.ExtraSlots = slots;
            d.ExtraCarryGrams = carryGrams;
        });

        private static ItemDefinition Armor(string id, string name, ItemCategory category, EquipSlotFlags slot, int grams,
            int durability, int permille) => Item(id, d =>
        {
            d.DisplayName = name;
            d.Category = category;
            d.WeightGrams = grams;
            d.EquipSlots = slot;
            d.MaxDurability = durability;
            d.ArmorPermille = permille;
        });

        private static void EnsureTables()
        {
            Table("loot.ammo", 1, 1, default,
                Row("ammo.9mm", 40, 35, 25, 10, 10, 30), Row("ammo.45acp", 20, 20, 15, 10, 8, 20),
                Row("ammo.12g", 25, 20, 15, 10, 4, 10), Row("ammo.556", 5, 15, 30, 40, 15, 45),
                Row("ammo.762", 2, 8, 15, 30, 10, 30));
            Table("loot.house", 1, 3, new LootTableDefinition.Vector4Int(40, 30, 20, 10),
                Row("loot.ammo", 25, 30, 30, 30), Row("med.bandage", 15, 15, 15, 15, 1, 3), Row("food.beans", 20, 15, 10, 5, 1, 2),
                Row("backpack.small", 8, 8, 6, 3), Row("weapon.melee_fireaxe", 5, 4, 2, 0),
                Gun("weapon.pistol_light", 8, 8, 6, 4), Gun("weapon.pistol_heavy", 3, 5, 6, 4),
                Gun("weapon.shotgun_pump", 2, 5, 6, 6));
            Table("loot.military", 2, 4, new LootTableDefinition.Vector4Int(30, 25, 15, 10),
                Row("loot.ammo", 30, 30, 30, 30), Gun("weapon.ar_carbine", 0, 4, 15, 20), Gun("weapon.ar_battle", 0, 1, 6, 12),
                Gun("weapon.sniper_bolt", 0, 1, 4, 8), Gun("weapon.shotgun_pump", 5, 8, 8, 6),
                Gun("weapon.pistol_heavy", 8, 8, 8, 6), Row("backpack.medium", 3, 5, 8, 10), Row("backpack.large", 0, 1, 3, 6),
                Worn("armor.vest_light", 2, 4, 8, 12), Worn("helmet.combat", 2, 4, 8, 12), Row("med.bandage", 10, 10, 10, 10, 1, 5));

            // ADR 023 S3: what the map's medical places give (LocalMapGenerator.LootFor): medicine first, medkits most of all here.
            Table("loot.clinic", 1, 3, new LootTableDefinition.Vector4Int(40, 30, 20, 10),
                Row("med.bandage", 30, 30, 25, 20, 1, 3), Row("med.medkit", 8, 10, 12, 15),
                Row("drink.water", 10, 10, 10, 10, 1, 2), Row("food.beans", 5, 5, 5, 5));
        }

        /// <summary>
        /// ADR 023: the first loot of the survival items, only in the run that puts them in the catalog (a row the owner took
        /// out later stays out). Medkits in military loot (the clinic's list has them from its start), water in houses.
        /// </summary>
        private static void AddLootOfNewItems(ICollection<string> added)
        {
            if (added.Contains("med.medkit"))
            {
                AddRow("loot.military", Row("med.medkit", 2, 3, 5, 6));
            }

            if (added.Contains("drink.water"))
            {
                AddRow("loot.house", Row("drink.water", 20, 15, 10, 5, 1, 2));
            }

            // ADR 034: rare in military places, very rare in houses, never in the first kit. The long-range scope is in no list:
            // every sniper rifle has one, so finding it would be worth nothing.
            foreach (var part in MilitaryParts.Where(added.Contains))
            {
                AddRow("loot.military", Row(part, 0, 1, 1, 2));
            }

            foreach (var part in HouseParts.Where(added.Contains))
            {
                AddRow("loot.house", Row(part, 1, 1, 1, 1));
            }
        }

        private static readonly string[] MilitaryParts =
        {
            "attachment.scope_medium", "attachment.sight_red_dot", "attachment.silencer", "attachment.brake",
            "attachment.grip_vertical", "attachment.magazine_large", "attachment.stock_metal",
        };

        private static readonly string[] HouseParts = { "attachment.sight_red_dot", "attachment.silencer" };

        /// <summary>Adds the row to the list with this id when it has no row of that item yet.</summary>
        private static void AddRow(string tableId, LootTableDefinition.Row row)
        {
            foreach (var table in FindTables().Where(t => t.Id == tableId))
            {
                var rows = table.Rows ?? Array.Empty<LootTableDefinition.Row>();
                if (rows.All(r => r.Id != row.Id))
                {
                    table.Rows = rows.Append(row).ToArray();
                    EditorUtility.SetDirty(table);
                }
            }
        }

        private static LootTableDefinition.Row Row(string id, int t1, int t2, int t3, int t4, int min = 1, int max = 1) =>
            new LootTableDefinition.Row
            {
                Id = id, Weights = new LootTableDefinition.Vector4Int(t1, t2, t3, t4), MinAmount = min, MaxAmount = max,
            };

        private static LootTableDefinition.Row Gun(string id, int t1, int t2, int t3, int t4)
        {
            var row = Row(id, t1, t2, t3, t4);
            row.MaxFillPermille = 1000;
            return row;
        }

        private static LootTableDefinition.Row Worn(string id, int t1, int t2, int t3, int t4)
        {
            var row = Row(id, t1, t2, t3, t4);
            row.MinConditionPermille = 300;
            return row;
        }

        private static void Table(string id, int minRolls, int maxRolls, LootTableDefinition.Vector4Int empty,
            params LootTableDefinition.Row[] rows)
        {
            // By id, not by file name: the owner may have kept a copy of the list and deleted the first file.
            if (FindTables().Any(t => t.Id == id))
            {
                return;
            }

            Create<LootTableDefinition>($"{TableFolder}/{id}.asset", t =>
            {
                t.Id = id;
                t.MinRolls = minRolls;
                t.MaxRolls = maxRolls;
                t.EmptyWeights = empty;
                t.Rows = rows;
            });
        }

        private static ItemDefinition Item(string id, Action<ItemDefinition> fill) =>
            Create<ItemDefinition>($"{Folder}/{id}.asset", d =>
            {
                d.Id = id;
                d.IconId = "icon." + id;
                fill(d);
            });

        private static T Create<T>(string path, Action<T> fill) where T : ScriptableObject
        {
            var asset = AssetDatabase.LoadAssetAtPath<T>(path);
            if (asset == null)
            {
                asset = ScriptableObject.CreateInstance<T>();
                fill(asset);
                AssetDatabase.CreateAsset(asset, path);
            }

            return asset;
        }
    }
}
