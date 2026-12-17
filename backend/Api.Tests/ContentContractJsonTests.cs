using System.Reflection;
using System.Text.Json;
using Game.Contracts.Api;
using Game.Contracts.Content;

namespace Game.Api.Tests;

/// <summary>
/// The content contracts (ADR 005 W14) through the API's JSON settings: System.Text.Json with the web defaults and
/// IncludeFields writes exactly the camelCase field names Unity's JsonUtility writes and reads. No database needed.
/// </summary>
public sealed class ContentContractJsonTests
{
    [Fact]
    public void WeaponDefinitionDto_WireNames_AreTheFieldNames()
    {
        var dto = new WeaponDefinitionDto
        {
            id = "weapon.ar_carbine",
            weaponClass = WeaponClasses.AssaultRifle,
            fireModes = [FireModes.Semi, FireModes.Auto],
            falloff = [new FalloffKeyDto { distanceCm = 3000, multiplierPermille = 1000 }],
            recoilPattern = [new RecoilKickDto { pitchMillideg = 450, yawMillideg = -150 }],
            pelletPattern = [new PelletOffsetDto { xPermille = 700, yPermille = 0 }],
            damageCentiHp = 1900,
        };

        var json = JsonSerializer.Serialize(dto, HealthJson.ContractJson);

        Assert.Contains("\"weaponClass\":\"assault_rifle\"", json, StringComparison.Ordinal);
        Assert.Contains("\"fireModes\":[\"semi\",\"auto\"]", json, StringComparison.Ordinal);
        Assert.Contains("\"falloff\":[{\"distanceCm\":3000,\"multiplierPermille\":1000}]", json, StringComparison.Ordinal);
        Assert.Contains("\"recoilPattern\":[{\"pitchMillideg\":450,\"yawMillideg\":-150}]", json, StringComparison.Ordinal);
        Assert.Contains("\"pelletPattern\":[{\"xPermille\":700,\"yPermille\":0}]", json, StringComparison.Ordinal);
        foreach (var field in typeof(WeaponDefinitionDto).GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            Assert.Contains($"\"{field.Name}\":", json, StringComparison.Ordinal);
        }

        var back = JsonSerializer.Deserialize<WeaponDefinitionDto>(json, HealthJson.ContractJson);
        Assert.NotNull(back);
        Assert.Equal(1900, back.damageCentiHp);
        Assert.Equal(-150, back.recoilPattern[0].yawMillideg);
    }

    [Fact]
    public void PublishRequestAndSnapshot_RoundTrip()
    {
        var request = new PublishContentRequest
        {
            schemaVersion = ContentSchema.Version,
            contentHash = "0a1b2c3d",
            notes = "first",
            weapons = [new WeaponDefinitionDto { id = "weapon.pistol_light" }],
            ammo = [new AmmoDefinitionDto { id = "ammo.9mm", damagePermille = 1000 }],
            rules = new CombatRulesDto
            {
                maxHealthCentiHp = 10000,
                legsPermille = 700,
                respawnRule = RespawnRules.FarthestFromKiller,
                killFeedMode = KillFeedModes.Global,
                spreadSeedMode = SpreadSeedModes.Hybrid,
                semiRpmCap = 600,
                armorPreviewTiersPermille = [0, 250],
                pelletHitFractions = [new FalloffKeyDto { distanceCm = 500, multiplierPermille = 1000 }],
                rangeTargetsRespawnAtOnce = true,
                headshotsKill = true,
            },
            baseVersionId = 6,
            publishedBy = "sam",
        };

        var json = JsonSerializer.Serialize(request, HealthJson.ContractJson);
        Assert.StartsWith("{\"schemaVersion\":1,\"contentHash\":\"0a1b2c3d\",\"notes\":\"first\",\"weapons\":[{\"id\":\"weapon.pistol_light\"", json, StringComparison.Ordinal);
        Assert.EndsWith("\"baseVersionId\":6,\"publishedBy\":\"sam\"}", json, StringComparison.Ordinal);
        Assert.Contains("\"rules\":{\"maxHealthCentiHp\":10000,", json, StringComparison.Ordinal);
        Assert.Contains("\"respawnRule\":\"farthest_from_killer\",\"killFeedMode\":\"global\",\"spreadSeedMode\":\"hybrid\"", json, StringComparison.Ordinal);
        Assert.Contains("\"pelletHitFractions\":[{\"distanceCm\":500,\"multiplierPermille\":1000}],\"rangeTargetsRespawnAtOnce\":true,\"headshotsKill\":true}", json, StringComparison.Ordinal);
        foreach (var type in new[] { typeof(PublishContentRequest), typeof(CombatRulesDto), typeof(ContentSnapshotResponse) })
        {
            var sample = type == typeof(PublishContentRequest) ? json
                : type == typeof(CombatRulesDto) ? JsonSerializer.Serialize(request.rules, HealthJson.ContractJson)
                : JsonSerializer.Serialize(new ContentSnapshotResponse { rules = request.rules }, HealthJson.ContractJson);
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                Assert.Contains($"\"{field.Name}\":", sample, StringComparison.Ordinal);
            }
        }

        var request2 = JsonSerializer.Deserialize<PublishContentRequest>(json, HealthJson.ContractJson);
        Assert.NotNull(request2);
        Assert.Equal(6, request2.baseVersionId);
        Assert.Equal("sam", request2.publishedBy);
        Assert.Equal(600, request2.rules.semiRpmCap);
        Assert.Equal(250, request2.rules.armorPreviewTiersPermille[1]);

        var snapshot = new ContentSnapshotResponse
        {
            version = new ContentVersionDto { id = 7, publishedAt = "2026-12-15T10:00:00.0000000Z", publishedBy = "tests", notes = "n", contentHash = "0a1b2c3d" },
            schemaVersion = ContentSchema.Version,
            weapons = request.weapons,
            ammo = request.ammo,
            rules = request.rules,
        };
        var back = JsonSerializer.Deserialize<ContentSnapshotResponse>(JsonSerializer.Serialize(snapshot, HealthJson.ContractJson), HealthJson.ContractJson);
        Assert.NotNull(back);
        Assert.Equal(7, back.version.id);
        Assert.Equal("ammo.9mm", back.ammo[0].id);
        Assert.Equal(700, back.rules.legsPermille);
        Assert.Equal(KillFeedModes.Global, back.rules.killFeedMode);
        Assert.Equal("/api/content/versions/7/weapons", ApiRoutes.ContentVersionWeaponsFor(7));
        Assert.Equal("/api/admin/content/weapons", ApiRoutes.AdminContentWeapons);
    }
}
