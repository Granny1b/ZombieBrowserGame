using Microsoft.EntityFrameworkCore;

namespace Game.Api.Data;

/// <summary>
/// The API's only database context. Table and column names are snake_case
/// (EFCore.NamingConventions, configured in <see cref="DatabaseServiceCollectionExtensions"/>).
/// Schema changes go through EF Core migrations in backend/Api/Migrations, never by hand.
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<ContentVersion> ContentVersions => Set<ContentVersion>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ContentVersion>(entity =>
        {
            entity.ToTable("content_versions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).UseIdentityAlwaysColumn();
            entity.Property(e => e.PublishedAt).IsRequired();
            entity.Property(e => e.PublishedBy).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Notes);
        });
    }
}
