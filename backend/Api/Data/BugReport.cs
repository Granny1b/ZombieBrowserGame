namespace Game.Api.Data;

/// <summary>A player's bug report (ADR 041). Table <c>bug_reports</c>. Log and picture go after a while, the text stays longer.</summary>
public sealed class BugReport
{
    public const int DeviceMaxLength = 200;
    public const int ContentHashMaxLength = 64;

    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    /// <summary>Without a foreign key: only for looking it up.</summary>
    public Guid? CharacterId { get; set; }

    /// <summary>The run its server had then; null in the menu.</summary>
    public Guid? RunId { get; set; }

    public DateTimeOffset At { get; set; }

    public required string Text { get; set; }

    public string? MapId { get; set; }

    public float X { get; set; }

    public float Y { get; set; }

    public float Z { get; set; }

    public required string Build { get; set; }

    public required string ContentHash { get; set; }

    public required string Device { get; set; }

    public float FramesPerSecond { get; set; }

    public string? Log { get; set; }

    /// <summary>A JPG.</summary>
    public byte[]? Picture { get; set; }
}
