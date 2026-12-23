using System.IO;
using Game.Core;
using Game.Net;
using UnityEditor;
using UnityEngine;

namespace Game.Zombies.Editor
{
    /// <summary>
    /// Creates the zombie content (ADR 006) with the code defaults when it is missing; existing assets keep their values.
    /// Batch: <c>-executeMethod Game.Zombies.Editor.ZombieContentGenerator.CreateFromCommandLine</c>.
    /// </summary>
    public static class ZombieContentGenerator
    {
        public const string Folder = "Assets/Game/Content/Zombies";
        public const string DefinitionPath = Folder + "/zombie.infected.asset";
        public const string CatalogPath = Folder + "/Resources/" + ZombieCatalog.ResourcePath + ".asset";
        private const string PlaceholderPath = "Assets/Game/Placeholders/Materials/GreyBox_Dummy.mat";
        private const string BloodFolder = "Assets/Game/Art/Infected/Blood";
        private const string RegistryPath = "Assets/Game/Content/AssetRegistry.asset";

        [MenuItem("Tools/Setup/Create Zombie Content", priority = 4)]
        public static ZombieCatalog Ensure()
        {
            Directory.CreateDirectory(Folder + "/Resources");
            AssetDatabase.Refresh();
            var definition = AssetDatabase.LoadAssetAtPath<ZombieDefinition>(DefinitionPath);
            if (definition == null)
            {
                definition = Load<ZombieDefinition>(DefinitionPath);
                definition.Settings.OneShotSeversLimbs = true; // ADR 015; the default in code is the old rule
                EditorUtility.SetDirty(definition);
            }

            var catalog = AssetDatabase.LoadAssetAtPath<ZombieCatalog>(CatalogPath);
            if (catalog == null)
            {
                catalog = Load<ZombieCatalog>(CatalogPath);
                catalog.Configure(new[] { definition }, null, null);
            }

            if (catalog.Assets == null || catalog.Placeholder == null)
            {
                catalog.Configure(catalog.Definitions, AssetDatabase.LoadAssetAtPath<AssetRegistry>(RegistryPath),
                    AssetDatabase.LoadAssetAtPath<Material>(PlaceholderPath));
                EditorUtility.SetDirty(catalog);
            }

            AddMilitary(catalog);
            AddGuards(catalog);
            RegisterArt(catalog);
            AssetDatabase.SaveAssets();
            Debug.Log($"[Zombies] content ready, hash {StableHash.Format(catalog.ComputeHash())}");
            return catalog;
        }

        /// <summary>
        /// The infected soldiers of the high tiers (ADR 015): a helmet that stops one shot and a vest. Made once; the values
        /// are tuned in the inspector afterwards. They are added at the end of the catalog, whose order is the wire's.
        /// </summary>
        private static void AddMilitary(ZombieCatalog catalog)
        {
            Add("zombie.military_sentry", "Infected Sentry", ZombieStyle.Static, 60, s =>
            {
                s.BodyArmorPermille = 400;
            });
            Add("zombie.military_corpsman", "Infected Corpsman", ZombieStyle.Triage, 40, s =>
            {
                s.BodyArmorPermille = 250;
                s.RunCmPerS = 290;
            });
            Add("zombie.military_breacher", "Infected Breacher", ZombieStyle.Cinder, 25, s =>
            {
                s.BodyArmorPermille = 550;
                s.BodyHealthCentiHp = 12000;
                s.RunCmPerS = 200;
                s.StandingAttack.DamageCentiHp = 2200;
            });

            void Add(string id, string displayName, ZombieStyle outfit, int weight, System.Action<ZombieSettings> configure) =>
                AddType(catalog, id, displayName, outfit, definition =>
                {
                    definition.Settings.HelmetHits = 1;
                    definition.SpawnMinTier = 4;
                    definition.SpawnWeight = weight;
                    configure(definition.Settings);
                });
        }

        /// <summary>
        /// The guards of the most dangerous missions (ADR 038). They never appear by themselves, only where a mission asks for one,
        /// and differ from the ordinary infected in values only: no helmet that has to be shot off, a shot in the head is a shot in
        /// the head.
        /// </summary>
        private static void AddGuards(ZombieCatalog catalog)
        {
            Add("zombie.watch_commander", "Infected Watch Commander", s =>
            {
                s.BodyArmorPermille = 250;
                s.BodyHealthCentiHp = 12000;
                s.RunCmPerS = 270;
                s.HearingPermille = 600;
            });
            Add("zombie.cordon_marshal", "Infected Cordon Marshal", s =>
            {
                s.BodyArmorPermille = 250;
                s.BodyHealthCentiHp = 12000;
                s.RunCmPerS = 270;
            });
            Add("zombie.floor_manager", "Infected Floor Manager", s =>
            {
                s.BodyHealthCentiHp = 14000;
                s.RunCmPerS = 280;
                s.HearingPermille = 600;
            });
            Add("zombie.freight_auditor", "Infected Freight Auditor", s =>
            {
                s.BodyHealthCentiHp = 12000;
                s.HearingPermille = 600;
            });
            Add("zombie.bridge_guard", "Infected Bridge Guard", s =>
            {
                s.BodyArmorPermille = 200;
                s.BodyHealthCentiHp = 12000;
            });
            Add("zombie.isolation_orderly", "Infected Isolation Orderly", s =>
            {
                s.BodyHealthCentiHp = 12000;
                s.RunCmPerS = 280;
            });
            Add("zombie.flashover", "Infected Flashover", s =>
            {
                s.BodyArmorPermille = 150;
                s.BodyHealthCentiHp = 13000;
            });
            Add("zombie.salvage_diver", "Infected Salvage Diver", s =>
            {
                s.BodyHealthCentiHp = 16000;
                s.RunCmPerS = 220;
            });

            void Add(string id, string displayName, System.Action<ZombieSettings> configure) =>
                AddType(catalog, id, displayName, ZombieStyle.Breakwater, definition =>
                {
                    definition.SpawnWeight = 0;
                    configure(definition.Settings);
                });
        }

        /// <summary>Makes a type once, at the end of the catalog; existing values are the owner's and stay.</summary>
        private static void AddType(ZombieCatalog catalog, string id, string displayName, ZombieStyle outfit, System.Action<ZombieDefinition> configure)
        {
            if (catalog.IndexOf(id) >= 0)
            {
                return;
            }

            var path = $"{Folder}/{id}.asset";
            var definition = AssetDatabase.LoadAssetAtPath<ZombieDefinition>(path);
            if (definition == null)
            {
                definition = ScriptableObject.CreateInstance<ZombieDefinition>();
                definition.Id = definition.AssetId = id;
                definition.DisplayName = displayName;
                definition.Outfits = new[] { outfit };
                definition.Settings.OneShotSeversLimbs = true;
                configure(definition);
                AssetDatabase.CreateAsset(definition, path);
            }

            var all = new System.Collections.Generic.List<ZombieDefinition>(catalog.Definitions) { definition };
            catalog.Configure(all.ToArray(), catalog.Assets, catalog.Placeholder);
            EditorUtility.SetDirty(catalog);
        }

        /// <summary>The sparks of a shot on a helmet, with the glow of the shots' own sparks.</summary>
        private static string EnsureSparks()
        {
            const string path = BloodFolder + "/FX/FX_Helmet_Sparks.prefab";
            if (AssetDatabase.LoadAssetAtPath<GameObject>(path) != null)
            {
                return path;
            }

            var go = new GameObject("FX_Helmet_Sparks");
            var system = go.AddComponent<ParticleSystem>();
            var main = system.main;
            main.duration = 0.5f;
            main.loop = false;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.12f, 0.4f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(2.5f, 8f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.018f, 0.035f);
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(1f, 0.72f, 0.3f), new Color(1f, 0.95f, 0.8f));
            main.gravityModifier = 1.4f;
            main.maxParticles = 24;
            var emission = system.emission;
            emission.rateOverTime = 0f;
            emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 16) });
            var shape = system.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 42f;
            shape.radius = 0.02f;
            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.Stretch;
            renderer.velocityScale = 0.035f;
            renderer.lengthScale = 1.5f;
            renderer.sharedMaterial = SparksMaterial();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            PrefabUtility.SaveAsPrefabAsset(go, path);
            Object.DestroyImmediate(go);
            return path;
        }

        /// <summary>The glow of the shots' sparks, as bright as <c>CombatFx</c> makes its own.</summary>
        private static Material SparksMaterial()
        {
            const string path = BloodFolder + "/FX/FX_Helmet_Sparks.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                material = new Material(AssetDatabase.LoadAssetAtPath<Material>("Assets/Game/Content/Feel/FX_Glow.mat"));
                material.SetColor("_BaseColor", new Color(4f, 4f, 4f, 1f));
                AssetDatabase.CreateAsset(material, path);
            }

            return material;
        }

        /// <summary>
        /// Adds the ids of the committed blood art and of every zombie look (without a prefab: the grey box, unless the local
        /// override has one) to the committed registry. Existing entries are kept.
        /// </summary>
        private static void RegisterArt(ZombieCatalog catalog)
        {
            var registry = catalog.Assets;
            var changed = false;
            void Add(string id, string path)
            {
                if (registry.TryGet(id, out _))
                {
                    return;
                }

                var prefab = path != null ? AssetDatabase.LoadAssetAtPath<GameObject>(path) : null;
                if (path != null && prefab == null)
                {
                    Debug.LogError($"[Zombies] {id}: no prefab at {path}");
                    return;
                }

                registry.Set(new AssetRegistry.Entry { Id = id, Prefab = prefab, Scale = 1f });
                changed = true;
            }

            foreach (var definition in catalog.Definitions)
            {
                Add(definition.AssetId, null);
            }

            foreach (BloodBurst kind in System.Enum.GetValues(typeof(BloodBurst)))
            {
                Add(BloodFx.Id(kind), kind == BloodBurst.Sparks ? EnsureSparks() : $"{BloodFolder}/FX/FX_Blood_{(kind == BloodBurst.Splash ? "GroundSplash" : kind.ToString())}.prefab");
            }

            foreach (BloodStain kind in System.Enum.GetValues(typeof(BloodStain)))
            {
                Add(BloodFx.Id(kind), $"{BloodFolder}/Decals/D_Blood_{kind}.prefab");
            }

            if (changed)
            {
                EditorUtility.SetDirty(registry);
            }
        }

        public static void CreateFromCommandLine()
        {
            foreach (var definition in Ensure().Definitions)
            {
                foreach (var problem in definition.Validate())
                {
                    Debug.LogError($"[Zombies] {definition.Id}: {problem}");
                }
            }
        }

        private static T Load<T>(string path) where T : ScriptableObject
        {
            var asset = AssetDatabase.LoadAssetAtPath<T>(path);
            if (asset == null)
            {
                asset = ScriptableObject.CreateInstance<T>();
                AssetDatabase.CreateAsset(asset, path);
            }

            return asset;
        }
    }
}
