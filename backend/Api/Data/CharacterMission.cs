namespace Game.Api.Data;

/// <summary>How far a character is with one mission (ADR 039). Table <c>character_missions</c>.</summary>
public sealed class CharacterMission
{
    public const int MissionIdMaxLength = 64;

    public Guid CharacterId { get; set; }

    /// <summary>The id text of the game's content.</summary>
    public required string MissionId { get; set; }

    /// <summary>The step to do next; null = not under way.</summary>
    public int? Step { get; set; }

    /// <summary>When it can be started again; null = now.</summary>
    public DateTimeOffset? OpenAgainAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
