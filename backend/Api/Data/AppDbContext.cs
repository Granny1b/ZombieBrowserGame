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

    public DbSet<ItemDefinition> ItemDefinitions => Set<ItemDefinition>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ContentVersion>(entity =>
        {
            entity.ToTable("content_versions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).UseIdentityAlwaysColumn();
            entity.Property(e => e.PublishedAt).IsRequired();
            entity.Property(e => e.PublishedBy).IsRequired().HasMaxLength(ContentVersion.PublishedByMaxLength);
            entity.Property(e => e.Notes);
            entity.Property(e => e.ContentHash).IsRequired().HasMaxLength(ContentVersion.ContentHashMaxLength);
            entity.HasOne<ContentVersion>()
                .WithMany()
                .HasForeignKey(e => e.BaseVersionId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(e => e.Definitions)
                .WithOne()
                .HasForeignKey(e => e.ContentVersionId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ItemDefinition>(entity =>
        {
            entity.ToTable("item_definitions");
            entity.HasKey(e => new { e.ContentVersionId, e.DefinitionId });
            entity.Property(e => e.DefinitionId).HasMaxLength(ItemDefinition.DefinitionIdMaxLength);
            entity.Property(e => e.Type).IsRequired().HasMaxLength(ItemDefinition.TypeMaxLength);
            entity.Property(e => e.Data).IsRequired().HasColumnType("jsonb");
        });
    }
}
