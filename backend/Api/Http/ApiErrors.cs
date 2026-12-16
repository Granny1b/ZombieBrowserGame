using System.Globalization;
using Game.Contracts.Common;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Game.Api.Http;

/// <summary>Error answers of the ADR 010 routes, all with an <see cref="ApiErrorResponse"/>.</summary>
internal static class ApiErrors
{
    public static JsonHttpResult<ApiErrorResponse> Result(int statusCode, string code, string error) =>
        TypedResults.Json(new ApiErrorResponse { code = code, error = error }, statusCode: statusCode);

    public static JsonHttpResult<ApiErrorResponse> Invalid(string error) =>
        Result(StatusCodes.Status400BadRequest, ApiErrorCodes.InvalidRequest, error);

    public static JsonHttpResult<ApiErrorResponse> Conflict(string code, string error) =>
        Result(StatusCodes.Status409Conflict, code, error);

    public static JsonHttpResult<ApiErrorResponse> UnknownCharacter() =>
        Result(StatusCodes.Status404NotFound, ApiErrorCodes.UnknownCharacter, "There is no such character on this account.");

    public static JsonHttpResult<ApiErrorResponse> InWorld() =>
        Conflict(ApiErrorCodes.InWorld, "A character of this account is in the world.");

    public static JsonHttpResult<ApiErrorResponse> Banned() =>
        Result(StatusCodes.Status403Forbidden, ApiErrorCodes.Banned, "This account is banned.");

    /// <summary>The answer of every rate limit. <paramref name="retryAfter"/> goes in the Retry-After header.</summary>
    public static JsonHttpResult<ApiErrorResponse> TooMany(HttpContext http, TimeSpan retryAfter)
    {
        var seconds = (int)Math.Ceiling(Math.Max(1, retryAfter.TotalSeconds));
        http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        return Result(StatusCodes.Status429TooManyRequests, ApiErrorCodes.TooManyRequests, "Too many requests; try again later.");
    }
}
