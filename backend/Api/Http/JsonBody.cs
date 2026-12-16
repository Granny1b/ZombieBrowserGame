using System.Text.Json;
using System.Text.Json.Serialization;

namespace Game.Api.Http;

/// <summary>
/// Reads request bodies inside the handler. Endpoint filters (the token checks) run after parameter binding, so a bound
/// body would be parsed for callers who have no business here.
/// </summary>
internal static class JsonBody
{
    /// <summary>Body limit of the player routes; the largest real one is a name and a password.</summary>
    public const int SmallBytes = 4 * 1024;

    /// <summary>Like every contract: public camelCase fields, so IncludeFields must be on.</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { IncludeFields = true };

    /// <summary>For the journal: a field the API does not know is an error, because dropping it would lose something.</summary>
    public static readonly JsonSerializerOptions Strict =
        new(Options) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    /// <summary>The body, or what is wrong with it.</summary>
    public static async Task<(T? Value, string? Problem)> ReadAsync<T>(
        HttpRequest http, CancellationToken cancellationToken, JsonSerializerOptions? options = null)
        where T : class
    {
        if (!http.HasJsonContentType())
        {
            return (null, "The body must be application/json.");
        }

        try
        {
            var value = await http.ReadFromJsonAsync<T>(options ?? Options, cancellationToken);
            return value is null ? (null, "The body is empty.") : (value, null);
        }
        catch (JsonException)
        {
            // Not the exception's text: it can quote the body, and the body can hold a password.
            return (null, "The body is not valid JSON for this route.");
        }
        catch (InvalidOperationException)
        {
            return (null, "The body must be UTF-8."); // a charset that does not exist
        }
        catch (BadHttpRequestException)
        {
            return (null, "The body could not be read or is too large.");
        }
    }
}
