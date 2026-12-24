using System.Globalization;
using System.Text.Json;
using Game.Api.Data;
using Game.Api.Moderation;
using Game.Contracts.Common;
using Game.Contracts.Content;
using Microsoft.EntityFrameworkCore;

namespace Game.Api.Content;

/// <summary>What a publish did.</summary>
internal enum PublishOutcome
{
    /// <summary>A new version was stored.</summary>
    Created,

    /// <summary>The latest version already has exactly this content; nothing was stored.</summary>
    AlreadyLatest,

    /// <summary>The publish was made from another version than the latest; nothing was stored.</summary>
    StaleBase,
}

/// <summary>Result of <see cref="ContentService.PublishAsync"/>: the latest version after the call (null: none exists).</summary>
internal sealed record PublishResult(PublishOutcome Outcome, ContentVersionDto? Latest);

/// <summary>Stores and reads versioned content snapshots (ADR 005 W15). Versions are insert only.</summary>
internal sealed class ContentService(AppDbContext db, RunAdmin admins)
{
    /// <summary>Key of the PostgreSQL advisory lock that lets one publish run at a time. Arbitrary, used only here.</summary>
    private const long PublishLockKey = 5_005_015;

    /// <summary>
    /// Stores <paramref name="request"/> (already validated) as a new version, in one transaction. The content is
    /// compared before the base version, so repeating a publish whose answer got lost returns the version it created.
    /// </summary>
    public async Task<PublishResult> PublishAsync(PublishContentRequest request, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(cancellationToken);
        var result = await StoreAsync(request, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    /// <summary>
    /// The same for an admin in the world of a run (ADR 045), who is written down with the new version or not at all. The
    /// result, or an error code. Neither: there is no such run.
    /// </summary>
    public async Task<(PublishResult? Result, string? Code)> PublishFromRunAsync(
        Guid runId, Guid actorId, PublishContentRequest request, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(cancellationToken); // before the account, so nobody waits for this lock while holding an account
        var (admin, code) = await admins.CheckAsync(runId, actorId, "publish weapons", cancellationToken);
        if (admin is null)
        {
            return (null, code);
        }

        var result = await StoreAsync(request, cancellationToken);
        if (result is { Outcome: PublishOutcome.Created, Latest: { } version })
        {
            db.ModerationLog.Add(new ModerationLogEntry
            {
                At = admin.Now, ActorAccountId = actorId, TargetAccountId = actorId, Action = ModerationLogEntry.PublishWeapons,
                Reason = string.Create(CultureInfo.InvariantCulture, $"content version {version.id}"),
            });
            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return (result, null);
    }

    /// <summary>
    /// Without it two publishes from the same base could both see it as the latest version. Released at the end of the
    /// transaction; under READ COMMITTED the queries after it see everything committed before the lock was won.
    /// </summary>
    private async Task LockAsync(CancellationToken cancellationToken) =>
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({PublishLockKey})", cancellationToken);

    /// <summary>Inside the caller's transaction, after <see cref="LockAsync"/>.</summary>
    private async Task<PublishResult> StoreAsync(PublishContentRequest request, CancellationToken cancellationToken)
    {
        var latest = await NewestFirst().FirstOrDefaultAsync(cancellationToken);
        if (latest is not null && await HasSameContentAsync(latest, request, cancellationToken))
        {
            return new PublishResult(PublishOutcome.AlreadyLatest, ToDto(latest));
        }

        if (request.baseVersionId != (latest?.Id ?? 0))
        {
            return new PublishResult(PublishOutcome.StaleBase, latest is null ? null : ToDto(latest));
        }

        var version = new ContentVersion
        {
            PublishedAt = UtcNowInDatabasePrecision(),
            PublishedBy = request.publishedBy.Trim(),
            Notes = string.IsNullOrWhiteSpace(request.notes) ? null : request.notes,
            ContentHash = request.contentHash,
            SchemaVersion = request.schemaVersion,
            BaseVersionId = latest?.Id,
        };
        AddDefinitions(version, ItemDefinitionTypes.Weapon, request.weapons, w => w.id);
        AddDefinitions(version, ItemDefinitionTypes.Ammo, request.ammo ?? [], a => a.id);
        AddDefinitions(version, ItemDefinitionTypes.CombatRules, [request.rules], _ => ItemDefinitionTypes.CombatRulesId);

        db.ContentVersions.Add(version);
        await db.SaveChangesAsync(cancellationToken);
        return new PublishResult(PublishOutcome.Created, ToDto(version));
    }

    /// <summary>Every version, newest first, without its content.</summary>
    public async Task<ContentVersionDto[]> ListVersionsAsync(CancellationToken cancellationToken)
    {
        var versions = await NewestFirst().ToListAsync(cancellationToken);
        return [.. versions.Select(ToDto)];
    }

    /// <summary>The newest version's snapshot, or null when nothing was published yet or it has no stored content.</summary>
    public async Task<ContentSnapshotResponse?> GetLatestSnapshotAsync(CancellationToken cancellationToken) =>
        await ToSnapshotAsync(await NewestFirst().FirstOrDefaultAsync(cancellationToken), cancellationToken);

    /// <summary>One version's snapshot, or null when it does not exist or has no stored content.</summary>
    public async Task<ContentSnapshotResponse?> GetSnapshotAsync(long id, CancellationToken cancellationToken) =>
        await ToSnapshotAsync(
            await db.ContentVersions.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id, cancellationToken),
            cancellationToken);

    /// <summary>
    /// Does <paramref name="version"/> hold exactly what <paramref name="request"/> sends (notes and publisher aside)? The
    /// hash alone is not enough: it covers neither display names and asset ids nor the catalog order.
    /// </summary>
    private async Task<bool> HasSameContentAsync(
        ContentVersion version, PublishContentRequest request, CancellationToken cancellationToken)
    {
        if (version.ContentHash != request.contentHash || version.SchemaVersion != request.schemaVersion)
        {
            return false;
        }

        // Both sides are written from the DTOs with the same settings, so equal text means equal values in equal order.
        return await ToSnapshotAsync(version, cancellationToken) is { } stored
            && ToJson(stored.weapons) == ToJson(request.weapons)
            && ToJson(stored.ammo) == ToJson(request.ammo ?? [])
            && ToJson(stored.rules) == ToJson(request.rules);
    }

    private static string ToJson<T>(T value) => JsonSerializer.Serialize(value, ContentJson.Stored);

    private IQueryable<ContentVersion> NewestFirst() =>
        db.ContentVersions.AsNoTracking().OrderByDescending(v => v.Id);

    private async Task<ContentSnapshotResponse?> ToSnapshotAsync(ContentVersion? version, CancellationToken cancellationToken)
    {
        if (version is null)
        {
            return null;
        }

        // A second query is safe: a version and its definitions are committed together and never change.
        var definitions = await db.ItemDefinitions.AsNoTracking()
            .Where(d => d.ContentVersionId == version.Id)
            .OrderBy(d => d.SortOrder)
            .ToListAsync(cancellationToken);

        // Every publish stores the rules. Without them this is a row from before the VersionedContent migration (or from
        // before it was rolled back), which never had, or lost, its content.
        var rules = Read<CombatRulesDto>(definitions, ItemDefinitionTypes.CombatRules).SingleOrDefault();
        if (rules is null)
        {
            return null;
        }

        return new ContentSnapshotResponse
        {
            version = ToDto(version),
            schemaVersion = version.SchemaVersion,
            weapons = Read<WeaponDefinitionDto>(definitions, ItemDefinitionTypes.Weapon),
            ammo = Read<AmmoDefinitionDto>(definitions, ItemDefinitionTypes.Ammo),
            rules = rules,
        };
    }

    private static void AddDefinitions<T>(ContentVersion version, string type, T[] items, Func<T, string> id)
    {
        for (var i = 0; i < items.Length; i++)
        {
            version.Definitions.Add(new ItemDefinition
            {
                DefinitionId = id(items[i]),
                Type = type,
                SortOrder = i,
                Data = ToJson(items[i]),
            });
        }
    }

    private static T[] Read<T>(List<ItemDefinition> definitions, string type) =>
        [.. definitions.Where(d => d.Type == type).Select(d =>
            JsonSerializer.Deserialize<T>(d.Data, ContentJson.Stored)
            ?? throw new InvalidOperationException($"Content version {d.ContentVersionId}: '{d.DefinitionId}' is null."))];

    private static ContentVersionDto ToDto(ContentVersion version) => new()
    {
        id = version.Id,
        publishedAt = version.PublishedAt.UtcDateTime.ToString(ContractFormats.DateTimeUtc, CultureInfo.InvariantCulture),
        publishedBy = version.PublishedBy,
        notes = version.Notes ?? "",
        contentHash = version.ContentHash,
    };

    /// <summary>timestamptz keeps microseconds: cut the rest now, so the publish answer equals what is read back later.</summary>
    private static DateTimeOffset UtcNowInDatabasePrecision()
    {
        var now = DateTimeOffset.UtcNow;
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }
}
