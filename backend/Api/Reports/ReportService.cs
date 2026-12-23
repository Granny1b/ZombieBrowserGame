using Game.Api.Data;
using Game.Contracts.Reports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Game.Api.Reports;

/// <summary>What came of a report: its id, or how long to wait, or what is wrong with it.</summary>
internal readonly record struct ReportOutcome(Guid? Id, TimeSpan? Wait, string? Problem);

/// <summary>
/// Stores bug reports and lets old ones go (ADR 041). Nothing a client says is believed: every text is cleaned and cut, the
/// character must be the account's own, the run comes from where the API knows the account to be, the picture is checked.
/// </summary>
internal sealed class ReportService(AppDbContext db, TimeProvider time, IOptionsMonitor<ReportOptions> options)
{
    /// <summary>Longest base64 text of a picture of <see cref="ReportRules.MaxPictureBytes"/>.</summary>
    private const int MaxPictureText = (ReportRules.MaxPictureBytes + 2) / 3 * 4;

    private const float FarthestPlace = 100_000f;

    /// <summary>So many of an account's own are only let go by the rule for all; what it has above that goes first.</summary>
    internal const int PicturesPerAccount = 3;

    internal const int LogsPerAccount = 10;

    public async Task<ReportOutcome> StoreAsync(Guid accountId, ReportRequest request, CancellationToken ct)
    {
        if (Problem(request) is { } problem)
        {
            return new ReportOutcome(null, null, problem);
        }

        var text = Clean(request.text, ReportRules.MaxTextLength, lines: true);
        if (text.Length == 0)
        {
            return new ReportOutcome(null, null, "Say what is wrong in a sentence.");
        }

        byte[]? picture = null;
        if (!string.IsNullOrEmpty(request.picture))
        {
            var bytes = new byte[ReportRules.MaxPictureBytes];
            if (!Convert.TryFromBase64String(request.picture, bytes, out var length)
                || (picture = JpegPicture.Read(bytes.AsSpan(0, length))) is null)
            {
                return new ReportOutcome(null, null, "The picture is not a JPG of at most 1280 x 720.");
            }
        }

        // The game makes the id, so a report whose answer got lost and that is sent again is still one report.
        var sentId = Guid.TryParse(request.id, out var given) && given != Guid.Empty ? given : Guid.NewGuid();
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // One report of an account at a time: two at once would both count the reports before them.
            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({"reports of " + accountId}, 0))", ct);
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"report " + sentId}, 0))", ct);
            var writer = await db.BugReports.Where(r => r.Id == sentId).Select(r => (Guid?)r.AccountId).FirstOrDefaultAsync(ct);
            if (writer == accountId)
            {
                return new ReportOutcome(sentId, null, null);
            }

            var now = time.GetUtcNow();
            if (await WaitAsync(accountId, now, ct) is { } wait)
            {
                return new ReportOutcome(null, wait, null);
            }

            var report = new BugReport
            {
                Id = writer is null ? sentId : Guid.NewGuid(), // somebody else's id says nothing
                AccountId = accountId,
                CharacterId = await OwnCharacterAsync(accountId, request.characterId, ct),
                RunId = await RunAsync(accountId, request.serverId, ct),
                At = now,
                Text = text,
                MapId = Clean(request.mapId, Character.MapIdMaxLength) is { Length: > 0 } map ? map : null,
                X = Place(request.x),
                Y = Place(request.y),
                Z = Place(request.z),
                Build = Clean(request.build, GameServerRun.BuildMaxLength),
                ContentHash = Hash(request.contentHash),
                Device = Clean(request.device, BugReport.DeviceMaxLength),
                FramesPerSecond = float.IsFinite(request.framesPerSecond) ? Math.Clamp(request.framesPerSecond, 0f, 1000f) : 0f,
                Log = CleanLog(request.log) is { Length: > 0 } log ? log : null,
                Picture = picture,
            };
            db.BugReports.Add(report);
            await db.SaveChangesAsync(ct);
            await KeepNewestAsync(ct);
            await transaction.CommitAsync(ct);
            return new ReportOutcome(report.Id, null, null);
        });
    }

    /// <summary>Lets go of what is too old or too much. Returns how many reports changed or went.</summary>
    public async Task<int> CleanUpAsync(CancellationToken ct)
    {
        var limits = options.CurrentValue;
        var now = time.GetUtcNow();
        var changed = await db.BugReports.Where(r => r.At < now.AddDays(-limits.TextDays)).ExecuteDeleteAsync(ct);
        var old = now.AddDays(-limits.PictureDays);
        changed += await db.BugReports
            .Where(r => r.At < old && (r.Picture != null || r.Log != null))
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.Picture, (byte[]?)null).SetProperty(r => r.Log, (string?)null), ct);
        return changed + await KeepNewestAsync(ct);
    }

    /// <summary>Only so many reports, pictures and logs, however many accounts send. Also after every new report.</summary>
    private async Task<int> KeepNewestAsync(CancellationToken ct)
    {
        var limits = options.CurrentValue;
        var old = db.BugReports.OrderByDescending(r => r.At).ThenByDescending(r => r.Id).Skip(limits.MaxReports).Select(r => r.Id);
        var changed = await db.BugReports.Where(r => old.Contains(r.Id)).ExecuteDeleteAsync(ct);
        changed += await LetGoAsync(
            db.BugReports.Where(r => r.Picture != null), limits.MaxPictures, PicturesPerAccount,
            some => some.ExecuteUpdateAsync(set => set.SetProperty(r => r.Picture, (byte[]?)null), ct), ct);
        return changed + await LetGoAsync(
            db.BugReports.Where(r => r.Log != null), limits.MaxLogs, LogsPerAccount,
            some => some.ExecuteUpdateAsync(set => set.SetProperty(r => r.Log, (string?)null), ct), ct);
    }

    /// <summary>
    /// When there are more than <paramref name="most"/>: first the oldest of those that an account has beyond its newest
    /// <paramref name="perAccount"/>, so one who sends many pushes out only its own; then the oldest of all.
    /// </summary>
    private async Task<int> LetGoAsync(
        IQueryable<BugReport> having, int most, int perAccount, Func<IQueryable<BugReport>, Task<int>> letGo, CancellationToken ct)
    {
        var tooMany = await having.CountAsync(ct) - most;
        if (tooMany <= 0)
        {
            return 0;
        }

        var beyond = having
            .Where(r => having.Count(o => o.AccountId == r.AccountId && (o.At > r.At || (o.At == r.At && o.Id > r.Id))) >= perAccount)
            .OrderBy(r => r.At).ThenBy(r => r.Id).Take(tooMany).Select(r => r.Id);
        var changed = await letGo(db.BugReports.Where(r => beyond.Contains(r.Id)));
        if (changed == tooMany)
        {
            return changed;
        }

        var oldest = having.OrderByDescending(r => r.At).ThenByDescending(r => r.Id).Skip(most).Select(r => r.Id);
        return changed + await letGo(db.BugReports.Where(r => oldest.Contains(r.Id)));
    }

    private static string? Problem(ReportRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.text) || request.text.Length > ReportRules.MaxTextLength)
        {
            return $"text must have 1 to {ReportRules.MaxTextLength} characters.";
        }

        if (request.log?.Length > ReportRules.MaxLogLength)
        {
            return $"log must have at most {ReportRules.MaxLogLength} characters.";
        }

        return request.picture?.Length > MaxPictureText ? $"The picture must have at most {ReportRules.MaxPictureBytes} bytes." : null;
    }

    /// <summary>
    /// How long this account has to wait, or null. Counted in the database, so a restart of the API gives nobody more.
    /// </summary>
    private async Task<TimeSpan?> WaitAsync(Guid accountId, DateTimeOffset now, CancellationToken ct)
    {
        var limits = options.CurrentValue;
        var day = TimeSpan.FromDays(1);
        var moment = TimeSpan.FromMinutes(10);
        var dayAgo = now - day;
        var sent = await db.BugReports.AsNoTracking()
            .Where(r => r.AccountId == accountId && r.At > dayAgo)
            .OrderByDescending(r => r.At)
            .Select(r => r.At)
            .Take(limits.PerDay)
            .ToListAsync(ct);
        if (sent.Count >= limits.PerDay)
        {
            return sent[^1] + day - now;
        }

        return sent.Count >= limits.PerTenMinutes && sent[limits.PerTenMinutes - 1] > now - moment
            ? sent[limits.PerTenMinutes - 1] + moment - now
            : null;
    }

    private async Task<Guid?> OwnCharacterAsync(Guid accountId, string? id, CancellationToken ct) =>
        Guid.TryParse(id, out var characterId)
        && await db.Characters.AnyAsync(c => c.Id == characterId && c.AccountId == accountId, ct)
            ? characterId
            : null;

    /// <summary>The run the account is in now, if it is on the server that the client names.</summary>
    private async Task<Guid?> RunAsync(Guid accountId, string? serverId, CancellationToken ct) =>
        string.IsNullOrEmpty(serverId)
            ? null
            : await (
                from session in db.WorldSessions
                join run in db.GameServerRuns on session.RunId equals run.Id
                where session.AccountId == accountId && session.EndedAt == null && run.ServerId == serverId
                select (Guid?)run.Id).FirstOrDefaultAsync(ct);

    private static float Place(float metres) => float.IsFinite(metres) ? Math.Clamp(metres, -FarthestPlace, FarthestPlace) : 0f;

    /// <summary>A hash looks like a secret to the cleaner. So here only its own signs count.</summary>
    private static string Hash(string? text) =>
        text is { Length: > 0 and <= BugReport.ContentHashMaxLength } && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? text : "";

    /// <summary>Cleaned (<see cref="ReportCleaner"/>), without control characters, at most <paramref name="most"/> characters.</summary>
    internal static string Clean(string? text, int most, bool lines = false)
    {
        var clean = Plain(ReportCleaner.Clean(Plain(text, lines)), lines).Trim();
        return clean.Length <= most ? clean : clean[..(char.IsHighSurrogate(clean[most - 1]) ? most - 1 : most)];
    }

    /// <summary>Like <see cref="Clean"/>, but what is too much goes at the beginning: the end of a log is the news.</summary>
    internal static string CleanLog(string? text)
    {
        var clean = ReportCleaner.Clean(Plain(text, lines: true)).Trim();
        if (clean.Length <= ReportRules.MaxLogLength)
        {
            return clean;
        }

        var from = clean.Length - ReportRules.MaxLogLength;
        return clean[(char.IsLowSurrogate(clean[from]) ? from + 1 : from)..];
    }

    /// <summary>Without control characters (PostgreSQL takes no zero character) and halves of characters.</summary>
    private static string Plain(string? text, bool lines) =>
        string.IsNullOrEmpty(text)
            ? ""
            : string.Concat(text.EnumerateRunes().Where(r =>
                r.Value == '\n' ? lines : r.Value == '\t' || (!System.Text.Rune.IsControl(r) && r.Value != 0xFFFD && !IsDirection(r.Value))));

    /// <summary>Signs that turn the direction of a text around: they can make a line on the dashboard read differently than it is.</summary>
    private static bool IsDirection(int c) => c is (>= 0x202A and <= 0x202E) or (>= 0x2066 and <= 0x2069) or 0x200E or 0x200F or 0x061C;
}

/// <summary>Runs <see cref="ReportService.CleanUpAsync"/> once an hour: old pictures go without anybody asking (ADR 041).</summary>
internal sealed partial class ReportCleanup(IServiceScopeFactory scopes, TimeProvider time, ILogger<ReportCleanup> log) : BackgroundService
{
    public static readonly TimeSpan First = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(First, time, stoppingToken);
            while (true)
            {
                await RoundAsync(stoppingToken);
                await Task.Delay(Every, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // stopping
        }
    }

    /// <summary>One round. Never throws because of the database: an exception here would stop the whole API.</summary>
    internal async Task RoundAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var changed = await scope.ServiceProvider.GetRequiredService<ReportService>().CleanUpAsync(ct);
            if (changed > 0)
            {
                LogCleaned(log, changed);
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            LogFailed(log, e.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Bug reports: {Count} pictures, logs or old reports let go")]
    private static partial void LogCleaned(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Bug reports could not be cleaned up ({Error}); tried again in an hour")]
    private static partial void LogFailed(ILogger logger, string error);
}
