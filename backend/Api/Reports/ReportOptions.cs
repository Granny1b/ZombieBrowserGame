using System.ComponentModel.DataAnnotations;

namespace Game.Api.Reports;

/// <summary>Settings from the "Reports" section (ADR 041): how many reports a player may send and how long what is kept.</summary>
internal sealed class ReportOptions
{
    public const string SectionName = "Reports";

    /// <summary>Per account.</summary>
    [Range(1, 1000)]
    public int PerTenMinutes { get; set; } = 3;

    /// <summary>Per account.</summary>
    [Range(1, 10000)]
    public int PerDay { get; set; } = 10;

    /// <summary>After this many days the picture and the log of a report go.</summary>
    [Range(1, 3650)]
    public int PictureDays { get; set; } = 30;

    /// <summary>After this many days the whole report goes.</summary>
    [Range(1, 3650)]
    public int TextDays { get; set; } = 365;

    /// <summary>Only the newest pictures are kept: at most 250 KB each.</summary>
    [Range(0, 100000)]
    public int MaxPictures { get; set; } = 300;

    /// <summary>Only the newest logs are kept: at most 40 KB each. Holds the disk when many accounts send at once.</summary>
    [Range(0, 100000)]
    public int MaxLogs { get; set; } = 2000;

    /// <summary>Only the newest reports are kept at all.</summary>
    [Range(1, 10000000)]
    public int MaxReports { get; set; } = 20000;
}
