using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Game.Api.Tests;

/// <summary>
/// Hosts the real API in memory. Configuration comes only from the settings passed in, layered on top of
/// appsettings.json exactly like environment variables are in Docker.
/// </summary>
/// <param name="settings">The settings.</param>
/// <param name="time">The API's clock; null = the real one.</param>
public sealed class ApiFactory(IReadOnlyDictionary<string, string?> settings, TimeProvider? time = null) : WebApplicationFactory<Program>
{
    public static ApiFactory WithDatabase(string connectionString, bool? migrateOnStartup)
    {
        var settings = new Dictionary<string, string?> { ["ConnectionStrings:Default"] = connectionString };
        if (migrateOnStartup is { } migrate)
        {
            settings["Database:MigrateOnStartup"] = migrate ? "true" : "false";
        }

        return new ApiFactory(settings);
    }

    /// <summary>
    /// A connection string that points at a TCP port on loopback where nothing listens, so connecting fails
    /// fast with "connection refused" (no DNS lookups or network timeouts involved).
    /// </summary>
    public static string UnreachableConnectionString()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        return $"Host=127.0.0.1;Port={port};Database=unreachable;Username=nobody;Password=not-a-secret;Timeout=2";
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration(config => config.AddInMemoryCollection(settings));
        if (time is not null)
        {
            builder.ConfigureTestServices(services => services.Replace(ServiceDescriptor.Singleton(time)));
        }
    }
}
