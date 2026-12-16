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
}
