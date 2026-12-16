using Game.Api.GameServers;
using Microsoft.EntityFrameworkCore;

namespace Game.Api.Data;

public static class DatabaseServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="AppDbContext"/> on PostgreSQL. The connection string is read when a context is
    /// created (not at registration time), so it comes only from configuration: environment variable
    /// <c>ConnectionStrings__Default</c> in Docker, or test settings in the integration tests.
    /// </summary>
    public static IServiceCollection AddDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<DatabaseOptions>(configuration.GetSection(DatabaseOptions.SectionName));

        services.AddDbContext<AppDbContext>((serviceProvider, options) =>
        {
            var config = serviceProvider.GetRequiredService<IConfiguration>();
            var connectionString = config.GetConnectionString(DatabaseOptions.ConnectionStringName);
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException(
                    $"Connection string '{DatabaseOptions.ConnectionStringName}' is not configured. " +
                    $"Set the environment variable ConnectionStrings__{DatabaseOptions.ConnectionStringName}.");
            }

            ConfigureNpgsql(options, connectionString);
            options.AddInterceptors(serviceProvider.GetRequiredService<DatabaseWatch>());
        });

        return services;
    }

    /// <summary>Provider settings shared by the app and the design-time factory used by dotnet-ef.</summary>
    internal static void ConfigureNpgsql(DbContextOptionsBuilder options, string connectionString)
    {
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history"))
            .UseSnakeCaseNamingConvention();
    }
}
