namespace Game.Api.Data;

/// <summary>
/// One published version of the content definitions (weapons, items, loot tables, zombies).
/// Table <c>content_versions</c> from roadmap section 9. Rows are immutable once published.
/// </summary>
public sealed class ContentVersion
{
    public int Id { get; set; }

    /// <summary>When the version was published (stored as <c>timestamptz</c>, always UTC).</summary>
    public DateTimeOffset PublishedAt { get; set; }

    /// <summary>Who published it (account name or tool identifier).</summary>
    public required string PublishedBy { get; set; }

    /// <summary>Free-text release notes.</summary>
    public string? Notes { get; set; }
}
