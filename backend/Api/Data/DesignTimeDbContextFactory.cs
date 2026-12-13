using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Game.Api.Data;

/// <summary>
/// Used only by the dotnet-ef tool ("dotnet ef migrations add ..."). Generating a migration does not
/// connect to a database, so a placeholder connection string is enough. Commands that do connect
/// (e.g. "dotnet ef database update") take the real one from ConnectionStrings__Default when it is set.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var connectionString =
            Environment.GetEnvironmentVariable($"ConnectionStrings__{DatabaseOptions.ConnectionStringName}")
            ?? "Host=localhost;Database=design_time_only";

        var options = new DbContextOptionsBuilder<AppDbContext>();
        DatabaseServiceCollectionExtensions.ConfigureNpgsql(options, connectionString);
        return new AppDbContext(options.Options);
    }
}
