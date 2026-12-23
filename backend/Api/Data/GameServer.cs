namespace Game.Api.Data;

/// <summary>A game server, made the first time it starts. Table <c>game_servers</c>.</summary>
public sealed class GameServer
{
    public const int IdMaxLength = 32;

    public required string Id { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// One start of one game server (ADR 010 P4). Table <c>game_server_runs</c>. Its row is the lock that puts everything this
/// run does in order: journal batches, joins and the end of the run all take it first.
/// </summary>
public sealed class GameServerRun
{
    public const int BuildMaxLength = 100;

    public Guid Id { get; set; }

    public required string ServerId { get; set; }

    public required string MapId { get; set; }

    public required string Build { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    /// <summary>The published content it plays with (ADR 040); 0 = what its build has.</summary>
    public long ContentVersion { get; set; }

    /// <summary>The last batch or join, also an empty batch.</summary>
    public DateTimeOffset LastSeenAt { get; set; }

    /// <summary>The last journal entry that is stored; 0 = none.</summary>
    public long LastJournalSeq { get; set; }

    /// <summary>Null = the server's current run. At most one per server.</summary>
    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>One of <see cref="EndReasons"/>.</summary>
    public string? EndReason { get; set; }
}

/// <summary>
/// A character in the world. Table <c>world_sessions</c>. While it is open, the run is the only one that may change the
/// character and the account's stash. At most one open per account.
/// </summary>
public sealed class WorldSession
{
    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    public Guid CharacterId { get; set; }

    public Guid RunId { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>One of <see cref="EndReasons"/>.</summary>
    public string? EndReason { get; set; }
}

/// <summary>Why a run or a world session ended.</summary>
public static class EndReasons
{
    public const int MaxLength = 32;

    /// <summary>Session: the server said so in its journal.</summary>
    public const string Left = "left";

    /// <summary>The server started again.</summary>
    public const string Replaced = "replaced";

    /// <summary>The server was not heard from for too long.</summary>
    public const string Lost = "lost";
}

/// <summary>Permission to enter one server with one character, once. Table <c>join_tickets</c> (ADR 010 P5).</summary>
public sealed class JoinTicket
{
    /// <summary>SHA-256 of the ticket.</summary>
    public required byte[] Hash { get; set; }

    public Guid AccountId { get; set; }

    public Guid CharacterId { get; set; }

    public required string ServerId { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>The request that used it up; null = still good.</summary>
    public Guid? RequestId { get; set; }

    /// <summary>The world session it gave.</summary>
    public Guid? SessionId { get; set; }

    /// <summary>What that request was told, so that repeating it gives the same answer.</summary>
    public bool Resumed { get; set; }
}

/// <summary>A journal batch that was refused as wrong. Table <c>journal_refusals</c>, only for finding the bug (ADR 010 P7).</summary>
public sealed class JournalRefusal
{
    public long Id { get; set; }

    public Guid RunId { get; set; }

    public long FirstSeq { get; set; }

    public required string Error { get; set; }

    /// <summary>The whole request as JSON.</summary>
    public required string Payload { get; set; }

    public DateTimeOffset At { get; set; }
}
