using System;

namespace Game.Contracts.Health
{
    /// <summary>
    /// Response of <c>GET</c> <see cref="Api.ApiRoutes.Health"/>.
    /// <para>
    /// Serialization scheme (see README.md): public camelCase fields on a [Serializable] class, so
    /// Unity JsonUtility, Newtonsoft and System.Text.Json (with <c>IncludeFields = true</c>) all
    /// produce and accept the same JSON:
    /// <c>{"status":"ok","service":"api","version":"0.1.0","database":true,"serverTimeUtc":"2026-12-13T10:15:30.1234567Z"}</c>
    /// </para>
    /// </summary>
    [Serializable]
    public class HealthResponse
    {
        /// <summary><see cref="HealthStatus.Ok"/> or <see cref="HealthStatus.Degraded"/>.</summary>
        public string status;

        /// <summary>Name of the answering service, e.g. "api".</summary>
        public string service;

        /// <summary>Version of the answering service (assembly informational version).</summary>
        public string version;

        /// <summary>True when the service could reach PostgreSQL while answering this request.</summary>
        public bool database;

        /// <summary>
        /// Server clock in UTC as an ISO-8601 string (<see cref="Common.ContractFormats.DateTimeUtc"/>).
        /// A string rather than DateTime because JsonUtility cannot serialize DateTime.
        /// </summary>
        public string serverTimeUtc;
    }
}
