using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Game.Contracts.Api;
using Game.Contracts.Content;

namespace Game.Api.Tests;

/// <summary>Helpers for the content endpoint tests: the API with an admin token, the starter catalog, publish and read.</summary>
internal static class ContentTestClient
{
    /// <summary>A made-up token, used only by these in-memory hosts.</summary>
    public const string AdminToken = "unit-test-admin-token-0123456789abcdef";

    public static ApiFactory CreateFactory(string connectionString, string? adminToken = AdminToken) =>
        new(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = connectionString,
            ["Database:MigrateOnStartup"] = connectionString == NoDatabase ? "false" : "true",
            ["Auth:ContentAdminToken"] = adminToken,
        });

    /// <summary>For requests that must be answered before the database is used: any query fails at once.</summary>
    public static string NoDatabase { get; } = ApiFactory.UnreachableConnectionString();

    /// <summary>
    /// The publish body for the client's starter weapons (7 weapons, 5 ammo types, the combat rules), generated from the
    /// committed assets under client/Assets/Game/Content/Weapons; its hash is the one ADR 005 records for them.
    /// </summary>
    public static string StarterCatalogJson { get; } =
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Content", "starter-catalog.json"));

    public static PublishContentRequest StarterCatalog()
    {
        var request = JsonSerializer.Deserialize<PublishContentRequest>(StarterCatalogJson, HealthJson.ContractJson);
        Assert.NotNull(request);
        return request;
    }

    public static Task<HttpResponseMessage> PublishAsync(
        this HttpClient client, PublishContentRequest request, CancellationToken ct, string? token = AdminToken) =>
        client.PublishAsync(JsonSerializer.Serialize(request, HealthJson.ContractJson), ct, token);

    public static async Task<HttpResponseMessage> PublishAsync(
        this HttpClient client, string body, CancellationToken ct, string? token = AdminToken, string contentType = "application/json")
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, ApiRoutes.AdminContentWeapons)
        {
            Content = new StringContent(body, Encoding.UTF8, contentType),
        };
        if (token is not null)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await client.SendAsync(message, ct);
    }

    public static async Task<T> ReadAsync<T>(this HttpResponseMessage response, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct);
        var value = JsonSerializer.Deserialize<T>(body, HealthJson.ContractJson);
        Assert.NotNull(value);
        return value;
    }
}
