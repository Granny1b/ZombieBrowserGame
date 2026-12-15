namespace Game.Api.Data;

/// <summary>
/// One definition of a published content version. Table <c>item_definitions</c> (ADR 005 W15), key
/// (<see cref="ContentVersionId"/>, <see cref="DefinitionId"/>). Insert only: every publish writes a full snapshot.
/// </summary>
public sealed class ItemDefinition
{
    public const int DefinitionIdMaxLength = 64;
    public const int TypeMaxLength = 32;

    public int ContentVersionId { get; set; }

    /// <summary>The definition's string id, for example <c>weapon.ar_carbine</c>.</summary>
    public required string DefinitionId { get; set; }

    /// <summary>One of <see cref="ItemDefinitionTypes"/>; tells which DTO <see cref="Data"/> is.</summary>
    public required string Type { get; set; }

    /// <summary>
    /// Position within its type in the published catalog. A weapon's catalog index goes on the game's wire, so a
    /// snapshot must come back in the same order, and neither the key nor <c>jsonb</c> keeps it.
    /// </summary>
    public int SortOrder { get; set; }

    /// <summary>
    /// The DTO as JSON (<c>jsonb</c>). PostgreSQL keeps the values, not the key order or whitespace: compare
    /// snapshots by value, never as text.
    /// </summary>
    public required string Data { get; set; }
}

/// <summary>Values of <see cref="ItemDefinition.Type"/>.</summary>
public static class ItemDefinitionTypes
{
    /// <summary><see cref="Contracts.Content.WeaponDefinitionDto"/>.</summary>
    public const string Weapon = "weapon";

    /// <summary><see cref="Contracts.Content.AmmoDefinitionDto"/>.</summary>
    public const string Ammo = "ammo";

    /// <summary>
    /// <see cref="Contracts.Content.CombatRulesDto"/>, exactly one row per version with id <see cref="CombatRulesId"/>.
    /// Not an item, but part of the content hash, so it belongs to the same snapshot.
    /// </summary>
    public const string CombatRules = "combat_rules";

    /// <summary>The <see cref="ItemDefinition.DefinitionId"/> of the combat rules.</summary>
    public const string CombatRulesId = "rules.combat";
}
