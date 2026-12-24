using Game.Api.Auth;
using Game.Api.Http;
using Game.Contracts.Api;
using Game.Contracts.Reports;

namespace Game.Api.Reports;

/// <summary>Bug reports from players (ADR 041): one route that only takes. Reading them is the dashboard's (<see cref="Ops.OpsReader"/>).</summary>
internal static class ReportEndpoints
{
    public static IServiceCollection AddReports(this IServiceCollection services)
    {
        services.AddOptions<ReportOptions>().BindConfiguration(ReportOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        services.AddScoped<ReportService>();
        services.AddSingleton<ReportCleanup>();
        services.AddHostedService(provider => provider.GetRequiredService<ReportCleanup>());
        return services;
    }

    /// <param name="player">Routes behind <see cref="Auth.PlayerFilter"/>, with <see cref="Contracts.Reports.ReportRules.MaxBodyBytes"/> as the limit.</param>
    public static void MapReportEndpoints(this RouteGroupBuilder player) =>
        player.MapPost(ApiRouteGroupExtensions.RelativeToPrefix(ApiRoutes.Reports), StoreAsync).WithName("Report");

    private static async Task<IResult> StoreAsync(HttpContext http, ReportService reports, RateLimits limits, CancellationToken cancellationToken)
    {
        var accountId = PlayerFilter.PlayerOf(http).AccountId;
        // Before the body: half a megabyte is read for every try, also for one that is refused afterwards.
        // The account first: one that is stopped there does not use up what others at its address may send.
        if ((RateLimits.Check(limits.ReportTry, accountId.ToString(), http)
            ?? RateLimits.Check(limits.ReportAddress, ClientAddress.KeyOf(http), http)) is { } tooMany)
        {
            return tooMany;
        }

        var (request, problem) = await JsonBody.ReadAsync<ReportRequest>(http.Request, cancellationToken);
        if (request is null)
        {
            return ApiErrors.Invalid(problem!);
        }

        var outcome = await reports.StoreAsync(accountId, request, cancellationToken);
        return outcome switch
        {
            { Id: { } id } => TypedResults.Json(new ReportResponse { id = id.ToString() }, statusCode: StatusCodes.Status201Created),
            { Wait: { } wait } => ApiErrors.TooMany(http, wait),
            _ => ApiErrors.Invalid(outcome.Problem!),
        };
    }
}
