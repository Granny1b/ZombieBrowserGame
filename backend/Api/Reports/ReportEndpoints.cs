namespace Game.Api.Reports;

/// <summary>Bug reports from players (ADR 041). Thread reports fills it.</summary>
internal static class ReportEndpoints
{
    public static IServiceCollection AddReports(this IServiceCollection services) => services;

    /// <param name="player">Routes behind <see cref="Auth.PlayerFilter"/>, with <see cref="Contracts.Reports.ReportRules.MaxBodyBytes"/> as the limit.</param>
    public static void MapReportEndpoints(this RouteGroupBuilder player)
    {
    }
}
