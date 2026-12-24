using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace Game.Api.Http;

/// <summary>Settings from the "RateLimits" section: how often one caller may do something.</summary>
public sealed class RateLimitOptions
{
    public const string SectionName = "RateLimits";

    /// <summary>New accounts per address per hour.</summary>
    public int RegisterPerHour { get; set; } = 10;

    /// <summary>Invite codes tried per address per hour, right or wrong (ADR 036).</summary>
    public int InvitePerHour { get; set; } = 30;

    /// <summary>Log-in attempts per address per minute.</summary>
    public int LoginPerMinute { get; set; } = 20;

    /// <summary>Log-in attempts per account name and address per quarter of an hour.</summary>
    public int LoginPerNameAndAddressPerQuarter { get; set; } = 30;

    /// <summary>
    /// Log-in attempts per account name per quarter of an hour, from everywhere together. Much higher than the one above, so
    /// that one person cannot keep a player out by trying wrong passwords.
    /// </summary>
    public int LoginPerNamePerQuarter { get; set; } = 300;

    /// <summary>Token refreshes per address per minute.</summary>
    public int RefreshPerMinute { get; set; } = 60;

    /// <summary>All other player requests, per account per minute.</summary>
    public int PlayerPerMinute { get; set; } = 240;

    /// <summary>Friend requests per account per minute, also those for names that nobody has.</summary>
    public int FriendRequestPerMinute { get; set; } = 20;

    /// <summary>
    /// Bug reports sent per account per ten minutes, also refused ones (ADR 041). How many are stored is counted in the
    /// database (<c>Reports:PerTenMinutes</c>, <c>Reports:PerDay</c>); this keeps large bodies away before they are read.
    /// </summary>
    public int ReportTriesPerTenMinutes { get; set; } = 10;

    /// <summary>Bug reports sent per address per day, from all its accounts together, also refused ones (ADR 041).</summary>
    public int ReportsPerAddressPerDay { get; set; } = 20;
}

/// <summary>The counters, in memory: one API process, and they start at zero with it (ADR 010 P2).</summary>
internal sealed class RateLimits : IDisposable
{
    public RateLimits(IOptions<RateLimitOptions> options)
    {
        var limits = options.Value;
        Register = PerKey(limits.RegisterPerHour, TimeSpan.FromHours(1));
        Invite = PerKey(limits.InvitePerHour, TimeSpan.FromHours(1));
        Login = PerKey(limits.LoginPerMinute, TimeSpan.FromMinutes(1));
        LoginNameAndAddress = PerKey(limits.LoginPerNameAndAddressPerQuarter, TimeSpan.FromMinutes(15));
        LoginName = PerKey(limits.LoginPerNamePerQuarter, TimeSpan.FromMinutes(15));
        Refresh = PerKey(limits.RefreshPerMinute, TimeSpan.FromMinutes(1));
        Player = PerKey(limits.PlayerPerMinute, TimeSpan.FromMinutes(1));
        FriendRequest = PerKey(limits.FriendRequestPerMinute, TimeSpan.FromMinutes(1));
        ReportTry = PerKey(limits.ReportTriesPerTenMinutes, TimeSpan.FromMinutes(10));
        ReportAddress = PerKey(limits.ReportsPerAddressPerDay, TimeSpan.FromDays(1));
    }

    public PartitionedRateLimiter<string> Register { get; }

    public PartitionedRateLimiter<string> Invite { get; }

    public PartitionedRateLimiter<string> Login { get; }

    public PartitionedRateLimiter<string> LoginNameAndAddress { get; }

    public PartitionedRateLimiter<string> LoginName { get; }

    public PartitionedRateLimiter<string> Refresh { get; }

    public PartitionedRateLimiter<string> Player { get; }

    public PartitionedRateLimiter<string> FriendRequest { get; }

    public PartitionedRateLimiter<string> ReportTry { get; }

    public PartitionedRateLimiter<string> ReportAddress { get; }

    /// <summary>Counts one request. Null = go on, else the 429 to answer with.</summary>
    public static IResult? Check(PartitionedRateLimiter<string> limiter, string key, HttpContext http)
    {
        using var lease = limiter.AttemptAcquire(key);
        if (lease.IsAcquired)
        {
            return null;
        }

        return ApiErrors.TooMany(http, lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : TimeSpan.FromMinutes(1));
    }

    public void Dispose()
    {
        Register.Dispose();
        Invite.Dispose();
        Login.Dispose();
        LoginNameAndAddress.Dispose();
        LoginName.Dispose();
        Refresh.Dispose();
        Player.Dispose();
        FriendRequest.Dispose();
        ReportTry.Dispose();
        ReportAddress.Dispose();
    }

    private static PartitionedRateLimiter<string> PerKey(int permits, TimeSpan window) =>
        PartitionedRateLimiter.Create<string, string>(key => RateLimitPartition.GetFixedWindowLimiter(
            key, _ => new FixedWindowRateLimiterOptions { PermitLimit = Math.Max(1, permits), Window = window }));
}
