using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.Options;

namespace Game.Api.Ops;

/// <summary>
/// Sends the alerts to <see cref="OpsOptions.AlertWebhookUrl"/> (ADR 022 D7): once when a problem starts and once when it
/// ends, checked every <see cref="OpsOptions.AlertIntervalSeconds"/>. A problem must be there (or gone) in
/// <see cref="OpsOptions.AlertConfirmRounds"/> checks in a row before it is sent, so a value that hovers at a limit does
/// not flood the channel. A refusal and a crash are events: sent when they happen, never as ended. Does nothing while the URL
/// is empty. Only the titles leave the machine, never a player's name.
/// </summary>
/// <remarks>
/// What was sent is kept in memory (the API is one process): after a restart the problems that are still there are sent
/// once more. When the API itself is down nothing is sent; that needs a check from outside (ADR 022, Consequences).
/// </remarks>
internal sealed partial class OpsAlertSender(
    IServiceScopeFactory scopes,
    IHttpClientFactory clients,
    IOptionsMonitor<OpsOptions> options,
    TimeProvider time,
    ILogger<OpsAlertSender> log) : BackgroundService
{
    public const string ClientName = "ops-alerts";
    public const int MaxLines = 15;
    public const int MaxChars = 1900; // Discord takes 2000

    /// <summary>The first check waits a minute after the start, so a restart of the whole stack does not alert.</summary>
    public static readonly TimeSpan FirstCheckAfter = TimeSpan.FromSeconds(60);

    private readonly Dictionary<string, OpsAlert> _sent = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _seen = new(StringComparer.Ordinal); // rounds in a row a new one was there
    private readonly Dictionary<string, int> _gone = new(StringComparer.Ordinal); // rounds in a row a sent one was gone
    private bool _warnedAboutUrl;

    /// <summary>The problems the webhook has been told about and not yet told have ended.</summary>
    public IReadOnlyCollection<string> Open => _sent.Keys;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(FirstCheckAfter, time, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                var wait = TimeSpan.FromSeconds(60);
                try
                {
                    wait = TimeSpan.FromSeconds(Math.Clamp(options.CurrentValue.AlertIntervalSeconds, 15, 3600));
                    if (!string.IsNullOrWhiteSpace(options.CurrentValue.AlertWebhookUrl))
                    {
                        await CheckAsync(stoppingToken);
                    }
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    // Never take the API down: an exception that escapes a background service stops the whole host.
                    LogRoundFailed(log, e.GetType().Name);
                }

                await Task.Delay(wait, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // stopping
        }
    }

    /// <summary>One round: read the alerts of now and send what changed.</summary>
    internal async Task CheckAsync(CancellationToken ct)
    {
        OpsAlertRound round;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            round = await scope.ServiceProvider.GetRequiredService<OpsAlertSource>().CurrentAsync(ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Not the database (the source turns that into an alert of its own): the rules or the files themselves failed.
            // Nothing can be judged, so everything sent stays open, and this says so.
            LogReadFailed(log, e.GetType().Name);
            round = new OpsAlertRound(
                [new OpsAlert(BrokenKey, OpsAlertLevels.Critical, "The API cannot work out its alerts", null, "#/server")],
                [""]);
        }

        await SendChangesAsync(round.Alerts, ct, round.Unjudged);
    }

    public const string BrokenKey = "alerts-broken";

    /// <summary>
    /// One round: counts what is new and what is gone, and sends what was so for <see cref="OpsOptions.AlertConfirmRounds"/>
    /// rounds. False = it was not sent; it is tried again next round.
    /// </summary>
    internal async Task<bool> SendChangesAsync(
        IReadOnlyList<OpsAlert> current, CancellationToken ct, IReadOnlyList<string>? unjudged = null)
    {
        var rounds = Math.Clamp(options.CurrentValue.AlertConfirmRounds, 1, 60);
        var now = current.Where(a => a.Level != OpsAlertLevels.Info).GroupBy(a => a.Key).Select(g => g.First()).ToList();
        if (unjudged is { Count: > 0 })
        {
            // What could not be looked at this time is as it was: a sent alert under such a key stays open.
            var there = now.Select(a => a.Key).ToHashSet(StringComparer.Ordinal);
            now.AddRange(_sent.Values.Where(a => !there.Contains(a.Key) && unjudged.Any(p => a.Key.StartsWith(p, StringComparison.Ordinal))));
        }

        var keys = now.Select(a => a.Key).ToHashSet(StringComparer.Ordinal);

        foreach (var key in _seen.Keys.Where(k => !keys.Contains(k)).ToList())
        {
            _seen.Remove(key); // back before it was confirmed: never sent
        }

        foreach (var key in _gone.Keys.Where(keys.Contains).ToList())
        {
            _gone.Remove(key); // there again before its end was confirmed
        }

        var started = new List<OpsAlert>();
        foreach (var alert in now.Where(a => !_sent.ContainsKey(a.Key)))
        {
            _seen[alert.Key] = _seen.GetValueOrDefault(alert.Key) + 1;
            if (_seen[alert.Key] >= rounds)
            {
                started.Add(alert);
            }
        }

        var ended = new List<OpsAlert>();
        foreach (var alert in _sent.Values.Where(a => !keys.Contains(a.Key)).OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            _gone[alert.Key] = _gone.GetValueOrDefault(alert.Key) + 1;
            if (_gone[alert.Key] >= rounds)
            {
                ended.Add(alert);
            }
        }

        // An event is no state: it leaves the list after a day, but nothing about it ended.
        var told = ended.Where(a => !IsEvent(a.Key)).ToList();
        if (started.Count == 0 && told.Count == 0)
        {
            Forget(ended);
            return true;
        }

        if (!await PostAsync(Message(started, told), ct))
        {
            return false;
        }

        foreach (var alert in started)
        {
            _sent[alert.Key] = alert;
            _seen.Remove(alert.Key);
        }

        Forget(ended);
        return true;
    }

    private static bool IsEvent(string key) => OpsAlertRules.EventKeys.Any(e => key.StartsWith(e, StringComparison.Ordinal));

    private void Forget(List<OpsAlert> ended)
    {
        foreach (var alert in ended)
        {
            _sent.Remove(alert.Key);
            _gone.Remove(alert.Key);
        }
    }

    internal static string Message(IReadOnlyList<OpsAlert> started, IReadOnlyList<OpsAlert> ended)
    {
        var head = (started.Count, ended.Count) switch
        {
            (> 0, > 0) => $"{started.Count} new {Problems(started.Count)}, {ended.Count} ended",
            (> 0, _) => $"{started.Count} new {Problems(started.Count)}",
            _ => $"{ended.Count} {Problems(ended.Count)} ended",
        };
        var lines = started.Select(a => (a.Level == OpsAlertLevels.Critical ? "[critical] " : "[warning] ") + a.Title)
            .Concat(ended.Select(a => "[ended] " + a.Title))
            .ToList();
        var text = new StringBuilder("ZombieGrandZ: ").Append(head);
        foreach (var line in lines.Take(MaxLines))
        {
            text.Append('\n').Append(line);
        }

        if (lines.Count > MaxLines)
        {
            text.Append("\n... and ").Append(lines.Count - MaxLines).Append(" more on the dashboard");
        }

        return text.Length <= MaxChars ? text.ToString() : text.ToString(0, MaxChars - 3) + "...";
    }

    private static string Problems(int count) => count == 1 ? "problem" : "problems";

    private async Task<bool> PostAsync(string text, CancellationToken ct)
    {
        var o = options.CurrentValue;
        if (!Uri.TryCreate(o.AlertWebhookUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
        {
            if (!_warnedAboutUrl)
            {
                LogBadUrl(log);
                _warnedAboutUrl = true;
            }

            return false;
        }

        HttpContent content = (o.AlertWebhookFormat ?? "text").ToLowerInvariant() switch
        {
            "discord" => JsonContent.Create(new { content = text }),
            "slack" => JsonContent.Create(new { text }),
            _ => new StringContent(text, Encoding.UTF8, "text/plain"),
        };
        try
        {
            using (content)
            using (var response = await clients.CreateClient(ClientName).PostAsync(url, content, ct))
            {
                if (response.IsSuccessStatusCode)
                {
                    return true;
                }

                // The URL is a secret: never in the log.
                LogRefused(log, (int)response.StatusCode);
                return false;
            }
        }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            LogUnreachable(log, e.GetType().Name);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The alerts could not be read: {Error}")]
    private static partial void LogReadFailed(ILogger logger, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "An alert round failed: {Error}")]
    private static partial void LogRoundFailed(ILogger logger, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ops:AlertWebhookUrl is not an https URL: no alert is sent.")]
    private static partial void LogBadUrl(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The alert webhook answered {Status}; trying again next round.")]
    private static partial void LogRefused(ILogger logger, int status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The alert webhook could not be reached ({Error}); trying again next round.")]
    private static partial void LogUnreachable(ILogger logger, string error);
}
