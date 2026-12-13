using System.Text.Json;
using Game.Contracts.Health;

namespace Game.Api.Tests;

internal static class HealthJson
{
    // Same setting the API uses: the contracts are public fields, not properties.
    public static readonly JsonSerializerOptions ContractJson = new(JsonSerializerDefaults.Web) { IncludeFields = true };

    public static async Task<HealthResponse> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var health = JsonSerializer.Deserialize<HealthResponse>(body, ContractJson);
        Assert.NotNull(health);
        return health;
    }
}
