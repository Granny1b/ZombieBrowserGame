using Game.Contracts.GameServer;

namespace Game.Api.Data;

/// <summary>A character. Table <c>characters</c> (ADR 010 P3). What it carries is in <see cref="ItemInstance"/>.</summary>
public sealed class Character
{
    public const int MapIdMaxLength = 64;

    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    public required string Name { get; set; }

    /// <summary>The name in lower case, unique among all characters.</summary>
    public required string NameKey { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public int Deaths { get; set; }

    /// <summary>The next life starts with a starter kit. True for a new character and after each death, false once given.</summary>
    public bool KitDue { get; set; }

    /// <summary>The last checkpoint; null = none (new or died): start at a spawn point.</summary>
    public DateTimeOffset? StateAt { get; set; }

    /// <summary>The map of the checkpoint. The numbers below mean nothing on another one.</summary>
    public string? MapId { get; set; }

    public float PosX { get; set; }

    public float PosY { get; set; }

    public float PosZ { get; set; }

    public float Yaw { get; set; }

    public int HealthCentiHp { get; set; }

    /// <summary>
    /// Food in per mille (ADR 023 S8), kept also without a checkpoint: full for a new character and after each death. The
    /// database has the same default, for the API version before this column.
    /// </summary>
    public int Food { get; set; } = GameServerRules.FullNeeds;

    /// <summary>Water in per mille, like <see cref="Food"/>.</summary>
    public int Water { get; set; } = GameServerRules.FullNeeds;

    /// <summary>It was bleeding at the last checkpoint. False for a new character and after each death.</summary>
    public bool Bleeding { get; set; }

    /// <summary>
    /// The <see cref="StateAt"/> that <see cref="Food"/>, <see cref="Water"/> and <see cref="Bleeding"/> belong to (ADR 023
    /// S8). The API version before these columns moves <see cref="StateAt"/> without them after a rollback: then the two
    /// differ and the needs are stale, so the join answer has none and the game server starts full. Null with a checkpoint:
    /// stale too. Null without one: a new life's (full), for the next checkpoint.
    /// </summary>
    public DateTimeOffset? NeedsAt { get; set; }
}
