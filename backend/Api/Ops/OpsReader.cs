using System.Data;
using System.Data.Common;
using System.Linq.Expressions;
using Game.Api.Data;
using Game.Api.GameServers;
using Game.Contracts.Items;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace Game.Api.Ops;

/// <summary>
/// Everything the developer dashboard reads (ADR 022). Each answer is one read-only transaction with a statement timeout,
/// so the dashboard can neither change anything nor hold the live game up with a slow query. Lists are capped and paged by
/// key; every query projects the columns it shows, so no hash ever leaves the database through here.
/// </summary>
internal sealed class OpsReader(
    AppDbContext db,
    RunService runs,
    TimeProvider time,
    IOptionsMonitor<PersistenceOptions> persistence)
{
    /// <summary>A query that runs longer is cancelled by PostgreSQL (SQLSTATE 57014) and the answer is 503.</summary>
    public const int StatementTimeoutMs = 3000;

    public const int PageSize = 50;
    public const int MaxItems = 500;
    public const int MaxHistory = 500;
    public const int MaxSessions = 200;
    public const int MaxPayloadChars = 200_000;
    public const int MaxQueryLength = 64;
    public const int MaxChanges = 200;
    public const int MaxSpanDays = 31;
    public const int ReportStart = 160;

    /// <summary>
    /// Runs <paramref name="work"/> in a read-only transaction that is rolled back afterwards. Repeatable read: every query of
    /// one answer sees the same moment, so an item and its history, or a count and its list, cannot contradict each other.
    /// </summary>
    public async Task<T> ReadAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", cancellationToken);
        await db.Database.ExecuteSqlRawAsync($"SET LOCAL statement_timeout = {StatementTimeoutMs}", cancellationToken);
        var result = await work(cancellationToken);
        await transaction.RollbackAsync(cancellationToken);
        return result;
    }

    // ------------------------------------------------------------------ overview

    public async Task<OpsOverview> OverviewAsync(string apiVersion, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var dayAgo = now.AddDays(-1);
        var counts = new OpsCounts(
            Accounts: await db.Accounts.CountAsync(ct),
            Admins: await db.Accounts.CountAsync(a => a.Role == AccountRoles.Admin, ct),
            BannedNow: await db.Accounts.CountAsync(a => a.BannedUntil > now, ct),
            MutedNow: await db.Accounts.CountAsync(a => a.MutedUntil > now, ct),
            Characters: await db.Characters.CountAsync(ct),
            LoginsActive: await db.LoginSessions.CountAsync(s => s.ExpiresAt > now, ct),
            InWorldNow: await db.WorldSessions.CountAsync(s => s.EndedAt == null, ct),
            Parties: await db.Parties.CountAsync(ct),
            Items: await db.ItemInstances.CountAsync(ct));

        var openRuns = await RunRows(db.GameServerRuns.AsNoTracking().Where(r => r.EndedAt == null)
                .OrderBy(r => r.ServerId)
                .Take(PageSize))
            .ToListAsync(ct);

        var latestContent = await db.ContentVersions.AsNoTracking()
            .OrderByDescending(v => v.Id)
            .Select(v => new OpsContentRow(v.Id, v.PublishedAt, v.PublishedBy, v.Notes))
            .FirstOrDefaultAsync(ct);

        return new OpsOverview(
            now,
            apiVersion,
            persistence.CurrentValue.ServerLostAfterSeconds,
            counts,
            openRuns.Select(WithLost).ToList(),
            await db.JournalRefusals.CountAsync(r => r.At > dayAgo, ct),
            await RefusalRows(db.JournalRefusals.AsNoTracking().OrderByDescending(r => r.Id)).FirstOrDefaultAsync(ct),
            latestContent,
            await TablesAsync(ct),
            [],
            await db.BugReports.CountAsync(r => r.At > dayAgo, ct));
    }

    /// <summary>What the alerts need from the database (ADR 022 D7): the open runs, and the newest refusals and crashes of the last day.</summary>
    public async Task<OpsAlertFacts> AlertFactsAsync(CancellationToken ct)
    {
        var dayAgo = time.GetUtcNow().AddDays(-1);
        var open = await RunRows(db.GameServerRuns.AsNoTracking().Where(r => r.EndedAt == null)
                .OrderBy(r => r.ServerId)
                .Take(PageSize))
            .ToListAsync(ct);
        var refusals = await RefusalRows(db.JournalRefusals.AsNoTracking().Where(r => r.At > dayAgo)
                .OrderByDescending(r => r.Id)
                .Take(OpsAlertSource.MaxRefusals))
            .ToListAsync(ct);
        var crashes = await db.GameServerRuns.AsNoTracking()
            .Where(r => r.EndedAt > dayAgo && r.EndReason == EndReasons.Replaced)
            .Select(r => new
            {
                r.Id, r.ServerId, r.EndedAt, Players = db.WorldSessions.Count(s => s.RunId == r.Id && s.EndReason == EndReasons.Replaced),
            })
            .Where(r => r.Players > 0)
            .OrderByDescending(r => r.EndedAt)
            .Take(OpsAlertSource.MaxCrashes)
            .ToListAsync(ct);
        return new OpsAlertFacts(
            open.Select(WithLost).ToList(), refusals, crashes.Select(c => new OpsCrashRow(c.Id, c.ServerId, c.EndedAt!.Value, c.Players)).ToList());
    }

    /// <summary>The tables of the API's schema, biggest first, from the catalog (no table is read).</summary>
    private async Task<List<OpsTable>> TablesAsync(CancellationToken ct)
    {
        var connection = db.Database.GetDbConnection();
        await using DbCommand command = connection.CreateCommand();
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText =
            "SELECT c.relname, GREATEST(c.reltuples, 0)::bigint, pg_total_relation_size(c.oid) "
            + "FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace "
            + "WHERE n.nspname = current_schema() AND c.relkind IN ('r', 'p') "
            + "ORDER BY 3 DESC, 1";
        var tables = new List<OpsTable>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            tables.Add(new OpsTable(reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2)));
        }

        return tables;
    }

    // ------------------------------------------------------------------ runs

    /// <summary>Runs, newest first. The cursor is the start time and id of the last run of the page before: runs can start at the same moment.</summary>
    public async Task<OpsRunList> RunsAsync(DateTimeOffset? before, Guid? beforeId, CancellationToken ct)
    {
        var query = db.GameServerRuns.AsNoTracking();
        if (before is { } time && beforeId is { } id)
        {
            query = query.Where(r => EF.Functions.LessThan(ValueTuple.Create(r.StartedAt, r.Id), ValueTuple.Create(time, id)));
        }
        else if (before is { } onlyTime)
        {
            query = query.Where(r => r.StartedAt < onlyTime);
        }

        var rows = await RunRows(query
                .OrderByDescending(r => r.StartedAt)
                .ThenByDescending(r => r.Id)
                .Take(PageSize + 1))
            .ToListAsync(ct);
        var more = rows.Count > PageSize;
        var page = rows.Take(PageSize).Select(WithLost).ToList();
        return new OpsRunList(page, more ? page[^1].StartedAt : null, more ? page[^1].Id : null);
    }

    public async Task<OpsRunDetail?> RunAsync(Guid id, CancellationToken ct)
    {
        var run = await RunRows(db.GameServerRuns.AsNoTracking().Where(r => r.Id == id)).FirstOrDefaultAsync(ct);
        if (run is null)
        {
            return null;
        }

        var sessions = await SessionsAsync(db.WorldSessions.AsNoTracking().Where(s => s.RunId == id), MaxSessions + 1, ct);
        var refusals = await RefusalRows(db.JournalRefusals.AsNoTracking().Where(r => r.RunId == id)
                .OrderByDescending(r => r.Id)
                .Take(PageSize))
            .ToListAsync(ct);
        var inWorld = await db.ItemInstances.CountAsync(i => i.WorldRunId == id, ct);
        return new OpsRunDetail(
            WithLost(run), sessions.Take(MaxSessions).ToList(), sessions.Count > MaxSessions, refusals, inWorld);
    }

    private IQueryable<OpsRunRow> RunRows(IQueryable<GameServerRun> query) =>
        query.Select(r => new OpsRunRow(
            r.Id,
            r.ServerId,
            r.MapId,
            r.Build,
            r.StartedAt,
            r.LastSeenAt,
            r.LastJournalSeq,
            r.EndedAt,
            r.EndReason,
            db.WorldSessions.Count(s => s.RunId == r.Id && s.EndedAt == null),
            false));

    /// <summary>Lost is the API's own rule (<see cref="RunService.IsLost"/>), so the dashboard says what a join would decide.</summary>
    private OpsRunRow WithLost(OpsRunRow row) =>
        row.EndedAt is not null
            ? row
            : row with
            {
                Lost = runs.IsLost(new GameServerRun
                {
                    Id = row.Id, ServerId = row.ServerId, MapId = row.MapId, Build = row.Build, LastSeenAt = row.LastSeenAt,
                }),
            };

    /// <summary>The newest <paramref name="count"/> sessions of <paramref name="query"/>, newest first, with their names.</summary>
    private async Task<List<OpsSessionRow>> SessionsAsync(IQueryable<WorldSession> query, int count, CancellationToken ct)
    {
        var rows = await (
                from s in query.OrderByDescending(s => s.StartedAt).ThenByDescending(s => s.Id).Take(count)
                join c in db.Characters on s.CharacterId equals c.Id
                join a in db.Accounts on s.AccountId equals a.Id
                join r in db.GameServerRuns on s.RunId equals r.Id
                select new { s.Id, AccountId = a.Id, AccountName = a.Name, CharacterId = c.Id, CharacterName = c.Name, RunId = r.Id, r.ServerId, s.StartedAt, s.EndedAt, s.EndReason })
            .ToListAsync(ct);
        return rows
            .OrderByDescending(s => s.StartedAt)
            .ThenByDescending(s => s.Id)
            .Select(s => new OpsSessionRow(s.Id, s.AccountId, s.AccountName, s.CharacterId, s.CharacterName, s.RunId, s.ServerId, s.StartedAt, s.EndedAt, s.EndReason))
            .ToList();
    }

    // ------------------------------------------------------------------ refusals

    public async Task<OpsRefusalList> RefusalsAsync(long? beforeId, CancellationToken ct)
    {
        var query = db.JournalRefusals.AsNoTracking();
        if (beforeId is { } cursor)
        {
            query = query.Where(r => r.Id < cursor);
        }

        var rows = await RefusalRows(query.OrderByDescending(r => r.Id).Take(PageSize + 1)).ToListAsync(ct);
        var page = rows.Take(PageSize).ToList();
        return new OpsRefusalList(page, rows.Count > PageSize ? page[^1].Id : null);
    }

    public async Task<OpsRefusalDetail?> RefusalAsync(long id, CancellationToken ct)
    {
        var found = await (
                from r in db.JournalRefusals.AsNoTracking()
                join run in db.GameServerRuns on r.RunId equals run.Id
                where r.Id == id
                select new { Row = new OpsRefusalRow(r.Id, r.RunId, r.FirstSeq, r.Error, r.At), run.ServerId, r.Payload })
            .FirstOrDefaultAsync(ct);
        if (found is null)
        {
            return null;
        }

        var shown = Math.Min(found.Payload.Length, MaxPayloadChars);
        return new OpsRefusalDetail(found.Row, found.ServerId, found.Payload.Length, shown, found.Payload[..shown]);
    }

    private static IQueryable<OpsRefusalRow> RefusalRows(IQueryable<JournalRefusal> query) =>
        query.Select(r => new OpsRefusalRow(r.Id, r.RunId, r.FirstSeq, r.Error, r.At));

    // ------------------------------------------------------------------ players

    /// <summary>
    /// Accounts whose name, or whose character's name, is <paramref name="text"/> or starts with it; or the account or
    /// character with that id. Names are compared in lower case, like the unique keys. Exact names come first, then the
    /// others by name, so an exact name is always on the page however many names start with it.
    /// </summary>
    public async Task<OpsPlayerList> PlayersAsync(string text, CancellationToken ct)
    {
        List<Guid> ids;
        if (Guid.TryParse(text, out var id))
        {
            ids = await db.Accounts.Where(a => a.Id == id).Select(a => a.Id)
                .Union(db.Characters.Where(c => c.Id == id).Select(c => c.AccountId))
                .ToListAsync(ct);
        }
        else
        {
            var key = text.ToLowerInvariant();
            var exact = await db.Accounts.Where(a => a.NameKey == key).Select(a => a.Id)
                .Union(db.Characters.Where(c => c.NameKey == key).Select(c => c.AccountId))
                .ToListAsync(ct);
            var starting = await db.Accounts.Where(a => a.NameKey.StartsWith(key)).Select(a => new { a.Id, Key = a.NameKey })
                .Union(db.Characters.Where(c => c.NameKey.StartsWith(key)).Select(c => new { Id = c.AccountId, Key = c.NameKey }))
                .OrderBy(x => x.Key)
                .ThenBy(x => x.Id)
                .Take(PageSize + 1 + exact.Count)
                .Select(x => x.Id)
                .ToListAsync(ct);
            ids = exact.Concat(starting).Distinct().ToList();
        }

        var more = ids.Count > PageSize;
        var shown = ids.Take(PageSize).ToList();
        var rows = await PlayerRowsAsync(shown, ct);
        return new OpsPlayerList(rows.OrderBy(r => shown.IndexOf(r.AccountId)).ToList(), more);
    }

    private async Task<List<OpsPlayerRow>> PlayerRowsAsync(List<Guid> accountIds, CancellationToken ct)
    {
        var accounts = await db.Accounts.AsNoTracking()
            .Where(a => accountIds.Contains(a.Id))
            .Select(a => new
            {
                a.Id,
                a.Name,
                a.Role,
                a.CreatedAt,
                a.BannedUntil,
                a.MutedUntil,
                InWorld = db.WorldSessions.Any(s => s.AccountId == a.Id && s.EndedAt == null),
            })
            .ToListAsync(ct);
        var characters = await db.Characters.AsNoTracking()
            .Where(c => accountIds.Contains(c.AccountId))
            .OrderBy(c => c.CreatedAt)
            .Select(c => new { c.AccountId, Named = new OpsNamed(c.Id, c.Name) })
            .ToListAsync(ct);
        return accounts
            .Select(a => new OpsPlayerRow(
                a.Id, a.Name, a.Role, a.CreatedAt, a.BannedUntil, a.MutedUntil, a.InWorld,
                characters.Where(c => c.AccountId == a.Id).Select(c => c.Named).ToList()))
            .ToList();
    }

    public async Task<OpsAccountDetail?> AccountAsync(Guid id, CancellationToken ct)
    {
        var account = (await PlayerRowsAsync([id], ct)).SingleOrDefault();
        if (account is null)
        {
            return null;
        }

        var now = time.GetUtcNow();
        var characters = await db.Characters.AsNoTracking()
            .Where(c => c.AccountId == id)
            .OrderBy(c => c.CreatedAt)
            .Select(c => new OpsCharacterRow(
                c.Id, c.Name, c.CreatedAt, c.Deaths, c.KitDue, c.StateAt, c.MapId, c.PosX, c.PosY, c.PosZ, c.HealthCentiHp,
                db.ItemInstances.Count(i => i.CharacterId == c.Id)))
            .ToListAsync(ct);
        var logins = await db.LoginSessions.AsNoTracking()
            .Where(s => s.AccountId == id && s.ExpiresAt > now)
            .Select(s => s.CreatedAt)
            .ToListAsync(ct);
        var sessions = await SessionsAsync(db.WorldSessions.AsNoTracking().Where(s => s.AccountId == id), 20, ct);

        return new OpsAccountDetail(
            account,
            characters,
            await db.ItemInstances.CountAsync(i => i.StashAccountId == id, ct),
            logins.Count,
            logins.Count == 0 ? null : logins.Max(),
            sessions,
            await PartyAsync(id, ct),
            await RelationsAsync(id, ct),
            await ModerationRows(db.ModerationLog.AsNoTracking()
                    .Where(m => m.TargetAccountId == id || m.ActorAccountId == id)
                    .OrderByDescending(m => m.Id)
                    .Take(PageSize))
                .ToListAsync(ct));
    }

    private async Task<OpsPartyRow?> PartyAsync(Guid accountId, CancellationToken ct)
    {
        var party = await (
                from m in db.PartyMembers.AsNoTracking()
                join p in db.Parties on m.PartyId equals p.Id
                where m.AccountId == accountId
                select p)
            .FirstOrDefaultAsync(ct);
        if (party is null)
        {
            return null;
        }

        var members = await (
                from m in db.PartyMembers.AsNoTracking()
                join a in db.Accounts on m.AccountId equals a.Id
                where m.PartyId == party.Id
                orderby m.JoinedAt
                select new OpsPartyMemberRow(a.Id, a.Name, m.Ready, m.JoinedAt))
            .ToListAsync(ct);
        return new OpsPartyRow(party.Id, party.LeaderAccountId, party.CreatedAt, members);
    }

    private async Task<List<OpsRelationRow>> RelationsAsync(Guid accountId, CancellationToken ct)
    {
        var mine = await (
                from r in db.AccountRelations.AsNoTracking()
                join a in db.Accounts on r.OtherAccountId equals a.Id
                where r.AccountId == accountId
                select new OpsRelationRow(a.Id, a.Name, r.Kind, "out", r.CreatedAt))
            .Take(MaxSessions)
            .ToListAsync(ct);
        var theirs = await (
                from r in db.AccountRelations.AsNoTracking()
                join a in db.Accounts on r.AccountId equals a.Id
                where r.OtherAccountId == accountId && r.Kind != RelationKinds.Friend
                select new OpsRelationRow(a.Id, a.Name, r.Kind, "in", r.CreatedAt))
            .Take(MaxSessions)
            .ToListAsync(ct);
        return mine.Concat(theirs).OrderBy(r => r.Kind).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ------------------------------------------------------------------ moderation

    public async Task<OpsModerationList> ModerationAsync(long? beforeId, CancellationToken ct)
    {
        var query = db.ModerationLog.AsNoTracking();
        if (beforeId is { } cursor)
        {
            query = query.Where(m => m.Id < cursor);
        }

        var rows = await ModerationRows(query.OrderByDescending(m => m.Id).Take(PageSize + 1)).ToListAsync(ct);
        var page = rows.Take(PageSize).ToList();
        return new OpsModerationList(page, rows.Count > PageSize ? page[^1].Id : null);
    }

    private IQueryable<OpsModerationRow> ModerationRows(IQueryable<ModerationLogEntry> query) =>
        query.Select(m => new OpsModerationRow(
            m.Id,
            m.At,
            m.ActorAccountId,
            db.Accounts.Where(a => a.Id == m.ActorAccountId).Select(a => a.Name).FirstOrDefault(),
            m.TargetAccountId,
            db.Accounts.Where(a => a.Id == m.TargetAccountId).Select(a => a.Name).FirstOrDefault(),
            m.Action,
            m.Until,
            m.Reason));

    // ------------------------------------------------------------------ bug reports (ADR 041)

    /// <summary>Bug reports, newest first. The cursor is the time and id of the last one of the page before.</summary>
    public async Task<OpsReportList> ReportsAsync(DateTimeOffset? before, Guid? beforeId, CancellationToken ct)
    {
        var query = db.BugReports.AsNoTracking();
        if (before is { } time && beforeId is { } id)
        {
            query = query.Where(r => EF.Functions.LessThan(ValueTuple.Create(r.At, r.Id), ValueTuple.Create(time, id)));
        }
        else if (before is { } onlyTime)
        {
            query = query.Where(r => r.At < onlyTime);
        }

        var rows = await ReportRows(query.OrderByDescending(r => r.At).ThenByDescending(r => r.Id).Take(PageSize + 1)).ToListAsync(ct);
        var page = rows.Take(PageSize).ToList();
        var more = rows.Count > PageSize;
        return new OpsReportList(page, more ? page[^1].At : null, more ? page[^1].Id : null);
    }

    public async Task<OpsReportDetail?> ReportAsync(Guid id, CancellationToken ct)
    {
        var query = db.BugReports.AsNoTracking().Where(r => r.Id == id);
        var row = await ReportRows(query).FirstOrDefaultAsync(ct);
        return row is null
            ? null
            : await query.Select(r => new OpsReportDetail(row, r.Text, r.X, r.Y, r.Z, r.ContentHash, r.Device, r.RunId, r.Log)).FirstAsync(ct);
    }

    /// <summary>The picture's bytes: checked as a JPG when they came in (<see cref="Reports.JpegPicture"/>).</summary>
    public Task<byte[]?> ReportPictureAsync(Guid id, CancellationToken ct) =>
        db.BugReports.AsNoTracking().Where(r => r.Id == id).Select(r => r.Picture).FirstOrDefaultAsync(ct);

    private IQueryable<OpsReportRow> ReportRows(IQueryable<BugReport> query) =>
        query.Select(r => new OpsReportRow(
            r.Id,
            r.At,
            r.AccountId,
            db.Accounts.Where(a => a.Id == r.AccountId).Select(a => a.Name).First(),
            r.CharacterId,
            db.Characters.Where(c => c.Id == r.CharacterId).Select(c => c.Name).FirstOrDefault(),
            r.Text.Substring(0, ReportStart),
            r.MapId,
            r.Build,
            r.FramesPerSecond,
            r.Picture != null,
            r.Log != null));

    // ------------------------------------------------------------------ items

    /// <summary>What one owner has; null when <paramref name="owner"/> is not one of the three.</summary>
    public async Task<OpsItemList?> ItemsAsync(string owner, Guid ownerId, CancellationToken ct)
    {
        var items = db.ItemInstances.AsNoTracking();
        var query = owner switch
        {
            ItemOwners.Character => items.Where(i => i.CharacterId == ownerId),
            ItemOwners.Stash => items.Where(i => i.StashAccountId == ownerId),
            ItemOwners.World => items.Where(i => i.WorldRunId == ownerId),
            _ => null,
        };
        if (query is null)
        {
            return null;
        }

        var total = await query.CountAsync(ct);
        var shown = await ItemRows(query
                .OrderBy(i => i.Container)
                .ThenBy(i => i.Slot)
                .ThenBy(i => i.Id))
            .Take(MaxItems)
            .ToListAsync(ct);
        var names = await NamesAsync([ownerId], ct);
        return new OpsItemList(owner, ownerId, names.GetValueOrDefault(ownerId), total, shown);
    }

    public async Task<OpsItemDetail> ItemAsync(Guid id, CancellationToken ct)
    {
        var item = await ItemRows(db.ItemInstances.AsNoTracking().Where(i => i.Id == id)).FirstOrDefaultAsync(ct);
        var history = await db.ItemAudit.AsNoTracking()
            .Where(e => e.ItemId == id)
            .OrderBy(e => e.Id)
            .Take(MaxHistory + 1)
            .Select(AuditRow)
            .ToListAsync(ct);
        var shown = history.Take(MaxHistory).ToList();

        var mentioned = shown.SelectMany(e => new[] { e.FromId, e.ToId, e.RunId })
            .Append(item?.CharacterId).Append(item?.StashAccountId).Append(item?.WorldRunId)
            .OfType<Guid>()
            .Distinct()
            .ToList();
        return new OpsItemDetail(id, item, shown, history.Count > MaxHistory, await NamesAsync(mentioned, ct));
    }

    private static readonly Expression<Func<ItemAuditEntry, OpsAuditRow>> AuditRow = e => new OpsAuditRow(
        e.Id, e.At, e.DefinitionId, e.Reason, e.RelatedId, e.FromOwner, e.FromId, e.ToOwner, e.ToId,
        e.QuantityBefore, e.QuantityAfter, e.DurabilityBefore, e.DurabilityAfter,
        e.LoadedAmmoBefore, e.LoadedAmmoAfter, e.LoadedRoundsBefore, e.LoadedRoundsAfter,
        e.First, e.RunId, e.JournalSeq, e.AttachmentsBefore, e.AttachmentsAfter, e.ItemId);

    /// <summary>
    /// What came to a character and what left it in a time span (ADR 041); null = no such character. The audit has no index
    /// by character (it would cost with every item change), so this goes over the runs the character was in at that time and
    /// over what was done in the menu: both are in the index by run.
    /// </summary>
    public async Task<OpsItemChanges?> ItemChangesAsync(
        Guid characterId, DateTimeOffset? from, DateTimeOffset? to, long? beforeId, CancellationToken ct)
    {
        var accountId = await db.Characters.Where(c => c.Id == characterId).Select(c => (Guid?)c.AccountId).FirstOrDefaultAsync(ct);
        if (accountId is null)
        {
            return null;
        }

        var end = to ?? time.GetUtcNow();
        var start = from ?? end.AddDays(-1);
        if (end - start > TimeSpan.FromDays(MaxSpanDays))
        {
            start = end.AddDays(-MaxSpanDays);
        }

        var runIds = await db.WorldSessions.AsNoTracking()
            .Where(s => s.AccountId == accountId && s.CharacterId == characterId && s.StartedAt <= end && (s.EndedAt == null || s.EndedAt >= start))
            .Select(s => s.RunId)
            .Distinct()
            .ToListAsync(ct);
        var before = beforeId ?? long.MaxValue;
        // MATERIALIZED: otherwise PostgreSQL walks back through the whole table by id, hoping to find enough rows soon.
        var ids = await db.Database.SqlQuery<long>(
            $"""
             WITH span AS MATERIALIZED (
                 SELECT id FROM item_audit
                 WHERE (run_id = ANY({runIds}) OR run_id IS NULL) AND id < {before} AND at >= {start} AND at <= {end}
                   AND (from_id = {characterId} OR to_id = {characterId}))
             SELECT id AS "Value" FROM span ORDER BY id DESC LIMIT {MaxChanges + 1}
             """).ToListAsync(ct);
        var shown = ids.Take(MaxChanges).ToList();
        var rows = await db.ItemAudit.AsNoTracking().Where(e => shown.Contains(e.Id)).OrderByDescending(e => e.Id).Select(AuditRow).ToListAsync(ct);
        var names = await NamesAsync(
            rows.SelectMany(e => new[] { e.FromId, e.ToId, e.RunId }).Append(characterId).OfType<Guid>().Distinct().ToList(), ct);
        return new OpsItemChanges(
            characterId, names.GetValueOrDefault(characterId), start, end, rows, ids.Count > MaxChanges ? shown[^1] : null, names);
    }

    private static IQueryable<OpsItemRow> ItemRows(IQueryable<ItemInstance> query) =>
        query.Select(i => new OpsItemRow(
            i.Id, i.DefinitionId, i.CharacterId, i.StashAccountId, i.WorldRunId, i.Container, i.Slot, i.Quantity, i.Durability,
            i.LoadedAmmoId, i.LoadedRounds, i.UpdatedAt, i.Attachments));

    /// <summary>Names for ids that may be a character ("Name (account)"), an account ("account Name") or a run ("run on server").</summary>
    private async Task<Dictionary<Guid, string>> NamesAsync(List<Guid> list, CancellationToken ct)
    {
        var names = new Dictionary<Guid, string>();
        if (list.Count == 0)
        {
            return names;
        }

        foreach (var c in await (
                     from c in db.Characters.AsNoTracking()
                     join a in db.Accounts on c.AccountId equals a.Id
                     where list.Contains(c.Id)
                     select new { c.Id, c.Name, Account = a.Name })
                     .ToListAsync(ct))
        {
            names[c.Id] = $"{c.Name} ({c.Account})";
        }

        foreach (var a in await db.Accounts.AsNoTracking().Where(a => list.Contains(a.Id)).Select(a => new { a.Id, a.Name }).ToListAsync(ct))
        {
            names[a.Id] = $"account {a.Name}";
        }

        foreach (var r in await db.GameServerRuns.AsNoTracking().Where(r => list.Contains(r.Id))
                     .Select(r => new { r.Id, r.ServerId, r.MapId }).ToListAsync(ct))
        {
            names[r.Id] = $"run on server {r.ServerId} ({r.MapId})";
        }

        return names;
    }
}
