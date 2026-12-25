#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Game.Contracts.Content;
using Game.Inventory;
using Game.Net;
using Game.Net.Combat;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Game.Tests.PlayMode
{
    /// <summary>
    /// ADR 040: after a published version is put in use, nothing in the running game may still have the numbers from before.
    /// The whole game is started as server and client on the grey box, and then every object that can be reached from any
    /// part of it is looked at, so a new place that keeps numbers is found without anybody naming it here.
    /// </summary>
    public sealed class OneSetOfNumbersTests
    {
        private const string Scene = "Assets/Game/Scenes/GreyBox.unity";
        private const ushort Port = 7980, UdpPort = 7981;

        /// <summary>The build's own numbers, which are kept on purpose: to make the next copy, and to go back to.</summary>
        private static readonly string[] Allowed = { "RunningWeapons._build", "FishNetBootstrap._weapons" };

        private readonly HashSet<GameObject> _notMine = new HashSet<GameObject>();
        private WeaponCatalog _catalogBefore;
        private (int Rate, SimulationMode Physics) _before; // FishNet sets both and leaves them

        [UnityTest]
        [Timeout(180000)]
        public IEnumerator NothingKeepsTheNumbersFromBefore()
        {
            _catalogBefore = WeaponCatalog.Active;
            _before = (Application.targetFrameRate, Physics.simulationMode);
            _notMine.UnionWith(Lasting());
            LogAssert.ignoreFailingMessages = true; // without a screen and bought art there are warnings that are not the subject
            EditorSceneManager.LoadSceneInPlayMode(Scene, new LoadSceneParameters(LoadSceneMode.Single));
            yield return null;
            InstallFeatures();
            yield return null;
            yield return null;

            var build = WeaponCatalog.Active;
            Assert.That(build, Is.Not.Null);
            Assert.That(ItemContent.Active, Is.Not.Null); // as FishNetInventory and the HUD have it from the first frame on

            yield return Play(build, "the first game, with the build's numbers");
            Use(build, 1);
            yield return Play(WeaponCatalog.Active, "after a version is put in use");
            Use(build, 2); // a client whose server came back with another version
            yield return Play(WeaponCatalog.Active, "after a second version");
            RunningWeapons.UseBuild();
            yield return Play(build, "back to the build's numbers");
        }

        [UnityTearDown]
        public IEnumerator Stop()
        {
            NetServices.Session?.StopClient();
            NetServices.Session?.StopServer();
            yield return new WaitForSecondsRealtime(0.5f);

            // The tests after this one need an empty world: with this scene's camera they would draw for the wrong one.
            var old = SceneManager.GetActiveScene();
            SceneManager.SetActiveScene(SceneManager.CreateScene("After " + nameof(OneSetOfNumbersTests)));
            yield return SceneManager.UnloadSceneAsync(old);
            foreach (var mine in Lasting().Where(o => !_notMine.Contains(o)))
            {
                UnityEngine.Object.Destroy(mine);
            }

            yield return null;
            RunningWeapons.Begin(null);
            WeaponCatalog.SetActive(_catalogBefore);
            (Application.targetFrameRate, Physics.simulationMode) = _before;
        }

        /// <summary>What stays when the scene goes.</summary>
        internal static GameObject[] Lasting()
        {
            var probe = new GameObject("probe");
            UnityEngine.Object.DontDestroyOnLoad(probe);
            var all = probe.scene.GetRootGameObjects().Where(o => o != probe).ToArray();
            UnityEngine.Object.DestroyImmediate(probe);
            return all;
        }

        /// <summary>Test runs start in an empty scene, so what installs itself after the first scene found no game there.</summary>
        internal static void InstallFeatures()
        {
            foreach (var type in GameTypes())
            {
                foreach (var method in type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (method.GetCustomAttribute<RuntimeInitializeOnLoadMethodAttribute>()?.loadType == RuntimeInitializeLoadType.AfterSceneLoad)
                    {
                        method.Invoke(null, null);
                    }
                }
            }
        }

        /// <summary>A version in which every weapon, the ammunition and the rules have another number.</summary>
        private static void Use(WeaponCatalog build, int id)
        {
            var edited = PublishedCatalog.Copy(build);
            foreach (var weapon in edited.Weapons)
            {
                if (weapon.IsMelee)
                {
                    weapon.ReachCm += id;
                }
                else
                {
                    weapon.MaxRangeCm -= id;
                    weapon.MagazineSize -= weapon.MagazineSize > 20 ? id : 0;
                }
            }

            edited.Rules.MaxHealthCentiHp += id * 100;
            var request = WeaponContentMapper.ToPublishRequest(edited, "test", "test");
            var problems = new List<string>();
            var used = RunningWeapons.TryUse(new ContentSnapshotResponse
            {
                version = new ContentVersionDto { id = id, contentHash = request.contentHash }, schemaVersion = request.schemaVersion,
                weapons = request.weapons, ammo = request.ammo, rules = request.rules,
            }, problems);
            PublishedCatalog.Drop(edited);
            Assert.That(used, Is.True, string.Join("\n", problems));
        }

        private static IEnumerator Play(WeaponCatalog numbers, string when)
        {
            var session = NetServices.Session;
            Assert.That(session.StartHost(new ServerStartOptions { Port = Port, UdpPort = UdpPort, StatsIntervalSeconds = 0f }), Is.True);
            for (var until = Time.realtimeSinceStartup + 30f; NetServices.LocalPlayer == null && Time.realtimeSinceStartup < until;)
            {
                yield return null;
            }

            Assert.That(NetServices.LocalPlayer, Is.Not.Null, "nobody spawned: " + when);
            yield return new WaitForSecondsRealtime(2f);

            var search = new Search(numbers);
            search.Run();
            Debug.Log($"[Numbers] {when}: {search.Objects} objects, {search.Holders} with weapon numbers");
            Assert.That(search.Old, Is.Empty, when);
            Assert.That(search.Holders, Is.GreaterThan(50), "the search does not see the game any more");
            foreach (var part in new[] { "InventoryServer", "DamageService", "FishNetPredictedMotor", "ItemContent" })
            {
                Assert.That(search.Seen, Has.Some.EqualTo(part), "the search did not get to " + part);
            }

            session.StopClient();
            session.StopServer();
            for (var until = Time.realtimeSinceStartup + 10f;
                 (session.ServerState != NetConnectionState.Stopped || session.ClientState != NetConnectionState.Stopped) && Time.realtimeSinceStartup < until;)
            {
                yield return null;
            }

            yield return new WaitForSecondsRealtime(0.5f);
        }

        private static IEnumerable<Type> GameTypes() =>
            from assembly in AppDomain.CurrentDomain.GetAssemblies()
            let name = assembly.GetName().Name
            where name.StartsWith("Game.", StringComparison.Ordinal) && !name.Contains("Test") && !name.EndsWith(".Editor", StringComparison.Ordinal)
                  && !name.Contains("AnimationReview") && !name.Contains("FiringRange")
            from type in assembly.GetTypes()
            select type;

        /// <summary>Everything that hangs on the game's static fields and components.</summary>
        private sealed class Search
        {
            private const BindingFlags Own = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

            private sealed class Same : IEqualityComparer<object>
            {
                bool IEqualityComparer<object>.Equals(object a, object b) => ReferenceEquals(a, b);
                int IEqualityComparer<object>.GetHashCode(object o) => RuntimeHelpers.GetHashCode(o);
            }

            private static readonly Dictionary<Type, FieldInfo[]> FieldsOf = new Dictionary<Type, FieldInfo[]>();
            private static readonly Dictionary<Type, bool> Plain = new Dictionary<Type, bool>();

            private readonly HashSet<object> _visited = new HashSet<object>(new Same());
            private readonly Queue<(object Thing, string Path)> _todo = new Queue<(object, string)>();
            private readonly HashSet<object> _right = new HashSet<object>(new Same());
            private readonly HashSet<int> _ranges = new HashSet<int> { 0 }, _reaches = new HashSet<int> { 0 };
            private readonly int _health;

            public readonly List<string> Old = new List<string>();
            public readonly HashSet<string> Seen = new HashSet<string>();
            public int Objects, Holders;

            public Search(WeaponCatalog catalog)
            {
                foreach (var right in new object[] { catalog, catalog.Rules, catalog.StarterKit }.Concat(catalog.Weapons).Concat(catalog.Ammo))
                {
                    _right.Add(right);
                }

                _right.Add(ItemContent.Active);
                _right.Add(ItemContent.Active.Catalog);
                foreach (var weapon in catalog.Weapons)
                {
                    var settings = catalog.Bake(weapon);
                    _ranges.Add(settings.IsMelee ? 0 : settings.MaxRangeCm);
                    _reaches.Add(settings.IsMelee ? settings.ReachCm : 0);
                }

                _health = catalog.BakeRules().MaxHealthCentiHp;
            }

            public void Run()
            {
                foreach (var type in GameTypes().Where(t => !t.ContainsGenericParameters))
                {
                    foreach (var field in type.GetFields(Own | BindingFlags.Static).Where(f => !f.IsLiteral))
                    {
                        Add(field.GetValue(null), $"{type.Name}.{field.Name}");
                    }
                }

                foreach (var part in Resources.FindObjectsOfTypeAll<MonoBehaviour>())
                {
                    if (part.gameObject.scene.IsValid())
                    {
                        Add(part, part.GetType().Name);
                    }
                }

                while (_todo.Count > 0)
                {
                    var (thing, path) = _todo.Dequeue();
                    Look(thing, path);
                }
            }

            private void Add(object thing, string path)
            {
                if (thing == null || Allowed.Any(a => path.EndsWith(a, StringComparison.Ordinal)) || IsPlain(thing.GetType()))
                {
                    return;
                }

                if (thing.GetType().IsValueType || _visited.Add(thing))
                {
                    _todo.Enqueue((thing, path.Length > 400 ? "..." + path.Substring(path.Length - 300) : path));
                }
            }

            private void Look(object thing, string path)
            {
                Objects++;
                var type = thing.GetType();
                Seen.Add(type.Name);
                switch (thing)
                {
                    case WeaponCatalog _:
                    case WeaponDefinition _:
                    case AmmoDefinition _:
                    case CombatRulesDefinition _:
                    case StarterKitDefinition _:
                    case ItemContent _:
                    case Game.Inventory.ItemCatalog _:
                        Check(_right.Contains(thing), thing, path);
                        break;
                    case WeaponSettings weapon:
                        // Parts of a weapon change neither its longest range nor the reach of an axe.
                        Check(weapon.IsMelee ? _reaches.Contains(weapon.ReachCm) : _ranges.Contains(weapon.MaxRangeCm), weapon.Class, path);
                        break;
                    case CombatRulesSettings rules:
                        Check(rules.MaxHealthCentiHp == 0 || rules.MaxHealthCentiHp == _health, "combat rules", path);
                        break;
                }

                if (thing is Delegate call)
                {
                    foreach (var one in call.GetInvocationList())
                    {
                        Add(one.Target, path + "()");
                    }

                    return;
                }

                if (thing is Array array)
                {
                    if (!IsPlain(type.GetElementType()))
                    {
                        foreach (var item in array)
                        {
                            Add(item, path + "[]");
                        }
                    }

                    return;
                }

                foreach (var field in Fields(type))
                {
                    Add(field.GetValue(thing), $"{path} > {type.Name}.{field.Name}");
                }
            }

            private void Check(bool right, object what, string path)
            {
                Holders++;
                if (!right && Old.Count < 40)
                {
                    Old.Add($"{path}: {what}");
                }
            }

            private static FieldInfo[] Fields(Type type)
            {
                if (!FieldsOf.TryGetValue(type, out var fields))
                {
                    var all = new List<FieldInfo>();
                    for (var t = type; t != null && t != typeof(object) && t != typeof(MonoBehaviour) && t != typeof(ScriptableObject); t = t.BaseType)
                    {
                        all.AddRange(t.GetFields(Own | BindingFlags.Instance).Where(f => !IsPlain(f.FieldType)));
                    }

                    FieldsOf[type] = fields = all.ToArray();
                }

                return fields;
            }

            /// <summary>Nothing of the game can hang on it.</summary>
            private static bool IsPlain(Type type)
            {
                if (Plain.TryGetValue(type, out var known))
                {
                    return known;
                }

                Plain[type] = false; // a type that holds itself
                bool plain;
                if (type == typeof(WeaponSettings) || type == typeof(CombatRulesSettings))
                {
                    plain = false;
                }
                else if (type.IsPrimitive || type.IsEnum || type.IsPointer || type.IsByRef || type == typeof(string) || type == typeof(decimal)
                         || typeof(MemberInfo).IsAssignableFrom(type) || typeof(Assembly).IsAssignableFrom(type)
                         || (type.Namespace ?? string.Empty).StartsWith("System.Threading", StringComparison.Ordinal)
                         || (type.Namespace ?? string.Empty).StartsWith("System.Reflection", StringComparison.Ordinal))
                {
                    plain = true;
                }
                else if (typeof(UnityEngine.Object).IsAssignableFrom(type))
                {
                    plain = type != typeof(UnityEngine.Object) && !typeof(MonoBehaviour).IsAssignableFrom(type) && !typeof(ScriptableObject).IsAssignableFrom(type)
                            && !type.IsAssignableFrom(typeof(MonoBehaviour));
                }
                else if (type.IsArray)
                {
                    plain = type.GetElementType().IsValueType && IsPlain(type.GetElementType());
                }
                else
                {
                    plain = type.IsValueType && type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).All(f => IsPlain(f.FieldType));
                }

                Plain[type] = plain;
                return plain;
            }
        }
    }
}
#endif
