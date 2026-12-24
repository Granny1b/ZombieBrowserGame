namespace Game.Api.Data;

/// <summary>
/// What one account is to another. Table <c>account_relations</c> (ADR 019). A friendship is two rows, one each way; a
/// request and a block are one row, from the account that did it.
/// </summary>
public sealed class AccountRelation
{
    public Guid AccountId { get; set; }

    public Guid OtherAccountId { get; set; }

    /// <summary>One of <see cref="RelationKinds"/>.</summary>
    public required string Kind { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Values of <see cref="AccountRelation.Kind"/>.</summary>
public static class RelationKinds
{
    public const int MaxLength = 16;

    /// <summary>The account asked the other one to be friends.</summary>
    public const string Requested = "requested";

    public const string Friend = "friend";

    /// <summary>The account does not want to hear from the other one.</summary>
    public const string Blocked = "blocked";
}

/// <summary>Players who start together. Table <c>parties</c> (ADR 019). Its row is the lock for everything about the party.</summary>
public sealed class Party
{
    public Guid Id { get; set; }

    /// <summary>Always one of the members.</summary>
    public Guid LeaderAccountId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>How often the leader has pressed start. A higher number than before tells the members to join.</summary>
    public int StartNo { get; set; }

    /// <summary>The server of the last start; null = never started.</summary>
    public string? StartServerId { get; set; }
}

/// <summary>Who is in which party. Table <c>party_members</c>. The account is the key, so nobody is in two parties.</summary>
public sealed class PartyMember
{
    public Guid AccountId { get; set; }

    public Guid PartyId { get; set; }

    public DateTimeOffset JoinedAt { get; set; }

    public bool Ready { get; set; }
}

/// <summary>Permission to join a party. Table <c>party_invites</c>.</summary>
public sealed class PartyInvite
{
    public Guid PartyId { get; set; }

    public Guid AccountId { get; set; }

    public Guid InvitedBy { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>
/// Who muted, banned or promoted whom, and who published weapons from inside the game. Table <c>moderation_log</c>, insert only. Without foreign keys: it has to outlive
/// whatever it talks about.
/// </summary>
public sealed class ModerationLogEntry
{
    public const int ActionMaxLength = 16;
    public const int ReasonMaxLength = 200;

    /// <summary>
    /// <see cref="Action"/> of an admin who published weapons in the game (ADR 045); actor and target are both the admin. Only
    /// here, because everybody can read the content versions.
    /// </summary>
    public const string PublishWeapons = "publish_weapons";

    public long Id { get; set; }

    public DateTimeOffset At { get; set; }

    /// <summary>The admin who did it; null = somebody with access to the machine, through the role command.</summary>
    public Guid? ActorAccountId { get; set; }

    public Guid TargetAccountId { get; set; }

    public required string Action { get; set; }

    public DateTimeOffset? Until { get; set; }

    public required string Reason { get; set; }
}
