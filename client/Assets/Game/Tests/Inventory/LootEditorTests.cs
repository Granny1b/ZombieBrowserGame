using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.DevTools.Editor;
using Game.Inventory.Editor;
using Game.Inventory.Match;
using Game.Inventory.Server;
using Game.Net;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using static Game.Inventory.Tests.Fixture;
using Object = UnityEngine.Object;

namespace Game.Inventory.Tests
{
    /// <summary>The Loot Editor without its window (ADR 012): percentages, odds, table edits, the layout of a map, the checks.</summary>
    public sealed class LootEditorTests
    {
        private readonly List<Object> _made = new List<Object>();

        [TearDown]
        public void CleanUp()
        {
            foreach (var made in _made.Where(m => m != null))
            {
                Object.DestroyImmediate(made);
            }

            _made.Clear();
        }

        private T Made<T>(T thing) where T : Object
        {
            _made.Add(thing);
            return thing;
        }

        // ------------------------------------------------------------------ shares

        [Test]
        public void ARow_TakesFromNothing_AndGivesBackToIt()
        {
            var more = LootShares.Set(new[] { 5000, 3000, 2000 }, 1, 4500);
            Assert.That(more, Is.EqualTo(new[] { 3500, 4500, 2000 }));
            Assert.That(LootShares.Set(more, 1, 1000), Is.EqualTo(new[] { 7000, 1000, 2000 }));
        }

        [Test]
        public void WhenNothingIsUsedUp_TheOthersShrinkInProportion()
        {
            Assert.That(LootShares.Set(new[] { 1000, 1000, 6000, 2000 }, 1, 6000), Is.EqualTo(new[] { 0, 6000, 3000, 1000 }));
            Assert.That(LootShares.Set(new[] { 0, 5000, 4999, 1 }, 1, 9000), Is.EqualTo(new[] { 0, 9000, 999, 1 }), "the small one is still there");
            Assert.That(LootShares.Set(new[] { 0, 5000, 5000 }, 1, LootShares.Whole), Is.EqualTo(new[] { 0, 10000, 0 }), "no room left");
        }

        [Test]
        public void SettingNothing_ScalesTheRows()
        {
            Assert.That(LootShares.Set(new[] { 2000, 6000, 2000 }, LootShares.Nothing, 6000), Is.EqualTo(new[] { 6000, 3000, 1000 }));
            Assert.That(LootShares.Set(new[] { 2000, 6000, 2000 }, LootShares.Nothing, LootShares.Whole), Is.EqualTo(new[] { 10000, 0, 0 }));
        }

        [Test]
        public void AnEmptyLevel_StartsFromNothing()
        {
            Assert.That(LootShares.Normalize(new int[3]), Is.EqualTo(new int[3]));
            Assert.That(LootShares.Percent(new int[3], 1), Is.Zero);
            Assert.That(LootShares.Set(new int[3], 2, 500), Is.EqualTo(new[] { 9500, 0, 500 }));
            Assert.That(LootShares.Set(new int[3], LootShares.Nothing, 2000), Is.EqualTo(new[] { 10000, 0, 0 }), "no row to give the rest to");
        }

        [Test]
        public void ChangingShares_AlwaysAddsUp_AndNeverGoesBelowZero()
        {
            var random = new System.Random(3);
            for (var run = 0; run < 2000; run++)
            {
                var weights = Enumerable.Range(0, random.Next(2, 14)).Select(_ => random.Next(4) == 0 ? 0 : random.Next(1, 200)).ToArray();
                var index = random.Next(weights.Length);
                var share = random.Next(LootShares.Whole + 1);
                var result = LootShares.Set(weights, index, share);
                var what = $"[{string.Join(", ", weights)}] entry {index} = {share} -> [{string.Join(", ", result)}]";
                Assert.That(result.Sum(), Is.EqualTo(LootShares.Whole), what);
                Assert.That(result.Min(), Is.Not.Negative, what);
                if (index != LootShares.Nothing)
                {
                    Assert.That(result[index], Is.EqualTo(share), what);
                }
            }
        }

        [Test]
        public void TheCommittedTables_KeepTheirShares_WhenTheyBecomePercentages()
        {
            foreach (var table in ItemContentGenerator.FindTables())
            {
                for (var level = 1; level <= LootCatalog.TierCount; level++)
                {
                    var before = LootTableEdits.Weights(table, level);
                    var after = LootShares.Normalize(before);
                    for (var i = 0; i < before.Length; i++)
                    {
                        Assert.That(LootShares.Percent(after, i), Is.EqualTo(LootShares.Percent(before, i)).Within(0.0101), $"{table.Id} level {level} entry {i}");
                    }
                }
            }
        }

        // ------------------------------------------------------------------ odds

        [Test]
        public void TheCalculatedOdds_AreWhatTheGameRolls()
        {
            const int visits = 200000;
            var rounds = new LootRow { ItemId = "ammo.556", Weights = new[] { 10, 10, 10, 10 }, MinAmount = 10, MaxAmount = 30 };
            var bandage = new LootRow { ItemId = "med.bandage", Weights = new[] { 20, 20, 20, 20 }, MaxAmount = 3 };
            var tables = new[]
            {
                new LootTableSettings
                {
                    Id = "loot.house", MinRolls = 1, MaxRolls = 4, EmptyWeights = new[] { 40, 30, 20, 10 },
                    Rows = new[]
                    {
                        new LootRow { ItemId = "weapon.ar", Weights = new[] { 0, 5, 20, 40 } }, bandage,
                        new LootRow { TableId = "loot.ammo", Weights = new[] { 40, 40, 40, 40 } },
                    },
                },
                // A bandage in both tables: one thing to the player.
                new LootTableSettings
                {
                    Id = "loot.ammo", EmptyWeights = new[] { 5, 5, 5, 5 },
                    Rows = new[] { rounds, new LootRow { ItemId = "med.bandage", Weights = new[] { 3, 3, 3, 3 } } },
                },
            };
            var loot = new LootCatalog(Catalog, tables);
            foreach (var level in new[] { 1, 3 })
            {
                var odds = LootOdds.Of(tables, "loot.house", level, out var empty);
                Assert.That(odds.Any(o => o.ItemId == "weapon.ar"), Is.EqualTo(level == 3));
                var nothing = 0;
                var visitsWith = new long[Catalog.Count];
                var sum = new double[Catalog.Count];
                var squares = new double[Catalog.Count];
                for (var i = 0; i < visits; i++)
                {
                    var found = loot.Roll("loot.house", level, LootSeed.Of(11, level, i));
                    nothing += found.Count == 0 ? 1 : 0;
                    foreach (var kind in found.GroupBy(f => f.Item))
                    {
                        double amount = kind.Sum(f => f.Quantity);
                        visitsWith[kind.Key]++;
                        sum[kind.Key] += amount;
                        squares[kind.Key] += amount * amount;
                    }
                }

                AssertChance(nothing, empty, visits, $"level {level}: nothing");
                Assert.That(visitsWith.Count(v => v > 0), Is.EqualTo(odds.Count));
                foreach (var odd in odds)
                {
                    var item = Item(odd.ItemId);
                    AssertChance(visitsWith[item], odd.PerVisit, visits, $"level {level}: {odd.ItemId}");
                    var average = sum[item] / visits;
                    var deviation = Math.Sqrt((squares[item] / visits - average * average) / visits);
                    Assert.That(average, Is.EqualTo(odd.Average).Within(5 * deviation), $"level {level}: amount of {odd.ItemId}");
                }
            }
        }

        private static void AssertChance(long count, double chance, int visits, string what) =>
            Assert.That(count, Is.EqualTo(visits * chance).Within(5 * Math.Sqrt(visits * chance * (1 - chance))), what);

        // ------------------------------------------------------------------ table edits

        private LootTableDefinition Table(string id, params string[] rows)
        {
            var table = Made(ScriptableObject.CreateInstance<LootTableDefinition>());
            table.Id = id;
            table.EmptyWeights = new LootTableDefinition.Vector4Int(40, 30, 20, 10);
            table.Rows = rows.Select(r => new LootTableDefinition.Row { Id = r, Weights = new LootTableDefinition.Vector4Int(1, 2, 3, 4) }).ToArray();
            return table;
        }

        [Test]
        public void EditingALevel_LeavesTheOthersAlone()
        {
            var table = Table("loot.a", "med.bandage", "ammo.556");
            var before = Enumerable.Range(1, 4).Select(l => LootTableEdits.Weights(table, l)).ToArray();
            Assert.That(before[1], Is.EqualTo(new[] { 30, 2, 2 }));
            LootTableEdits.SetPercent(table, 2, 1, 25f);
            Assert.That(LootTableEdits.Percent(table, 2, 1), Is.EqualTo(25f).Within(0.001f));
            Assert.That(LootTableEdits.Weights(table, 2).Sum(), Is.EqualTo(LootShares.Whole));
            foreach (var level in new[] { 1, 3, 4 })
            {
                Assert.That(LootTableEdits.Weights(table, level), Is.EqualTo(before[level - 1]), $"level {level}");
            }

            LootTableEdits.CopyLevelToAll(table, 2);
            Assert.That(LootTableEdits.Weights(table, 4), Is.EqualTo(LootTableEdits.Weights(table, 2)));
        }

        [Test]
        public void ANewRow_StartsSmall_InOneLevel_AndLeavesWithoutATrace()
        {
            var table = Table("loot.a", "med.bandage");
            LootTableEdits.AddRow(table, "weapon.ar", Catalog[Item("weapon.ar")], 3);
            LootTableEdits.AddRow(table, "ammo.556", Catalog[Item("ammo.556")], 3);
            Assert.That(Enumerable.Range(1, 4).Select(l => LootTableEdits.Percent(table, l, 2)), Is.EqualTo(new[] { 0f, 0f, 5f, 0f }).Within(0.001f));
            Assert.That((table.Rows[1].MinFillPermille, table.Rows[1].MaxFillPermille), Is.EqualTo((0, 1000)));
            Assert.That((table.Rows[2].MinAmount, table.Rows[2].MaxAmount, table.Rows[2].MaxFillPermille), Is.EqualTo((10, 30, 0)));
            Assert.That(LootCatalog.Validate(Catalog, new[] { table.Bake() }), Is.Empty);

            var bandage = LootTableEdits.Percent(table, 3, 1);
            LootTableEdits.RemoveRow(table, 1);
            Assert.That(table.Rows.Select(r => r.Id), Is.EqualTo(new[] { "med.bandage", "ammo.556" }));
            Assert.That(LootTableEdits.Percent(table, 3, 1), Is.EqualTo(bandage).Within(0.001f), "its share became nothing");
            Assert.That(LootTableEdits.Weights(table, 1), Is.EqualTo(new[] { 40, 1, 0 }), "a level without it is not touched");
        }

        [Test]
        public void ATable_CannotPointInACircle_OrTooDeep()
        {
            var tables = new[]
            {
                Table("loot.a", "loot.b"), Table("loot.b", "loot.c"), Table("loot.c", "med.bandage"), Table("loot.d", "loot.e"), Table("loot.e"),
            };
            Assert.That(LootTableEdits.CanLink(tables, "loot.a", "loot.e"), Is.True);
            Assert.That(LootTableEdits.CanLink(tables, "loot.c", "loot.e"), Is.True, "four deep");
            Assert.That(LootTableEdits.CanLink(tables, "loot.c", "loot.d"), Is.False, "five deep");
            Assert.That(LootTableEdits.CanLink(tables, "loot.c", "loot.a"), Is.False, "a circle");
            Assert.That(LootTableEdits.CanLink(tables, "loot.a", "loot.a"), Is.False, "itself");
        }

        [TestCase("Police station", "loot.police_station")]
        [TestCase("  Farm -  big & old! ", "loot.farm_big_old")]
        [TestCase("loot.hospital", "loot.hospital")]
        [TestCase("Sj\u00f6bod 2", "loot.sjobod_2")]
        [TestCase("!?", "")]
        [TestCase(null, "")]
        public void AName_BecomesAnId(string name, string id)
        {
            Assert.That(LootTableEdits.IdOf(name), Is.EqualTo(id));
            Assert.That(LootTableEdits.ProblemWithId(id, new[] { "loot.house" }), id.Length > 0 ? Is.Null : Is.Not.Null);
        }

        [Test]
        public void ATakenName_IsRefused()
        {
            Assert.That(LootTableEdits.ProblemWithId("loot.house", new[] { "loot.house" }), Does.Contain("House"));
            Assert.That(LootTableEdits.FreeName("Loot spot", 1, new[] { "Loot spot 1", "Loot spot 2" }), Is.EqualTo("Loot spot 3"));
        }

        [Test]
        public void AUsedTable_SaysWhoUsesIt()
        {
            var spot = Spot("A", Vector3.zero, "loot.b");
            var tables = new[] { Table("loot.a", "loot.b"), Table("loot.b"), Table("loot.c") };
            var layout = Made(ScriptableObject.CreateInstance<LootLayout>());
            layout.name = LootLayout.GreyBox;
            layout.Spots = LootLayout.Read(new[] { spot });
            Assert.That(LootTableEdits.UsersOf("loot.b", tables, new[] { spot }, new[] { layout }), Has.Count.EqualTo(3));
            Assert.That(LootTableEdits.UsersOf("loot.c", tables, new[] { spot }, new[] { layout }), Is.Empty);
        }

        [Test]
        public void AProblem_IsToldWithNames()
        {
            var tables = new[] { Table("loot.police_station", "loot.ammo") };
            Assert.That(LootWords.Plain("loot.police_station row 1: can be picked in tier 4, but loot.ammo has nothing there.", tables, null),
                Is.EqualTo("Police station, line \"Something from: Ammo\": can be picked in area Military, but Ammo has nothing there."));
        }

        // ------------------------------------------------------------------ layout

        private LootSpot Spot(string name, Vector3 position, string table = "loot.house", int crate = 0)
        {
            var spot = Made(new GameObject(name)).AddComponent<LootSpot>();
            spot.transform.position = position;
            (spot.TableId, spot.CrateSlots) = (table, crate);
            return spot;
        }

        [Test]
        public void ALayout_GivesTheSameSpotsBack()
        {
            var b = Spot("B", new Vector3(1.23456f, -0.001f, 7f), "loot.military", 8);
            var a2 = Spot("A", new Vector3(5f, 0f, 0f));
            var a1 = Spot("A", new Vector3(-120.987f, 33.333f, 0f));
            (a1.Tier, a1.SpreadM) = (4, 2.5f);

            var layout = Made(ScriptableObject.CreateInstance<LootLayout>());
            layout.Spots = LootLayout.Read(new[] { b, a2, a1 });
            Assert.That(layout.Spots.Select(s => (s.Name, s.Position.x)), Is.EqualTo(new[] { ("A", -120.99f), ("A", 5f), ("B", 1.23f) }));
            Assert.That(LootLayout.Same(layout.Spots, LootLayout.Read(new[] { a1, a2, b })), Is.True, "whatever order Unity finds them in");

            var root = Made(layout.Build().gameObject);
            Assert.That(root.name, Is.EqualTo(LootLayout.RootName));
            var built = root.GetComponentsInChildren<LootSpot>();
            Assert.That(built.Select(s => s.transform.parent), Is.All.SameAs(root.transform));
            var again = LootLayout.Read(built);
            Assert.That(LootLayout.Same(again, layout.Spots), Is.True);
            Assert.That((again[0].TableId, again[0].Tier, again[0].CrateSlots, again[0].SpreadM), Is.EqualTo(("loot.house", 4, 0, 2.5f)));
            Assert.That((again[2].TableId, again[2].CrateSlots), Is.EqualTo(("loot.military", 8)));

            built[0].Tier = 1;
            Assert.That(LootLayout.Same(LootLayout.Read(built), layout.Spots), Is.False);
        }

        [Test]
        public void AScene_KnowsItsLayout()
        {
            Assert.That(LootLayout.MapIdOf(GreyBoxSceneGenerator.ScenePath), Is.EqualTo(LootLayout.GreyBox));
            Assert.That(LootLayout.MapIdOf(LocalMapGenerator.ScenePath(LocalMapGenerator.AlderVale)), Is.EqualTo(LocalMapGenerator.AlderVale));
            Assert.That(LootLayout.MapIdOf("Assets/Somewhere/aldervale.unity"), Is.Null);
            Assert.That(LootLayout.MapIdOf(string.Empty), Is.Null, "a scene that was never saved");
        }

        [Test]
        public void ASpotThatIsSwitchedOff_StaysOff()
        {
            var off = Spot("Off", Vector3.zero);
            off.gameObject.SetActive(false);
            var layout = Made(ScriptableObject.CreateInstance<LootLayout>());
            layout.Spots = LootLayout.Read(new[] { off, Spot("On", Vector3.one) });
            Assert.That(layout.Spots.Select(s => s.Off), Is.EqualTo(new[] { true, false }));

            var built = Made(layout.Build().gameObject).GetComponentsInChildren<LootSpot>(true);
            Assert.That(built.Select(s => s.gameObject.activeSelf), Is.EqualTo(new[] { false, true }));
            Assert.That(LootLayout.Same(LootLayout.Read(built), layout.Spots), Is.True);
            built[0].gameObject.SetActive(true);
            Assert.That(LootLayout.Same(LootLayout.Read(built), layout.Spots), Is.False);
        }

        private LootLayout Layout(params LootSpot[] spots)
        {
            var layout = Made(ScriptableObject.CreateInstance<LootLayout>());
            layout.Spots = LootLayout.Read(spots);
            return layout;
        }

        [Test]
        public void OnlyAListThatReallyChanged_IsAskedAbout()
        {
            const string map = "a_map_for_a_test";
            var layout = Layout(Spot("A", Vector3.zero));
            try
            {
                SessionState.EraseString("LootLayout.Known." + map);
                Assert.That(LootLayout.IsChangedOutside(map, layout), Is.False, "nothing is known about it yet");
                LootLayout.Remember(map, null);
                Assert.That(LootLayout.IsChangedOutside(map, null), Is.False);
                Assert.That(LootLayout.IsChangedOutside(map, layout), Is.True, "there was no list, now there is one");
                LootLayout.Remember(map, layout);
                Assert.That(LootLayout.IsChangedOutside(map, layout), Is.False);
                layout.Spots[0].Tier++;
                Assert.That(LootLayout.IsChangedOutside(map, layout), Is.True);
            }
            finally
            {
                SessionState.EraseString("LootLayout.Known." + map);
            }
        }

        [Test]
        public void SavingAMap_NeverEmptiesItsLayoutInSilence()
        {
            var full = Layout(Spot("A", Vector3.zero), Spot("B", Vector3.one));
            var none = Array.Empty<LootLayout.Spot>();
            Assert.That(LootLayout.StepFor(false, none, full), Is.EqualTo(LootLayout.SaveStep.Refuse), "the generator stopped half-way");
            Assert.That(LootLayout.StepFor(false, full.Spots, full), Is.EqualTo(LootLayout.SaveStep.Refuse), "and somebody placed spots in it");
            Assert.That(LootLayout.StepFor(false, full.Spots, null), Is.EqualTo(LootLayout.SaveStep.Refuse));
            Assert.That(LootLayout.StepFor(true, none, full), Is.EqualTo(LootLayout.SaveStep.AskToEmpty));
            Assert.That(LootLayout.StepFor(true, none, Layout()), Is.EqualTo(LootLayout.SaveStep.Write), "it was empty already");
            Assert.That(LootLayout.StepFor(true, none, null), Is.EqualTo(LootLayout.SaveStep.Write));
            Assert.That(LootLayout.StepFor(true, new[] { full.Spots[0] }, full), Is.EqualTo(LootLayout.SaveStep.Write));
        }

        [Test]
        public void ALayoutFile_IsWrittenOnlyWhenSomethingChanged()
        {
            const string map = "only_for_a_test";
            var path = LootLayout.PathOf(map);
            var hadFolder = AssetDatabase.IsValidFolder(LootLayout.Folder);
            try
            {
                Assert.That(LootLayout.Save(map, Array.Empty<LootLayout.Spot>()), Is.False, "nothing to keep");
                Assert.That(LootLayout.Load(map), Is.Null);

                var a = Spot("A", new Vector3(1.239f, 2f, -3f));
                var b = Spot("B", new Vector3(5f, 0f, 0f), "loot.military", 8);
                b.gameObject.SetActive(false);
                Assert.That(LootLayout.Save(map, LootLayout.Read(new[] { a, b })), Is.True);
                var text = File.ReadAllText(path);
                Assert.That(LootLayout.Save(map, LootLayout.Read(new[] { b, a })), Is.False, "nothing changed");
                Assert.That(File.ReadAllText(path), Is.EqualTo(text));

                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                Assert.That(LootLayout.Same(LootLayout.Load(map).Spots, LootLayout.Read(new[] { a, b })), Is.True, "read back from the file");

                a.Tier = 3;
                Assert.That(LootLayout.Save(map, LootLayout.Read(new[] { a, b })), Is.True);
                Assert.That(File.ReadAllText(path), Is.Not.EqualTo(text));
            }
            finally
            {
                AssetDatabase.DeleteAsset(path);
                if (!hadFolder)
                {
                    AssetDatabase.DeleteAsset(LootLayout.Folder);
                }
            }
        }

        [Test]
        public void AScene_IsComparedWithItsLayout_AndCanTakeItsSpots()
        {
            const string map = LocalMapGenerator.AlderVale;
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            try
            {
                var layout = Layout(Spot("A", Vector3.zero), Spot("B", Vector3.one, "loot.military", 8));
                foreach (var spot in LootLayout.SpotsIn(scene))
                {
                    Object.DestroyImmediate(spot.gameObject);
                }

                Assert.That(LootLayout.IsFinished(scene, map), Is.False);
                Assert.That(LootLayout.Differs(scene, map, layout), Is.False, "a map that is not finished has nothing to compare");
                Assert.That(LootLayout.IsFinished(scene, LootLayout.GreyBox), Is.True, "the grey box has no map rules");
                new GameObject("Map").AddComponent<MapInfo>();
                Assert.That(LootLayout.IsFinished(scene, map), Is.True);
                Assert.That(LootLayout.Differs(scene, map, null), Is.False, "never saved");
                Assert.That(LootLayout.Differs(scene, map, layout), Is.True, "no spots");

                // An older list in the scene: one under "Loot", one on a house.
                var root = new GameObject(LootLayout.RootName);
                Spot("Old", Vector3.up).transform.SetParent(root.transform, true);
                var house = Spot("House", Vector3.up);
                house.gameObject.AddComponent<BoxCollider>();
                var houseObject = house.gameObject;
                Assert.That(LootLayout.Differs(scene, map, layout), Is.True);

                layout.PutIn(scene);
                Assert.That(LootLayout.Differs(scene, map, layout), Is.False);
                Assert.That(LootLayout.SpotsIn(scene), Has.Length.EqualTo(2));
                Assert.That(scene.GetRootGameObjects().Count(o => o.name == LootLayout.RootName), Is.EqualTo(1));
                Assert.That(houseObject != null, Is.True, "the house itself stays");
                Assert.That(scene.isDirty, Is.True, "the map must be saved");

                LootLayout.SpotsIn(scene)[0].transform.position += Vector3.right;
                Assert.That(LootLayout.Differs(scene, map, layout), Is.True, "one spot moved");
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }
        }

        // ------------------------------------------------------------------ the committed content

        [Test]
        public void TheCommittedLootTables_AreValid() => Assert.That(ItemContentGenerator.LootProblems(), Is.Empty);

        [Test]
        public void EveryListTheMapGives_IsOneTheGameKeeps_AndMedicalPlacesHaveTheClinics()
        {
            // The kinds of goods of the island's search markers (AlderVale.ValeMarker.Goods, read by name).
            var tables = ItemContentGenerator.FindTables().Select(t => t.Id).ToList();
            foreach (var goods in new[] { "General", "Residential", "Food", "Medical", "Industrial", "Rare", "Military" })
            {
                for (var risk = 1; risk <= 5; risk++)
                {
                    var table = LocalMapGenerator.LootFor(goods, risk).Table;
                    Assert.That(ItemContentGenerator.StarterTables, Does.Contain(table), $"{goods} {risk}: made again when deleted");
                    Assert.That(tables, Does.Contain(table), $"{goods} {risk}");
                }
            }

            Assert.That(LocalMapGenerator.LootFor("Medical", 3).Table, Is.EqualTo("loot.clinic"), "ADR 023 S3: medkits from the clinic");
            var clinic = ItemContentGenerator.FindTables().Single(t => t.Id == "loot.clinic");
            Assert.That(clinic.Rows.Select(r => r.Id), Does.Contain("med.medkit"));
        }

        [Test]
        public void TheCommittedLayouts_NameTablesAndLevelsThatExist()
        {
            var tables = ItemContentGenerator.FindTables().Select(t => t.Id).ToList();
            foreach (var layout in LootLayout.All())
            {
                foreach (var spot in layout.Spots)
                {
                    Assert.That(tables, Does.Contain(spot.TableId), $"{layout.name}: {spot.Name}");
                    Assert.That(spot.Tier, Is.InRange(1, LootCatalog.TierCount), $"{layout.name}: {spot.Name}");
                }
            }
        }

        [Test]
        public void TheGreyBoxsSpots_AreFine()
        {
            var scene = EditorSceneManager.OpenScene(GreyBoxSceneGenerator.ScenePath, OpenSceneMode.Single);
            try
            {
                var spots = LootLayout.SpotsIn(scene);
                Assert.That(spots, Is.Not.Empty);
                Assert.That(Check(spots), Is.Empty);
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }
        }

        // ------------------------------------------------------------------ the check

        private static List<string> Check(params LootSpot[] spots) => LootSpotCheck
            .Check(spots, ItemContentGenerator.FindTables().Select(t => t.Id).ToList(), -5f)
            .Select(p => $"{p.Spot.name}: {p.Text}").ToList();

        /// <summary>Far from anything another test left in the scene.</summary>
        private static readonly Vector3 Away = new Vector3(3000f, 0f, 3000f);

        private void Box(Vector3 centre, Vector3 size)
        {
            var box = Made(GameObject.CreatePrimitive(PrimitiveType.Cube));
            box.transform.position = Away + centre;
            box.transform.localScale = size;
        }

        [Test]
        public void TheCheck_FindsBadSpots()
        {
            Box(new Vector3(0f, -0.5f, 0f), new Vector3(60f, 1f, 60f)); // the floor, its top at 0
            Box(new Vector3(10f, 1f, 0f), new Vector3(2f, 2f, 2f));
            Box(new Vector3(20f, 1.5f, 3f), new Vector3(8f, 3f, 0.5f)); // four walls without a door, too narrow to stand in
            Box(new Vector3(20f, 1.5f, -3f), new Vector3(8f, 3f, 0.5f));
            Box(new Vector3(17f, 1.5f, 0f), new Vector3(5.5f, 3f, 6f));
            Box(new Vector3(23f, 1.5f, 0f), new Vector3(5.5f, 3f, 6f));
            Assert.That(Check(Spot("Good", Away), Spot("Good crate", Away + new Vector3(3f, 0.1f, 0f), crate: 8)), Is.Empty);

            void AssertProblem(string expected, LootSpot spot) => Assert.That(Check(spot), Has.Some.Contains(expected), spot.name);

            AssertProblem("no loot list 'loot.x'", Spot("Unknown table", Away, "loot.x"));
            var level = Spot("Level", Away);
            level.Tier = 5;
            AssertProblem("no kind of area 5", level);
            var off = Spot("Off", Away);
            off.gameObject.SetActive(false);
            AssertProblem("switched off", off);
            var world = Made(new GameObject("World"));
            var inside = Spot("In the world", Away);
            inside.transform.SetParent(world.transform, true);
            AssertProblem("inside 'World'", inside);
            var prop = Spot("Prop", Away);
            prop.gameObject.AddComponent<Light>();
            AssertProblem("shares its object", prop);
            AssertProblem("under water", Spot("Water", Away + Vector3.down * 6f));
            AssertProblem("no ground", Spot("Air", Away + Vector3.up * 3f));
            AssertProblem("the crate floats", Spot("Floating crate", Away + Vector3.up * 0.5f, crate: 8));
            AssertProblem("into the ground", Spot("Sunk crate", Away + Vector3.down * 0.3f, crate: 8));
            AssertProblem("inside a wall", Spot("Wall", Away + new Vector3(10f, 0f, 0f)));
            AssertProblem("nobody can stand", Spot("Closed", Away + new Vector3(20f, 0f, 0f)));
        }

        [Test]
        public void AServerBuild_StopsOnSpotsThatTheRealGameWouldNotHave()
        {
            List<string> Problems(LootSpot spot) => LootSpotCheck.BuildProblems(new[] { spot }, new[] { "loot.house" });

            Assert.That(Problems(Spot("Good", Away)), Is.Empty);
            Assert.That(Problems(Spot("Unknown", Away, "loot.x")), Has.Some.Contains("'Unknown'"));
            var world = Made(new GameObject("World"));
            var inside = Spot("Inside", Away);
            inside.transform.SetParent(world.transform, true);
            Assert.That(Problems(inside), Has.Some.Contains("inside 'World'"));
            var prop = Spot("Prop", Away);
            prop.gameObject.AddComponent<BoxCollider>();
            Assert.That(Problems(prop), Has.Some.Contains("shares its object"));
        }

        [Test]
        public void AServerBuild_StopsOnAMapWithoutSpots_OrWithOtherSpotsThanItsLayout()
        {
            var (a, b) = (Spot("A", Away), Spot("B", Away));
            Assert.That(LootSpotCheck.MapProblem(LootLayout.Read(new[] { a, b }), null), Is.Null, "never saved by hand");
            Assert.That(LootSpotCheck.MapProblem(LootLayout.Read(new[] { b, a }), Layout(a, b)), Is.Null);
            Assert.That(LootSpotCheck.MapProblem(LootLayout.Read(new[] { a }), Layout(a, b)), Does.Contain("not the saved ones"));
            Assert.That(LootSpotCheck.MapProblem(Array.Empty<LootLayout.Spot>(), null), Does.Contain("no loot spots"));
            Assert.That(LootSpotCheck.MapProblem(Array.Empty<LootLayout.Spot>(), Layout()), Does.Contain("no loot spots"));
        }

        [Test]
        public void ASunkSpot_FindsTheGroundAboveIt()
        {
            Box(new Vector3(0f, -0.1f, 0f), new Vector3(10f, 0.2f, 10f));
            Physics.SyncTransforms();
            Assert.That(LootSpotCheck.FindGround(Away + Vector3.down * 4f, out var ground), Is.True);
            Assert.That(ground.y, Is.EqualTo(0f).Within(0.001f));
            Assert.That(LootSpotCheck.PlaceUnder(new Ray(Away + Vector3.up * 5f, Vector3.down), out var place), Is.True);
            Assert.That(place.y, Is.EqualTo(0f).Within(0.001f));
            Assert.That(LootSpotCheck.FindGround(Away + Vector3.right * 500f, out _), Is.False);
        }
    }
}
