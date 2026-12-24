namespace Game.Api.Data;

/// <summary>
/// One living item or stack. Table <c>item_instances</c> (ADR 010 P3). The id is the key, so an item has one row, and a check
/// constraint demands exactly one of the three owners. One thing per slot is a deferred unique constraint, which EF Core
/// cannot describe: it is written by hand in the migration.
/// </summary>
public sealed class ItemInstance
{
    public const int DefinitionIdMaxLength = 64;
    public const int ContainerMaxLength = 16;

    /// <summary>Five ids and the commas between them.</summary>
    public const int AttachmentsMaxLength = 5 * DefinitionIdMaxLength + 4;

    /// <summary>The UUID the game server gave it.</summary>
    public Guid Id { get; set; }

    public required string DefinitionId { get; set; }

    public Guid? CharacterId { get; set; }

    public Guid? StashAccountId { get; set; }

    /// <summary>It lies in the world of this run: on the ground, in a crate or on a body.</summary>
    public Guid? WorldRunId { get; set; }

    /// <summary>One of <see cref="Contracts.Items.ItemContainers"/> when a character has it, else null.</summary>
    public string? Container { get; set; }

    /// <summary>Null in the world.</summary>
    public int? Slot { get; set; }

    public int Quantity { get; set; }

    public int Durability { get; set; }

    /// <summary>Null when <see cref="LoadedRounds"/> is 0.</summary>
    public string? LoadedAmmoId { get; set; }

    public int LoadedRounds { get; set; }

    /// <summary>The parts on a weapon (ADR 034), as in <see cref="Contracts.Items.ItemStateDto.attachments"/>. Null = none.</summary>
    public string? Attachments { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// What happened to an item. Table <c>item_audit</c>; insert only. A move between slots of one owner is not in it (ADR 007
/// I10).
/// </summary>
public sealed class ItemAuditEntry
{
    public const int ReasonMaxLength = 32;
    public const int OwnerMaxLength = 16;

    public long Id { get; set; }

    public Guid ItemId { get; set; }

    public required string DefinitionId { get; set; }

    /// <summary>One of <see cref="Contracts.Items.ItemReasons"/>.</summary>
    public required string Reason { get; set; }

    /// <summary>The other item of a split, merge, load or unload.</summary>
    public Guid? RelatedId { get; set; }

    /// <summary>One of <see cref="Contracts.Items.ItemOwners"/>.</summary>
    public required string FromOwner { get; set; }

    /// <summary>The character, the account or the run; null for "none".</summary>
    public Guid? FromId { get; set; }

    public required string ToOwner { get; set; }

    public Guid? ToId { get; set; }

    public int QuantityBefore { get; set; }

    public int QuantityAfter { get; set; }

    public int DurabilityBefore { get; set; }

    public int DurabilityAfter { get; set; }

    public string? LoadedAmmoBefore { get; set; }

    public string? LoadedAmmoAfter { get; set; }

    public int LoadedRoundsBefore { get; set; }

    public int LoadedRoundsAfter { get; set; }

    public string? AttachmentsBefore { get; set; }

    public string? AttachmentsAfter { get; set; }

    /// <summary>The first row of this item. Unique per item, so an id can never be used for a second one.</summary>
    public bool First { get; set; }

    /// <summary>The run that reported it; null = done in the menu.</summary>
    public Guid? RunId { get; set; }

    /// <summary>The journal entry; null = done by the API.</summary>
    public long? JournalSeq { get; set; }

    public DateTimeOffset At { get; set; }
}
