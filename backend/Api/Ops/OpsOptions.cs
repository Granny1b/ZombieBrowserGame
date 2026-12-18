using System.ComponentModel.DataAnnotations;

namespace Game.Api.Ops;

/// <summary>
/// Settings of the developer dashboard's phase 2 (ADR 022 D6 to D8), section <c>Ops</c>. Checked when the API starts: a
/// value out of range stops it with the reason, instead of a broken alert loop a minute later. The key is in
/// <see cref="Game.Api.Auth.AuthOptions.OpsToken"/>.
/// </summary>
public sealed class OpsOptions
{
    public const string SectionName = "Ops";

    /// <summary>
    /// The folder the server's snapshot script writes to (<c>host.json</c>, <c>restore-test.json</c>), mounted read-only.
    /// Empty = there is no snapshot, and the dashboard says so.
    /// </summary>
    public string HostDir { get; set; } = "";

    /// <summary>
    /// Where alerts go: an https URL that takes a POST (a Discord or Slack webhook, an ntfy topic). Empty = alerts are only
    /// shown on the dashboard. A secret: whoever has it can post there. Never logged.
    /// </summary>
    public string AlertWebhookUrl { get; set; } = "";

    /// <summary><c>text</c> (plain text body, for ntfy), <c>discord</c> (<c>{"content":…}</c>) or <c>slack</c> (<c>{"text":…}</c>).</summary>
    public string AlertWebhookFormat { get; set; } = "text";

    /// <summary>How often the alerts are checked and, when they changed, sent.</summary>
    [Range(15, 3600)]
    public int AlertIntervalSeconds { get; set; } = 60;

    /// <summary>A problem is sent once it is there in this many checks in a row, and as ended once it is gone in as many.</summary>
    [Range(1, 60)]
    public int AlertConfirmRounds { get; set; } = 2;

    /// <summary>The newest backup may be this old (the nightly one runs every 24 h).</summary>
    [Range(1, 1440)]
    public int BackupMaxAgeHours { get; set; } = 26;

    /// <summary>The last restore test may be this old (it runs weekly).</summary>
    [Range(1, 366)]
    public int RestoreTestMaxAgeDays { get; set; } = 8;

    /// <summary>A disk with less free space than this is a problem.</summary>
    [Range(0, 100)]
    public int DiskFreeMinPercent { get; set; } = 15;

    /// <summary>Memory available below this is a warning.</summary>
    [Range(0, 100)]
    public int MemoryFreeMinPercent { get; set; } = 10;

    /// <summary>The snapshot is written every minute: older than this means the script stopped.</summary>
    [Range(60, 86400)]
    public int SnapshotMaxAgeSeconds { get; set; } = 300;

    /// <summary>A running game server writes a stats line every few seconds: none for this long is a warning.</summary>
    [Range(10, 86400)]
    public int StatsMaxAgeSeconds { get; set; } = 180;

    /// <summary>A game server runs 30 ticks a second; fewer than this means it cannot keep up.</summary>
    [Range(0, 1000)]
    public int MinTicksPerSecond { get; set; } = 25;
}
