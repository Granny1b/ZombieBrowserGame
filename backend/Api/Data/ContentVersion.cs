namespace Game.Api.Data;

/// <summary>
/// One published version of the content definitions (weapons, items, loot tables, zombies).
/// Table <c>content_versions</c> from roadmap section 9. Rows are immutable once published: insert only. The content
/// itself is in <see cref="ItemDefinition"/>, a full snapshot per version.
/// </summary>
public sealed class ContentVersion
{
    public const int PublishedByMaxLength = 100;
    public const int ContentHashMaxLength = 64;

    public int Id { get; set; }

    /// <summary>When the version was published (stored as <c>timestamptz</c>, always UTC).</summary>
    public DateTimeOffset PublishedAt { get; set; }

    /// <summary>Who published it: a name the tool sends, not authenticated (no accounts before Phase 5).</summary>
    public required string PublishedBy { get; set; }

    /// <summary>Free-text release notes.</summary>
    public string? Notes { get; set; }

    /// <summary>
    /// Hash of the content as computed by the publishing tool. Opaque here: the API stores and compares it, and never
    /// computes it (ADR 005 W14).
    /// </summary>
    public required string ContentHash { get; set; }

    /// <summary>Layout version of the stored DTOs (<see cref="Contracts.Content.ContentSchema.Version"/>).</summary>
    public int SchemaVersion { get; set; }

    /// <summary>The version this one was made from; null for the first publish.</summary>
    public int? BaseVersionId { get; set; }

    /// <summary>The version's content.</summary>
    public List<ItemDefinition> Definitions { get; } = [];
}
