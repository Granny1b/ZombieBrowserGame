namespace Game.Contracts.Health
{
    /// <summary>
    /// Allowed values of <see cref="HealthResponse.status"/>. Strings (not an enum) so the JSON is
    /// readable and identical in every serializer (JsonUtility writes enums as numbers).
    /// </summary>
    public static class HealthStatus
    {
        /// <summary>The service and all its dependencies are working.</summary>
        public const string Ok = "ok";

        /// <summary>The service answers, but a dependency (e.g. the database) is unreachable.</summary>
        public const string Degraded = "degraded";
    }
}
