namespace Game.Api.Ops;

// What the developer dashboard reads (ADR 022). These are the API's own types, not contracts: only the dashboard page,
// which the API serves itself, reads them. Never put a hash (password, refresh token, join ticket) in one: the tests read
// every answer and fail on any field whose name has "hash" in it.

/// <summary>The front page. <paramref name="Alerts"/>: what needs a look now, worst first (ADR 022 D7).</summary>
internal sealed record OpsOverview(
    DateTimeOffset ServerTime,
    string ApiVersion,
    int ServerLostAfterSeconds,
    OpsCounts Counts,
    IReadOnlyList<OpsRunRow> OpenRuns,
    int RefusalsLastDay,
    OpsRefusalRow? LatestRefusal,
    OpsContentRow? LatestContent,
    IReadOnlyList<OpsTable> Tables,
    IReadOnlyList<OpsAlert> Alerts,
    int ReportsLastDay);

internal sealed record OpsCounts(
    int Accounts,
    int Admins,
    int BannedNow,
    int MutedNow,
    int Characters,
    int LoginsActive,
    int InWorldNow,
    int Parties,
    int Items);

/// <summary>A table's size. <paramref name="RowsEstimate"/> is PostgreSQL's estimate (0 before the first ANALYZE).</summary>
internal sealed record OpsTable(string Name, long RowsEstimate, long Bytes);

internal sealed record OpsContentRow(int Id, DateTimeOffset PublishedAt, string PublishedBy, string? Notes);

/// <summary>A run. <paramref name="Lost"/>: open, but silent for longer than <c>ServerLostAfterSeconds</c>.</summary>
internal sealed record OpsRunRow(
    Guid Id,
    string ServerId,
    string MapId,
    string Build,
    DateTimeOffset StartedAt,
    DateTimeOffset LastSeenAt,
    long LastJournalSeq,
    DateTimeOffset? EndedAt,
    string? EndReason,
    int InWorld,
    bool Lost);

/// <summary><paramref name="Next"/> and <paramref name="NextId"/> ask for the page after this one; null = this is the last.</summary>
internal sealed record OpsRunList(IReadOnlyList<OpsRunRow> Runs, DateTimeOffset? Next, Guid? NextId);

internal sealed record OpsRunDetail(
    OpsRunRow Run,
    IReadOnlyList<OpsSessionRow> Sessions,
    bool MoreSessions,
    IReadOnlyList<OpsRefusalRow> Refusals,
    int ItemsInWorld);

/// <summary>A character in the world of a run, open or ended.</summary>
internal sealed record OpsSessionRow(
    Guid Id,
    Guid AccountId,
    string AccountName,
    Guid CharacterId,
    string CharacterName,
    Guid RunId,
    string ServerId,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    string? EndReason);

internal sealed record OpsRefusalRow(long Id, Guid RunId, long FirstSeq, string Error, DateTimeOffset At);

internal sealed record OpsRefusalList(IReadOnlyList<OpsRefusalRow> Refusals, long? Next);

/// <summary>One refused batch. <paramref name="Payload"/> is the stored request, cut after <paramref name="PayloadShownChars"/>.</summary>
internal sealed record OpsRefusalDetail(OpsRefusalRow Refusal, string ServerId, int PayloadChars, int PayloadShownChars, string Payload);

/// <summary>A hit of the player search.</summary>
internal sealed record OpsPlayerRow(
    Guid AccountId,
    string Name,
    string Role,
    DateTimeOffset CreatedAt,
    DateTimeOffset? BannedUntil,
    DateTimeOffset? MutedUntil,
    bool InWorld,
    IReadOnlyList<OpsNamed> Characters);

internal sealed record OpsPlayerList(IReadOnlyList<OpsPlayerRow> Players, bool More);

internal sealed record OpsNamed(Guid Id, string Name);

internal sealed record OpsAccountDetail(
    OpsPlayerRow Account,
    IReadOnlyList<OpsCharacterRow> Characters,
    int StashItems,
    int LoginsActive,
    DateTimeOffset? LastLogin,
    IReadOnlyList<OpsSessionRow> Sessions,
    OpsPartyRow? Party,
    IReadOnlyList<OpsRelationRow> Relations,
    IReadOnlyList<OpsModerationRow> Moderation);

internal sealed record OpsCharacterRow(
    Guid Id,
    string Name,
    DateTimeOffset CreatedAt,
    int Deaths,
    bool KitDue,
    DateTimeOffset? StateAt,
    string? MapId,
    float PosX,
    float PosY,
    float PosZ,
    int HealthCentiHp,
    int Items);

internal sealed record OpsPartyRow(Guid Id, Guid LeaderAccountId, DateTimeOffset CreatedAt, IReadOnlyList<OpsPartyMemberRow> Members);

internal sealed record OpsPartyMemberRow(Guid AccountId, string Name, bool Ready, DateTimeOffset JoinedAt);

/// <summary>
/// <paramref name="Direction"/> "out": this account made the row (its friend, its request, its block); "in": the other one
/// did. A friendship is listed once, as "out".
/// </summary>
internal sealed record OpsRelationRow(Guid AccountId, string Name, string Kind, string Direction, DateTimeOffset CreatedAt);

internal sealed record OpsModerationRow(
    long Id,
    DateTimeOffset At,
    Guid? ActorAccountId,
    string? ActorName,
    Guid TargetAccountId,
    string? TargetName,
    string Action,
    DateTimeOffset? Until,
    string Reason);

internal sealed record OpsModerationList(IReadOnlyList<OpsModerationRow> Entries, long? Next);

internal sealed record OpsItemRow(
    Guid Id,
    string DefinitionId,
    Guid? CharacterId,
    Guid? StashAccountId,
    Guid? WorldRunId,
    string? Container,
    int? Slot,
    int Quantity,
    int Durability,
    string? LoadedAmmoId,
    int LoadedRounds,
    DateTimeOffset UpdatedAt,
    string? Parts);

/// <summary>What one owner has. <paramref name="Total"/> counts all of it, <paramref name="Items"/> shows the first ones.</summary>
internal sealed record OpsItemList(string Owner, Guid OwnerId, string? OwnerName, int Total, IReadOnlyList<OpsItemRow> Items);

/// <summary>
/// One item. <paramref name="Item"/> is null once it is gone (used up, merged, destroyed). <paramref name="Names"/> names the
/// characters, accounts and runs that <paramref name="History"/> mentions.
/// </summary>
internal sealed record OpsItemDetail(
    Guid Id,
    OpsItemRow? Item,
    IReadOnlyList<OpsAuditRow> History,
    bool MoreHistory,
    IReadOnlyDictionary<Guid, string> Names);

internal sealed record OpsAuditRow(
    long Id,
    DateTimeOffset At,
    string DefinitionId,
    string Reason,
    Guid? RelatedId,
    string FromOwner,
    Guid? FromId,
    string ToOwner,
    Guid? ToId,
    int QuantityBefore,
    int QuantityAfter,
    int DurabilityBefore,
    int DurabilityAfter,
    string? LoadedAmmoBefore,
    string? LoadedAmmoAfter,
    int LoadedRoundsBefore,
    int LoadedRoundsAfter,
    bool First,
    Guid? RunId,
    long? JournalSeq,
    string? PartsBefore,
    string? PartsAfter,
    Guid ItemId);

/// <summary>
/// What came to a character and what left it between two moments (ADR 041), newest first. <paramref name="Next"/> asks for
/// the older ones; null = these are all.
/// </summary>
internal sealed record OpsItemChanges(
    Guid CharacterId,
    string? CharacterName,
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<OpsAuditRow> Changes,
    long? Next,
    IReadOnlyDictionary<Guid, string> Names);

/// <summary>A bug report in the list (ADR 041). <paramref name="Text"/> is its beginning.</summary>
internal sealed record OpsReportRow(
    Guid Id,
    DateTimeOffset At,
    Guid AccountId,
    string AccountName,
    Guid? CharacterId,
    string? CharacterName,
    string Text,
    string? MapId,
    string Build,
    float FramesPerSecond,
    bool HasPicture,
    bool HasLog);

internal sealed record OpsReportList(IReadOnlyList<OpsReportRow> Reports, DateTimeOffset? Next, Guid? NextId);

/// <summary>One bug report. The picture has its own route; <paramref name="Content"/> is the fingerprint of the client's content.</summary>
internal sealed record OpsReportDetail(
    OpsReportRow Report,
    string Text,
    float X,
    float Y,
    float Z,
    string Content,
    string Device,
    Guid? RunId,
    string? Log);
