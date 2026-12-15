using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Game.Contracts.Api;
using Game.Contracts.Content;

namespace Game.Api.Tests;

/// <summary>
/// Publish requests that are refused before anything is stored (ADR 005 W15): 503, 401, 415 and 400. The host has no
/// database, so these also prove that a refused request never reaches it. Needs no Docker.
/// </summary>
public sealed class ContentPublishRequestTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ------------------------------------------------------------------ token

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("only-31-characters-long-token-x")]
    [InlineData("change-me-content-admin-token")] // infra/.env.example
    [InlineData("change-me-but-longer-than-thirty-two-characters")]
    [InlineData("CHANGE-ME-but-longer-than-thirty-two-characters")]
    public async Task Publish_NoUsableTokenConfigured_Returns503EvenForThatToken(string? configured)
    {
        await using var factory = ContentTestClient.CreateFactory(ContentTestClient.NoDatabase, configured);
        using var client = factory.CreateClient();

        using var response = await client.PublishAsync(
            ContentTestClient.StarterCatalog(), Ct, token: string.IsNullOrEmpty(configured) ? null : configured);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("disabled", (await response.ReadAsync<ContentErrorResponse>(Ct)).error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Bearer")]
    [InlineData("Bearer wrong-token")]
    [InlineData("Bearer " + ContentTestClient.AdminToken + "x")]
    [InlineData("Basic " + ContentTestClient.AdminToken)]
    [InlineData(ContentTestClient.AdminToken)]
    public async Task Publish_MissingOrWrongToken_Returns401(string? authorization)
    {
        await using var factory = ContentTestClient.CreateFactory(ContentTestClient.NoDatabase);
        using var client = factory.CreateClient();
        if (authorization is not null)
        {
            Assert.True(client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", authorization));
        }

        using var response = await client.PublishAsync(ContentTestClient.StarterCatalog(), Ct, token: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
    }

    [Fact]
    public async Task Publish_WithoutToken_Returns401BeforeTheBodyIsParsed()
    {
        await using var factory = ContentTestClient.CreateFactory(ContentTestClient.NoDatabase);
        using var client = factory.CreateClient();

        using var response = await client.PublishAsync("{ not json", Ct, token: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("true", HttpStatusCode.NotFound)]
    [InlineData("1", HttpStatusCode.NotFound)]
    [InlineData("false", HttpStatusCode.BadRequest)] // past the token check: the body is not valid
    public async Task Publish_ThroughThePublicSite_Returns404EvenWithTheToken(string publicSite, HttpStatusCode expected)
    {
        await using var factory = ContentTestClient.CreateFactory(ContentTestClient.NoDatabase);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Public-Site", publicSite); // what infra/proxy/Caddyfile sends

        using var response = await client.PublishAsync("{ not json", Ct);

        Assert.Equal(expected, response.StatusCode);
    }

    // ------------------------------------------------------------------ body

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{ not json")]
    [InlineData("{\"schemaVersion\":\"one\"}")]
    public async Task Publish_UnreadableBody_Returns400(string body)
    {
        await using var factory = ContentTestClient.CreateFactory(ContentTestClient.NoDatabase);
        using var client = factory.CreateClient();

        using var response = await client.PublishAsync(body, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(string.IsNullOrEmpty((await response.ReadAsync<ContentErrorResponse>(Ct)).error));
    }

    [Fact]
    public async Task Publish_UnknownField_Returns400InsteadOfDroppingIt()
    {
        await using var factory = ContentTestClient.CreateFactory(ContentTestClient.NoDatabase);
        using var client = factory.CreateClient();
        var body = ContentTestClient.StarterCatalogJson.Replace("\"rpm\": 400", "\"rpm\": 400, \"newField\": 1", StringComparison.Ordinal);

        using var response = await client.PublishAsync(body, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("newField", Assert.Single((await response.ReadAsync<ContentErrorResponse>(Ct)).problems), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Publish_NotJsonContentType_Returns415()
    {
        await using var factory = ContentTestClient.CreateFactory(ContentTestClient.NoDatabase);
        using var client = factory.CreateClient();

        using var response = await client.PublishAsync(ContentTestClient.StarterCatalogJson, Ct, contentType: "text/plain");

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    // ------------------------------------------------------------------ content

    private static readonly Dictionary<string, (Action<PublishContentRequest> Break, string Problem)> InvalidContent = new()
    {
        ["schema version"] = (r => r.schemaVersion = ContentSchema.Version + 1, "Schema version 2"),
        ["hash missing"] = (r => r.contentHash = null, "content hash"),
        ["hash not hex"] = (r => r.contentHash = "0A1B2C3D", "content hash"),
        ["negative base"] = (r => r.baseVersionId = -1, "Base version -1"),
        ["publisher missing"] = (r => r.publishedBy = " ", "publishedBy"),
        ["publisher with line break"] = (r => r.publishedBy = "a\nb", "publishedBy"),
        ["publisher too long"] = (r => r.publishedBy = new string('a', 101), "publishedBy"),
        ["notes with NUL"] = (r => r.notes = "a\0b", "NUL"),
        ["rules missing"] = (r => r.rules = null, "combat rules are missing"),
        ["rules enum"] = (r => r.rules.killFeedMode = "everyone", "rules: Kill feed mode 'everyone'"),
        ["rules range"] = (r => r.rules.semiRpmCap = 1801, "rules: Semi RPM cap 1801"),
        ["no weapons"] = (r => r.weapons = [], "0 weapons"),
        ["null weapon"] = (r => r.weapons[2] = null, "Weapon entry 2 is empty"),
        ["duplicate weapon"] = (r => r.weapons[1] = r.weapons[0], "weapon.pistol_light: Listed twice"),
        ["duplicate ammo"] = (r => r.ammo[1] = r.ammo[0], "Listed twice"),
        ["weapon id missing"] = (r => r.weapons[0].id = null, "weapons[0]: Id ''"),
        ["weapon id prefix"] = (r => r.weapons[0].id = "ammo.pistol", "must start with 'weapon.'"),
        ["weapon id characters"] = (r => r.weapons[0].id = "weapon.Pistol", "lower-case"),
        ["weapon id too long"] = (r => r.weapons[0].id = "weapon." + new string('a', 58), "at most 64"),
        ["weapon class"] = (r => r.weapons[0].weaponClass = "Pistol", "Weapon class 'Pistol'"),
        ["gun in melee slot"] = (r => r.weapons[0].slot = WeaponSlots.Melee, "Only melee weapons"),
        ["fire mode"] = (r => r.weapons[0].fireModes = ["full"], "Fire mode 'full'"),
        ["default fire mode"] = (r => r.weapons[0].defaultFireMode = FireModes.Auto, "Default fire mode 'auto'"),
        ["rpm"] = (r => r.weapons[3].rpm = 1801, "weapon.ar_carbine: RPM 1801"),
        ["semi cap"] = (r => r.weapons[0].rpm = 601, "above the semi cap 600"),
        ["damage"] = (r => r.weapons[0].damageCentiHp = 0, "Damage (centi-HP) 0"),
        ["falloff order"] = (r => Array.Reverse(r.weapons[0].falloff), "Falloff: key 1"),
        ["falloff multiplier"] = (r => r.weapons[0].falloff[0].multiplierPermille = 0, "Falloff: key 0 multiplier"),
        ["unknown ammo"] = (r => r.weapons[0].ammoId = "ammo.none", "Ammo 'ammo.none' is not in the catalog"),
        ["magazine"] = (r => r.weapons[0].magazineSize = 256, "Magazine 256"),
        ["reload"] = (r => r.weapons[0].reloadEmptyMs = 8517, "Empty reload (ms) 8517"),
        ["pellet pattern length"] = (r => r.weapons[2].pelletCount = 8, "9 entries for 8 pellets"),
        ["pellet outside the cone"] = (r => r.weapons[2].pelletPattern[0].xPermille = int.MinValue, "outside the cone"),
        ["recoil kick"] = (r => r.weapons[0].recoilPattern[0].yawMillideg = int.MinValue, "Recoil kick 0 yaw"),
        ["recoil loop"] = (r => r.weapons[0].recoilLoopStart = 99, "Recoil loop start 99"),
        ["flight time"] = (r => r.weapons[5].maxFlightMs = 1001, "weapon.sniper_bolt: Max flight (ms) 1001"),
        ["melee with ammo"] = (r => r.weapons[6].ammoId = "ammo.9mm", "weapon.melee_fireaxe: Melee: no ammo"),
        ["attachment slot"] = (r => r.weapons[0].attachmentSlots = ["scope"], "Attachment slot 'scope'"),
        ["ammo range"] = (r => r.ammo[0].damagePermille = 0, "Damage multiplier (permille) 0"),
    };

    public static TheoryData<string> InvalidContentCases => [.. InvalidContent.Keys];

    [Theory]
    [MemberData(nameof(InvalidContentCases))]
    public async Task Publish_InvalidContent_Returns400WithTheProblem(string name)
    {
        await using var factory = ContentTestClient.CreateFactory(ContentTestClient.NoDatabase);
        using var client = factory.CreateClient();
        var request = ContentTestClient.StarterCatalog();
        InvalidContent[name].Break(request);

        using var response = await client.PublishAsync(request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.ReadAsync<ContentErrorResponse>(Ct);
        Assert.Contains(error.problems, p => p.Contains(InvalidContent[name].Problem, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Publish_ManyProblems_AnswerIsCapped()
    {
        await using var factory = ContentTestClient.CreateFactory(ContentTestClient.NoDatabase);
        using var client = factory.CreateClient();
        var request = ContentTestClient.StarterCatalog();
        request.rules.armorPreviewTiersPermille = [.. Enumerable.Repeat(-1, 1000)];

        using var response = await client.PublishAsync(request, Ct);

        var error = await response.ReadAsync<ContentErrorResponse>(Ct);
        Assert.Equal(101, error.problems.Length);
        Assert.Equal("... and 900 more.", error.problems[^1]);
    }

    [Fact]
    public void ErrorResponse_WireNames_AreTheFieldNames()
    {
        var json = JsonSerializer.Serialize(
            new ContentErrorResponse { error = "e", problems = ["p"], latestVersionId = 7 }, HealthJson.ContractJson);

        Assert.Equal("{\"error\":\"e\",\"problems\":[\"p\"],\"latestVersionId\":7}", json);
    }
}
