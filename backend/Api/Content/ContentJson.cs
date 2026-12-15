using System.Text.Json;
using System.Text.Json.Serialization;

namespace Game.Api.Content;

/// <summary>JSON settings for content. Like every contract: public camelCase fields, so IncludeFields must be on.</summary>
internal static class ContentJson
{
    /// <summary>For the stored definitions (<see cref="Data.ItemDefinition.Data"/>).</summary>
    public static readonly JsonSerializerOptions Stored = new(JsonSerializerDefaults.Web) { IncludeFields = true };

    /// <summary>
    /// For the publish body. An unknown field is an error: it would be dropped without a word, and the stored version
    /// could then no longer rebuild its own hash (a newer tool against an older API, or a typo).
    /// </summary>
    public static readonly JsonSerializerOptions Publish = new(Stored) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
}
