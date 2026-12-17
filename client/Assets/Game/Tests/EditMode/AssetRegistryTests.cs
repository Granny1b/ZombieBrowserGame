using System.Linq;
using Game.Core;
using Game.DevTools.Editor;
using Game.Player;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// The asset registry (roadmap section 6): resolve order (local override, then committed, then nothing), the
    /// committed registry and player prefab, and the server-build rule for local-only assets.
    /// </summary>
    public sealed class AssetRegistryTests
    {
        private const string CommittedRegistryPath = "Assets/Game/Content/AssetRegistry.asset";
        private const string PlayerPrefabPath = "Assets/Game/Prefabs/Net/NetPlayer.prefab";

        private AssetRegistry _committed;
        private AssetRegistry _override;
        private GameObject _placeholder;
        private GameObject _paid;

        [SetUp]
        public void SetUp()
        {
            _committed = ScriptableObject.CreateInstance<AssetRegistry>();
            _override = ScriptableObject.CreateInstance<AssetRegistry>();
            _placeholder = new GameObject("placeholder");
            _paid = new GameObject("paid");
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_committed);
            Object.DestroyImmediate(_override);
            Object.DestroyImmediate(_placeholder);
            Object.DestroyImmediate(_paid);
        }

        [Test]
        public void Resolve_PrefersTheOverride_ThenTheCommittedEntry_ElseNull()
        {
            _committed.Set(new AssetRegistry.Entry { Id = "character.player", Prefab = _placeholder });
            _committed.Set(new AssetRegistry.Entry { Id = "prop.crate", Prefab = _placeholder });
            _override.Set(new AssetRegistry.Entry { Id = "character.player", Prefab = _paid });

            Assert.That(AssetRegistry.Resolve("character.player", _committed, _override).Prefab, Is.SameAs(_paid));
            Assert.That(AssetRegistry.Resolve("prop.crate", _committed, _override).Prefab, Is.SameAs(_placeholder));
            Assert.That(AssetRegistry.Resolve("zombie.walker_01", _committed, _override), Is.Null);
            Assert.That(AssetRegistry.Resolve("character.player", _committed, null).Prefab, Is.SameAs(_placeholder),
                "no override (clean clone, CI, server build)");
            Assert.That(AssetRegistry.Resolve("character.player", null, null), Is.Null);
            Assert.That(AssetRegistry.Resolve(null, _committed, _override), Is.Null);
        }

        [Test]
        public void Resolve_AnOverrideEntryWithoutPrefab_StillWins()
        {
            _committed.Set(new AssetRegistry.Entry { Id = "character.player", Prefab = _placeholder });
            _override.Set(new AssetRegistry.Entry { Id = "character.player" });
            Assert.That(AssetRegistry.Resolve("character.player", _committed, _override).Prefab, Is.Null);
        }

        [Test]
        public void Set_ReplacesByIdAndValidateFindsProblems()
        {
            _committed.Set(new AssetRegistry.Entry { Id = "a", Prefab = _placeholder });
            _committed.Set(new AssetRegistry.Entry { Id = "a", Prefab = _paid });
            Assert.That(_committed.Entries.Count, Is.EqualTo(1));
            Assert.That(_committed.Validate(), Is.Empty);

            var so = new SerializedObject(_committed);
            var list = so.FindProperty("_entries");
            list.arraySize = 3;
            list.GetArrayElementAtIndex(1).FindPropertyRelative("Id").stringValue = "a";
            list.GetArrayElementAtIndex(1).FindPropertyRelative("Scale").floatValue = 1f;
            list.GetArrayElementAtIndex(2).FindPropertyRelative("Id").stringValue = "";
            so.ApplyModifiedPropertiesWithoutUndo();
            var problems = _committed.Validate();
            Assert.That(problems.Count, Is.EqualTo(2), string.Join("; ", problems));
        }

        [Test]
        public void CommittedRegistry_MapsThePlayerToTheCapsule()
        {
            var registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>(CommittedRegistryPath);
            Assert.That(registry, Is.Not.Null, $"{CommittedRegistryPath} missing: run Tools > Setup > Create Grey-Box Scene");
            Assert.That(registry.Validate(), Is.Empty);
            Assert.That(registry.TryGet(AssetRegistry.PlayerCharacterId, out var entry), Is.True);
            Assert.That(entry.Prefab, Is.Null, "the committed placeholder is the capsule built into NetPlayer");
            Assert.That(entry.Controller, Is.Null);
            Assert.That(entry.Avatar, Is.Null);
        }

        [TestCase("zombie.military_sentry")]
        [TestCase("zombie.military_corpsman")]
        [TestCase("zombie.military_breacher")]
        [TestCase("npc.quest_giver")]
        [TestCase("prop.stash")]
        public void CommittedRegistry_ReservesTheIdsOfComingLooks(string id)
        {
            var registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>(CommittedRegistryPath);
            Assert.That(registry.TryGet(id, out var entry), Is.True);
            Assert.That(entry.Prefab, Is.Null, "bought art is only in the local override");
        }

        [Test]
        public void PlayerPrefab_HasTheVisualAndDriver_OnItsGraphics()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            Assert.That(prefab, Is.Not.Null);
            var graphics = prefab.transform.Find("Graphics");
            Assert.That(graphics, Is.Not.Null);
            var visual = graphics.GetComponent<CharacterVisual>();
            Assert.That(visual, Is.Not.Null, "regenerate with Tools > Setup > Create Grey-Box Scene");
            Assert.That(graphics.GetComponent<PlayerAnimationDriver>(), Is.Not.Null);
            Assert.That(visual.AssetId, Is.EqualTo(AssetRegistry.PlayerCharacterId));

            var so = new SerializedObject(visual);
            Assert.That(AssetDatabase.GetAssetPath(so.FindProperty("_registry").objectReferenceValue), Is.EqualTo(CommittedRegistryPath));
            var placeholder = so.FindProperty("_placeholder");
            var names = Enumerable.Range(0, placeholder.arraySize)
                .Select(i => ((GameObject)placeholder.GetArrayElementAtIndex(i).objectReferenceValue).name).ToArray();
            Assert.That(names, Is.EquivalentTo(new[] { "Body", "Visor" }));
            Assert.That(graphics.GetComponentsInChildren<Animator>(true), Is.Empty, "the committed capsule has no Animator");
        }

        [Test]
        public void ServerBuildRule_FlagsPaidAndLocalAssetsOnly()
        {
            var forbidden = LocalAssetBuildRules.ForbiddenInServerBuild(new[]
            {
                "Assets/Game/Scenes/GreyBox.unity",
                "Assets/Synty/SomePack/Models/Model.fbx",
                "Assets/ThirdParty/Pack/x.mat",
                "Assets/AssetRegistry/Local/Resources/AssetRegistryLocal.asset",
                "Assets/AssetRegistry/Local/Characters/character.player.prefab",
                "Assets/Synty/SomePack/Models/Model.fbx",
                "Resources/unity_builtin_extra",
                "",
                null,
                "Assets/SyntyLike/notpaid.mat",
                "Assets/Synty/SomePack/Scripts/Sample.cs",
                "Packages/com.unity.render-pipelines.universal/Shaders/Lit.shader",
            });
            Assert.That(forbidden, Is.EqualTo(new[]
            {
                "Assets/Synty/SomePack/Models/Model.fbx",
                "Assets/ThirdParty/Pack/x.mat",
                "Assets/AssetRegistry/Local/Resources/AssetRegistryLocal.asset",
                "Assets/AssetRegistry/Local/Characters/character.player.prefab",
            }));
            Assert.That(LocalAssetBuildRules.IsLocalOnly("Assets\\Synty\\a.prefab"), Is.True, "backslashes");
            Assert.That(LocalAssetBuildRules.IsScript("Assets/Synty/a/b.cs"), Is.True, "code is reported, not failed on");
            Assert.That(LocalAssetBuildRules.ExcludedFolder, Does.Not.EndWith("/Resources"));
            Assert.That(LocalAssetBuildRules.ExcludedFolder, Does.Not.Contain("/Resources/"));
            Assert.That(LocalAssetRegistrySetup.RegistryPath,
                Is.EqualTo("Assets/AssetRegistry/Local/Resources/" + AssetRegistry.LocalOverrideResourcePath + ".asset"),
                "Resources.Load finds the override by this name");
        }
    }
}
