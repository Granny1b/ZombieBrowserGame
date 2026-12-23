namespace Game.Api.Ops;

/// <summary>How long the API's answers take, per route, for the dashboard (ADR 036). Thread server-ops fills it.</summary>
internal static class RequestTimes
{
    /// <summary>Before every route, so it sees each answer once.</summary>
    public static void UseRequestTimes(this WebApplication app)
    {
    }
}
