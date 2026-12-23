using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Game.Contracts.Api;
using Game.Contracts.Content;
using Game.DevTools.Editor;
using Game.Net.Combat;
using Game.Weapons;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// The content contracts (shared/Contracts/Content, ADR 005 W14): the JSON names JsonUtility writes are the camelCase
    /// field names the API reads, enum values are the contracts' strings, and asset -> DTO -> JSON -> DTO -> asset is
    /// exact for every starter weapon and ammo type (same serialized fields, same hash).
    /// </summary>
    public sealed class WeaponContentContractTests
    {
        private readonly List<Object> _created = new List<Object>();

        [TearDown]
        public void DestroyCreated()
        {
            foreach (var o in _created)
            {
                Object.DestroyImmediate(o);
            }

            _created.Clear();
        }

        private T Create<T>() where T : ScriptableObject
        {
            var o = ScriptableObject.CreateInstance<T>();
            _created.Add(o);
            return o;
        }

        [Test]
        public void Routes_AreThePlannedPaths()
        {
            Assert.That(ApiRoutes.ContentVersions, Is.EqualTo("/api/content/versions"));
            Assert.That(ApiRoutes.ContentVersionsLatest, Is.EqualTo("/api/content/versions/latest"));
            Assert.That(ApiRoutes.ContentVersionWeapons, Is.EqualTo("/api/content/versions/{id}/weapons"));
            Assert.That(ApiRoutes.ContentVersionWeaponsFor(42), Is.EqualTo("/api/content/versions/42/weapons"));
            Assert.That(ApiRoutes.AdminPrefix, Is.EqualTo("/api/admin"));
            Assert.That(ApiRoutes.AdminContentWeapons, Is.EqualTo("/api/admin/content/weapons"));
            Assert.That(ContentSchema.Version, Is.EqualTo(1));
        }

        [Test]
        public void EveryContentDto_IsSerializableWithPublicCamelCaseFields()
        {
            var types = typeof(WeaponDefinitionDto).Assembly.GetTypes()
                .Where(t => t.Namespace == "Game.Contracts.Content" && t.IsClass && !t.IsAbstract).ToList();
            Assert.That(types.Count, Is.GreaterThanOrEqualTo(10));
            foreach (var type in types.Where(t => !t.IsSealed || !t.IsAbstract))
            {
                if (type.IsAbstract && type.IsSealed)
                {
                    continue; // static constant classes
                }

                Assert.That(type.IsSerializable, Is.True, type.Name);
                Assert.That(type.GetProperties(BindingFlags.Public | BindingFlags.Instance), Is.Empty, type.Name);
                foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
                {
                    Assert.That(char.IsLower(field.Name[0]), Is.True, $"{type.Name}.{field.Name}");
                }
            }
        }

        [Test]
        public void WeaponDto_WireNames_AreTheFieldNames()
        {
            var w = Create<WeaponDefinition>();
            StarterWeaponsGenerator.FillWeapon(w, "weapon.ar_carbine");
            w.AttachmentSlots = default; // no places: an empty list, not a missing field
            var json = JsonUtility.ToJson(WeaponContentMapper.ToDto(w));
            StringAssert.Contains("\"id\":\"weapon.ar_carbine\"", json);
            StringAssert.Contains("\"weaponClass\":\"assault_rifle\"", json);
            StringAssert.Contains("\"slot\":\"primary\"", json);
            StringAssert.Contains("\"fireModes\":[\"semi\",\"burst\",\"auto\"]", json);
            StringAssert.Contains("\"defaultFireMode\":\"auto\"", json);
            StringAssert.Contains("\"rpm\":700", json);
            StringAssert.Contains("\"damageCentiHp\":1900", json);
            StringAssert.Contains("\"falloff\":[{\"distanceCm\":3000,\"multiplierPermille\":1000},{\"distanceCm\":10000,\"multiplierPermille\":700}]", json);
            StringAssert.Contains("\"recoilPattern\":[{\"pitchMillideg\":450,\"yawMillideg\":0}", json);
            StringAssert.Contains("\"ammoId\":\"ammo.556\"", json);
            StringAssert.Contains("\"reloadTacticalMs\":2200", json);
            StringAssert.Contains("\"attachmentSlots\":[]", json);
            foreach (var field in typeof(WeaponDefinitionDto).GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                StringAssert.Contains($"\"{field.Name}\":", json, field.Name);
            }

            var shotgun = Create<WeaponDefinition>();
            StarterWeaponsGenerator.FillWeapon(shotgun, "weapon.shotgun_pump");
            shotgun.AttachmentSlots = AttachmentSlotFlags.Optic | AttachmentSlotFlags.Stock;
            json = JsonUtility.ToJson(WeaponContentMapper.ToDto(shotgun));
            StringAssert.Contains("\"pelletPattern\":[{\"xPermille\":0,\"yPermille\":0},{\"xPermille\":700,\"yPermille\":0}", json);
            StringAssert.Contains("\"attachmentSlots\":[\"optic\",\"stock\"]", json);
            StringAssert.Contains("\"weaponClass\":\"shotgun\"", json);

            var ammo = Create<AmmoDefinition>();
            ammo.Id = "ammo.12g";
            ammo.DisplayName = "12 gauge";
            Assert.That(JsonUtility.ToJson(WeaponContentMapper.ToDto(ammo)), Is.EqualTo(
                "{\"id\":\"ammo.12g\",\"displayName\":\"12 gauge\",\"damagePermille\":1000,\"penetrationPermille\":1000," +
                "\"pelletCountOverride\":0,\"velocityPermille\":1000,\"modelId\":\"\"}"));
        }

        [Test]
        public void Mapper_RoundTripsEveryStarterWeaponThroughJson()
        {
            foreach (var id in StarterWeaponsGenerator.WeaponIds)
            {
                var original = Create<WeaponDefinition>();
                StarterWeaponsGenerator.FillWeapon(original, id);
                original.AttachmentSlots = AttachmentSlotFlags.Muzzle | AttachmentSlotFlags.Magazine;
                original.CompatibleAmmoIds = new[] { "ammo.test" };

                var json = JsonUtility.ToJson(WeaponContentMapper.ToDto(original));
                var copy = Create<WeaponDefinition>();
                var problems = new List<string>();
                WeaponContentMapper.Apply(JsonUtility.FromJson<WeaponDefinitionDto>(json), copy, problems);

                Assert.That(problems, Is.Empty, id);
                Assert.That(JsonUtility.ToJson(copy), Is.EqualTo(JsonUtility.ToJson(original)), id);
                Assert.That(copy.ComputeHash(), Is.EqualTo(original.ComputeHash()), id);
                Assert.That(JsonUtility.ToJson(WeaponContentMapper.ToDto(copy)), Is.EqualTo(json), id);
            }
        }

        [Test]
        public void Mapper_RoundTripsAmmo_AndReportsUnknownStrings()
        {
            var ammo = Create<AmmoDefinition>();
            ammo.Id = "ammo.556";
            ammo.DamagePermille = 1100;
            ammo.PenetrationPermille = 900;
            ammo.PelletCountOverride = 3;
            ammo.VelocityPermille = 950;
            ammo.ModelId = "model.ammo.556";
            var copy = Create<AmmoDefinition>();
            WeaponContentMapper.Apply(JsonUtility.FromJson<AmmoDefinitionDto>(JsonUtility.ToJson(WeaponContentMapper.ToDto(ammo))), copy);
            Assert.That(JsonUtility.ToJson(copy), Is.EqualTo(JsonUtility.ToJson(ammo)));
            Assert.That(copy.ComputeHash(), Is.EqualTo(ammo.ComputeHash()));

            var w = Create<WeaponDefinition>();
            StarterWeaponsGenerator.FillWeapon(w, "weapon.pistol_light");
            var dto = WeaponContentMapper.ToDto(w);
            dto.weaponClass = "laser";
            dto.slot = "back";
            dto.fireModes = new[] { "semi", "plasma" };
            dto.defaultFireMode = "?";
            dto.attachmentSlots = new[] { "bayonet" };
            var target = Create<WeaponDefinition>();
            target.Class = WeaponClass.Sniper;
            var problems = new List<string>();
            WeaponContentMapper.Apply(dto, target, problems);
            Assert.That(problems.Count, Is.EqualTo(5), string.Join(" | ", problems));
            Assert.That(target.Class, Is.EqualTo(WeaponClass.Sniper), "an unknown string leaves the field as it was");
            Assert.That(target.FireModes, Is.EqualTo(FireModeFlags.Semi));
        }

        [Test]
        public void PublishRequest_CarriesTheCatalogAndItsHash()
        {
            var catalog = Create<WeaponCatalog>();
            var w = Create<WeaponDefinition>();
            StarterWeaponsGenerator.FillWeapon(w, "weapon.ar_carbine");
            var a = Create<AmmoDefinition>();
            a.Id = "ammo.556";
            catalog.Weapons = new[] { w };
            catalog.Ammo = new[] { a };
            var request = WeaponContentMapper.ToPublishRequest(catalog, "first", "sam");
            Assert.That(request.schemaVersion, Is.EqualTo(ContentSchema.Version));
            Assert.That(request.contentHash, Is.EqualTo(Game.Net.StableHash.Format(catalog.ComputeHash())));
            Assert.That(request.weapons.Single().id, Is.EqualTo("weapon.ar_carbine"));
            Assert.That(request.ammo.Single().id, Is.EqualTo("ammo.556"));
            Assert.That(request.rules.semiRpmCap, Is.EqualTo(600), "no rules asset: the ADR defaults the hash used");
            Assert.That(request.baseVersionId, Is.EqualTo(0L), "no manifest: the first publish");
            Assert.That(request.publishedBy, Is.EqualTo("sam"));
            var json = JsonUtility.ToJson(request);
            StringAssert.StartsWith("{\"schemaVersion\":1,\"contentHash\":\"", json);
            StringAssert.Contains("\"notes\":\"first\",\"weapons\":[{\"id\":\"weapon.ar_carbine\"", json);
            StringAssert.Contains("\"rules\":{\"maxHealthCentiHp\":10000,", json);
            StringAssert.EndsWith("\"baseVersionId\":0,\"publishedBy\":\"sam\"}", json);

            // Review content-3: the base version is the committed manifest's.
            var manifest = Create<ContentManifest>();
            manifest.VersionId = 41;
            catalog.Manifest = manifest;
            Assert.That(WeaponContentMapper.ToPublishRequest(catalog, "next").baseVersionId, Is.EqualTo(41L));
        }

        [Test]
        public void RulesDto_WireNames_AndRoundTrip()
        {
            var rules = Create<CombatRulesDefinition>();
            rules.ResetToDefaults();
            rules.RespawnRule = RespawnRule.Random;
            rules.KillFeedMode = KillFeedMode.InvolvedOnly;
            rules.SpreadSeedMode = SpreadSeedMode.Shared;
            rules.LegsPermille = 650;
            var json = JsonUtility.ToJson(WeaponContentMapper.ToDto(rules.Bake()));
            Assert.That(json, Is.EqualTo(
                "{\"maxHealthCentiHp\":10000,\"headPermille\":2000,\"torsoPermille\":1000,\"legsPermille\":650," +
                "\"deathScreenMs\":5000,\"respawnRule\":\"random\",\"killFeedMode\":\"involved_only\"," +
                "\"spreadSeedMode\":\"shared\",\"semiRpmCap\":600,\"ttkFloorMs\":300,\"armorPreviewTiersPermille\":[0,250,400,550]," +
                "\"pelletHitFractions\":[{\"distanceCm\":500,\"multiplierPermille\":1000},{\"distanceCm\":1000,\"multiplierPermille\":750}," +
                "{\"distanceCm\":3000,\"multiplierPermille\":200},{\"distanceCm\":8000,\"multiplierPermille\":30}]," +
                "\"rangeTargetsRespawnAtOnce\":true,\"headshotsKill\":true}"));
            foreach (var field in typeof(CombatRulesDto).GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                StringAssert.Contains($"\"{field.Name}\":", json, field.Name);
            }

            var copy = Create<CombatRulesDefinition>();
            var problems = new List<string>();
            WeaponContentMapper.Apply(JsonUtility.FromJson<CombatRulesDto>(json), copy, problems);
            Assert.That(problems, Is.Empty);
            Assert.That(JsonUtility.ToJson(copy), Is.EqualTo(JsonUtility.ToJson(rules)));
            Assert.That(copy.ComputeHash(), Is.EqualTo(rules.ComputeHash()));

            var bad = WeaponContentMapper.ToDto(rules.Bake());
            bad.respawnRule = "nearest";
            bad.killFeedMode = "?";
            bad.spreadSeedMode = "server";
            WeaponContentMapper.Apply(bad, copy, problems);
            Assert.That(problems.Count, Is.EqualTo(3), string.Join(" | ", problems));
            Assert.That(copy.RespawnRule, Is.EqualTo(RespawnRule.Random), "an unknown string leaves the field as it was");
        }

        [Test]
        public void PublishedSnapshot_RebuildsItsOwnContentHash_WhenTheLocalRulesChanged()
        {
            // Review content-2: a version carries its rules, so a Pull into a catalog whose rules have changed since
            // restores the version's rules and its hash (the round 3 "Pull restores N-1 with the same hash" gate).
            var catalog = Create<WeaponCatalog>();
            catalog.Rules = Create<CombatRulesDefinition>();
            catalog.Rules.ResetToDefaults();
            var weapons = new List<WeaponDefinition>();
            foreach (var id in StarterWeaponsGenerator.WeaponIds)
            {
                var w = Create<WeaponDefinition>();
                StarterWeaponsGenerator.FillWeapon(w, id);
                weapons.Add(w);
            }

            var ammo = new List<AmmoDefinition>();
            foreach (var id in StarterWeaponsGenerator.AmmoIds)
            {
                var a = Create<AmmoDefinition>();
                a.Id = id;
                a.DisplayName = id;
                ammo.Add(a);
            }

            catalog.Weapons = weapons.ToArray();
            catalog.Ammo = ammo.ToArray();
            var published = JsonUtility.ToJson(WeaponContentMapper.ToPublishRequest(catalog, "N-1"));

            catalog.Rules.LegsPermille = 650; // version N changes a rule
            catalog.Rules.SemiRpmCap = 500;
            Assert.That(Game.Net.StableHash.Format(catalog.ComputeHash()),
                Is.Not.EqualTo(JsonUtility.FromJson<PublishContentRequest>(published).contentHash));

            // Pull N-1: weapons, ammo and rules written back.
            var snapshot = JsonUtility.FromJson<PublishContentRequest>(published);
            var problems = new List<string>();
            for (var i = 0; i < snapshot.weapons.Length; i++)
            {
                WeaponContentMapper.Apply(snapshot.weapons[i], catalog.Weapons[i], problems);
            }

            for (var i = 0; i < snapshot.ammo.Length; i++)
            {
                WeaponContentMapper.Apply(snapshot.ammo[i], catalog.Ammo[i]);
            }

            WeaponContentMapper.Apply(snapshot.rules, catalog.Rules, problems);
            Assert.That(problems, Is.Empty);
            Assert.That(Game.Net.StableHash.Format(catalog.ComputeHash()), Is.EqualTo(snapshot.contentHash));
        }
    }
}
