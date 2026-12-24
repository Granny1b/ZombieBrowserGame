using System.Globalization;
using System.Reflection;
using Game.Api.Http;
using Game.Contracts.Api;
using Npgsql;
using static Game.Api.ApiRouteGroupExtensions;

namespace Game.Api.Ops;

/// <summary>
/// The developer dashboard (ADR 022): a page the API serves itself, and read-only data for it. Everything is under
/// <c>/api/admin/ops</c>, which the public HTTPS site answers with 404; both filters say 404 to what the proxy marked as
/// public as well. Only GET routes: the dashboard changes nothing, and a ban or a role stays a command on the machine.
/// </summary>
internal static class OpsEndpoints
{
    public const string Slow = "ops_slow";
    public const string NoDatabase = "ops_no_database";
    public const string BadQuery = "ops_query";

    private static readonly string Version =
        typeof(OpsEndpoints).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(OpsEndpoints).Assembly.GetName().Version?.ToString()
        ?? "unknown";

    public static IServiceCollection AddOps(this IServiceCollection services)
    {
        services.AddOptions<OpsOptions>().BindConfiguration(OpsOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        services.AddScoped<OpsReader>();
        services.AddSingleton<OpsHostReader>();
        services.AddSingleton<RequestTimeStore>();
        services.AddScoped<OpsAlertSource>();
        // RemoveAllLoggers: the factory's own log lines name the URL, and the webhook URL is a secret.
        services.AddHttpClient(OpsAlertSender.ClientName, client => client.Timeout = TimeSpan.FromSeconds(10)).RemoveAllLoggers();
        services.AddHostedService<OpsAlertSender>(); // sends nothing while Ops:AlertWebhookUrl is empty
        return services;
    }

    public static void MapOpsEndpoints(this RouteGroupBuilder api)
    {
        var page = api.MapGroup("").AddEndpointFilter<RouteGroupBuilder, OpsPageFilter>();
        page.MapGet(RelativeToPrefix(ApiRoutes.Ops), (HttpContext http) => OpsPage.Serve(http, "index.html"));
        page.MapGet(RelativeToPrefix(ApiRoutes.Ops) + "/ops.js", (HttpContext http) => OpsPage.Serve(http, "ops.js"));
        page.MapGet(RelativeToPrefix(ApiRoutes.Ops) + "/ops.css", (HttpContext http) => OpsPage.Serve(http, "ops.css"));

        var data = api.MapGroup("").AddEndpointFilter<RouteGroupBuilder, OpsTokenFilter>();
        data.MapGet(RelativeToPrefix(ApiRoutes.OpsOverview), (OpsReader ops, OpsAlertSource alerts, CancellationToken ct) =>
            Read(ops, async c => (await ops.OverviewAsync(Version, c)) with { Alerts = await alerts.EvaluateAsync(c) }, ct));
        // Not through Read: the server page must work while the database does not (it says so in an alert).
        data.MapGet(RelativeToPrefix(ApiRoutes.OpsHost), async (OpsAlertSource alerts, CancellationToken ct) =>
            TypedResults.Ok(await alerts.HostViewAsync(ct)));

        data.MapGet(RelativeToPrefix(ApiRoutes.OpsRuns), (HttpRequest request, OpsReader ops, CancellationToken ct) =>
            TryTime(request, "before", out var before) && TryGuid(request, "beforeId", out var beforeId)
                ? Read(ops, c => ops.RunsAsync(before, beforeId, c), ct)
                : Task.FromResult<IResult>(ApiErrors.Result(400, BadQuery, "before must be a time like 2026-12-18T06:00:00Z, beforeId a run id.")));
        data.MapGet(RelativeToPrefix(ApiRoutes.OpsRun), (Guid id, OpsReader ops, CancellationToken ct) =>
            ReadOrNotFound(ops, c => ops.RunAsync(id, c), ct));

        data.MapGet(RelativeToPrefix(ApiRoutes.OpsRefusals), (HttpRequest request, OpsReader ops, CancellationToken ct) =>
            TryLong(request, "beforeId", out var beforeId)
                ? Read(ops, c => ops.RefusalsAsync(beforeId, c), ct)
                : Task.FromResult<IResult>(ApiErrors.Result(400, BadQuery, "beforeId must be a number.")));
        data.MapGet(RelativeToPrefix(ApiRoutes.OpsRefusal), (long id, OpsReader ops, CancellationToken ct) =>
            ReadOrNotFound(ops, c => ops.RefusalAsync(id, c), ct));

        data.MapGet(RelativeToPrefix(ApiRoutes.OpsPlayers), (HttpRequest request, OpsReader ops, CancellationToken ct) =>
        {
            var text = request.Query["q"].ToString().Trim();
            return text.Length is 0 or > OpsReader.MaxQueryLength
                ? Task.FromResult<IResult>(ApiErrors.Result(400, BadQuery, $"q must have 1 to {OpsReader.MaxQueryLength} characters."))
                : Read(ops, c => ops.PlayersAsync(text, c), ct);
        });
        data.MapGet(RelativeToPrefix(ApiRoutes.OpsAccount), (Guid id, OpsReader ops, CancellationToken ct) =>
            ReadOrNotFound(ops, c => ops.AccountAsync(id, c), ct));

        data.MapGet(RelativeToPrefix(ApiRoutes.OpsItems), (HttpRequest request, OpsReader ops, CancellationToken ct) =>
            Guid.TryParse(request.Query["id"].ToString(), out var ownerId)
                ? ReadOrNotFound(ops, c => ops.ItemsAsync(request.Query["owner"].ToString(), ownerId, c), ct)
                : Task.FromResult<IResult>(ApiErrors.Result(400, BadQuery, "id must be the owner's id.")));
        data.MapGet(RelativeToPrefix(ApiRoutes.OpsItem), (Guid id, OpsReader ops, CancellationToken ct) =>
            Read(ops, c => ops.ItemAsync(id, c), ct));

        data.MapGet(RelativeToPrefix(ApiRoutes.OpsModeration), (HttpRequest request, OpsReader ops, CancellationToken ct) =>
            TryLong(request, "beforeId", out var beforeId)
                ? Read(ops, c => ops.ModerationAsync(beforeId, c), ct)
                : Task.FromResult<IResult>(ApiErrors.Result(400, BadQuery, "beforeId must be a number.")));

        data.MapGet(RelativeToPrefix(ItemChanges), (HttpRequest request, OpsReader ops, CancellationToken ct) =>
            TryGuid(request, "character", out var character) && character is { } characterId
            && TryTime(request, "from", out var from) && TryTime(request, "to", out var to) && TryLong(request, "beforeId", out var beforeId)
            && !(from > to)
                ? ReadOrNotFound(ops, c => ops.ItemChangesAsync(characterId, from, to, beforeId, c), ct)
                : Task.FromResult<IResult>(ApiErrors.Result(400, BadQuery, "character must be an id, from and to times (from first), beforeId a number.")));

        data.MapGet(RelativeToPrefix(ApiRoutes.OpsReports), (HttpRequest request, OpsReader ops, CancellationToken ct) =>
            TryTime(request, "before", out var before) && TryGuid(request, "beforeId", out var beforeId)
                ? Read(ops, c => ops.ReportsAsync(before, beforeId, c), ct)
                : Task.FromResult<IResult>(ApiErrors.Result(400, BadQuery, "before must be a time like 2026-12-18T06:00:00Z, beforeId a report id.")));
        data.MapGet(RelativeToPrefix(ApiRoutes.OpsReport), (Guid id, OpsReader ops, CancellationToken ct) =>
            ReadOrNotFound(ops, c => ops.ReportAsync(id, c), ct));
        data.MapGet(RelativeToPrefix(ApiRoutes.OpsReportPicture), Picture);
    }

    /// <summary>What came to one character and left it. GET with <c>character</c>, <c>from</c>, <c>to</c> and <c>beforeId</c> (ADR 041).</summary>
    public const string ItemChanges = ApiRoutes.OpsItems + "/changes";

    /// <summary>
    /// A player sent these bytes, so the browser is told what they are and to do nothing else with them: a fixed type, no
    /// guessing, and a policy that lets nothing run even if somebody opens the address by itself.
    /// </summary>
    private static async Task<IResult> Picture(Guid id, HttpContext http, OpsReader ops, CancellationToken ct)
    {
        IResult? picture = null;
        var answer = await ReadOrNotFound(ops, async c =>
        {
            var bytes = await ops.ReportPictureAsync(id, c);
            picture = bytes is null ? null : TypedResults.Bytes(bytes, "image/jpeg");
            return bytes;
        }, ct);
        if (picture is null)
        {
            return answer;
        }

        var headers = http.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.ContentSecurityPolicy = "default-src 'none'; sandbox; frame-ancestors 'none'";
        headers.XFrameOptions = "DENY";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        return picture;
    }

    private static Task<IResult> Read<T>(OpsReader ops, Func<CancellationToken, Task<T>> work, CancellationToken ct) =>
        ReadOrNotFound(ops, async c => (T?)await work(c), ct);

    private static async Task<IResult> ReadOrNotFound<T>(OpsReader ops, Func<CancellationToken, Task<T?>> work, CancellationToken ct)
    {
        try
        {
            var result = await ops.ReadAsync(work, ct);
            return result is null
                ? ApiErrors.Result(StatusCodes.Status404NotFound, "ops_unknown", "There is no such thing.")
                : TypedResults.Ok(result);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.QueryCanceled && !ct.IsCancellationRequested)
        {
            return ApiErrors.Result(
                StatusCodes.Status503ServiceUnavailable,
                Slow,
                $"The query took longer than {OpsReader.StatementTimeoutMs / 1000} s and was stopped, so the game is not held up.");
        }
        catch (Exception e) when (!ct.IsCancellationRequested && IsUnreachable(e))
        {
            return ApiErrors.Result(
                StatusCodes.Status503ServiceUnavailable,
                NoDatabase,
                "The API cannot reach its database. The Server page still works without it.");
        }
    }

    /// <summary>The database cannot be reached (not: it refused a query). EF wraps it after its retries.</summary>
    private static bool IsUnreachable(Exception e) =>
        e is NpgsqlException and not PostgresException || e.InnerException is NpgsqlException and not PostgresException;

    private static bool TryTime(HttpRequest request, string name, out DateTimeOffset? value)
    {
        value = null;
        var text = request.Query[name].ToString();
        if (text.Length == 0)
        {
            return true;
        }

        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
        {
            return false;
        }

        value = parsed.ToUniversalTime(); // Npgsql writes only offset 0 to timestamptz
        return true;
    }

    private static bool TryGuid(HttpRequest request, string name, out Guid? value)
    {
        value = null;
        var text = request.Query[name].ToString();
        if (text.Length == 0)
        {
            return true;
        }

        if (!Guid.TryParse(text, out var parsed))
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static bool TryLong(HttpRequest request, string name, out long? value)
    {
        value = null;
        var text = request.Query[name].ToString();
        if (text.Length == 0)
        {
            return true;
        }

        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
        {
            return false;
        }

        value = parsed;
        return true;
    }
}

/// <summary>
/// The dashboard's three files, embedded in Api.dll (backend/Api/Ops/Page). Served with a strict Content-Security-Policy:
/// scripts and styles only from these files, data only from this origin, no frames, no forms.
/// </summary>
internal static class OpsPage
{
    public const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; "
        + "base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    private static readonly Dictionary<string, (byte[] Bytes, string Type)> Files = Load();

    public static IResult Serve(HttpContext http, string name)
    {
        if (!Files.TryGetValue(name, out var file))
        {
            return TypedResults.NotFound();
        }

        var headers = http.Response.Headers;
        headers.ContentSecurityPolicy = ContentSecurityPolicy;
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        headers.CacheControl = "no-cache";
        return TypedResults.Bytes(file.Bytes, file.Type);
    }

    private static Dictionary<string, (byte[], string)> Load()
    {
        var assembly = typeof(OpsPage).Assembly;
        var files = new Dictionary<string, (byte[], string)>(StringComparer.Ordinal);
        foreach (var (name, type) in new[]
                 {
                     ("index.html", "text/html; charset=utf-8"),
                     ("ops.js", "text/javascript; charset=utf-8"),
                     ("ops.css", "text/css; charset=utf-8"),
                 })
        {
            using var stream = assembly.GetManifestResourceStream("ops/" + name)
                               ?? throw new InvalidOperationException($"The dashboard file {name} is not embedded in Api.dll.");
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            files[name] = (copy.ToArray(), type);
        }

        return files;
    }
}
