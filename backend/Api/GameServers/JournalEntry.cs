using System.Globalization;
using Game.Api.Data;
using Game.Contracts.Common;
using Game.Contracts.Characters;
using Game.Contracts.GameServer;
using Game.Contracts.Items;

namespace Game.Api.GameServers;

/// <summary>
/// An item at one moment, in the one form in which two can be compared. World items have no owner id here: it is always the
/// run that sends the journal. "Does not exist" is null.
/// </summary>
/// <param name="Attachments">
/// The parts on a weapon (ADR 034), ids with commas, empty for none. Null only in an entry of a game server that does not know
/// of parts, until <see cref="JournalReplay"/> puts in what is stored.
/// </param>
internal sealed record ItemValue(
    string Owner, Guid OwnerId, string? Container, int Slot, int Quantity, int Durability, string? Ammo, int Rounds,
    string? Attachments = "")
{
    public bool SameOwner(ItemValue other) => Owner == other.Owner && OwnerId == other.OwnerId;

    public bool SamePlace(ItemValue other) => SameOwner(other) && Container == other.Container && Slot == other.Slot;

    /// <summary>Equal apart from the place.</summary>
    public bool SameAmounts(ItemValue other) =>
        Quantity == other.Quantity && Durability == other.Durability && Ammo == other.Ammo && Rounds == other.Rounds
        && Attachments == other.Attachments;

    /// <summary>A stored item as <paramref name="runId"/> sees it: what lies in another run's world never matches anything.</summary>
    public static ItemValue Of(ItemInstance item, Guid runId) => new(
        item.CharacterId is not null ? ItemOwners.Character : item.StashAccountId is not null ? ItemOwners.Stash : ItemOwners.World,
        item.CharacterId ?? item.StashAccountId ?? (item.WorldRunId == runId ? Guid.Empty : item.WorldRunId!.Value),
        item.Container, item.Slot ?? 0, item.Quantity, item.Durability, item.LoadedAmmoId, item.LoadedRounds,
        item.Attachments ?? "");

    public void WriteTo(ItemInstance item, Guid runId, DateTimeOffset now)
    {
        item.CharacterId = Owner == ItemOwners.Character ? OwnerId : null;
        item.StashAccountId = Owner == ItemOwners.Stash ? OwnerId : null;
        item.WorldRunId = Owner == ItemOwners.World ? runId : null;
        item.Container = Container;
        item.Slot = Owner == ItemOwners.World ? null : Slot;
        item.Quantity = Quantity;
        item.Durability = Durability;
        item.LoadedAmmoId = Ammo;
        item.LoadedRounds = Rounds;
        item.Attachments = string.IsNullOrEmpty(Attachments) ? null : Attachments;
        item.UpdatedAt = now;
    }
}

/// <summary>One checked item change of the journal.</summary>
internal sealed record ItemEntry(
    Guid ItemId, string DefinitionId, string Reason, Guid? RelatedId, ItemValue? Before, ItemValue? After);

/// <summary>How far a character is with one mission (ADR 039): the step to do next, or when it can be started again, or neither.</summary>
internal sealed record MissionEntry(string MissionId, int? Step, DateTimeOffset? OpenAgainAt)
{
    /// <summary>More than a mission can have; the game leaves out a step it does not know.</summary>
    private const int MaxStep = 1000;

    /// <summary>Null when it makes no sense.</summary>
    public static MissionEntry? Of(MissionProgressDto? dto)
    {
        if (dto?.missionId is not { Length: <= CharacterMission.MissionIdMaxLength } id || !JournalEntry.IsDefinitionId(id)
            || (dto.started && dto.step is < 0 or > MaxStep))
        {
            return null;
        }

        DateTimeOffset? openAgainAt = null;
        if (!string.IsNullOrEmpty(dto.openAgainAt))
        {
            if (!DateTimeOffset.TryParseExact(dto.openAgainAt, ContractFormats.DateTimeUtc, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
                || at.Offset != TimeSpan.Zero)
            {
                return null;
            }

            openAgainAt = at;
        }

        return new MissionEntry(id, dto.started ? dto.step : null, openAgainAt);
    }
}

/// <summary>One journal entry after its form was checked: either an item change, or something about a character.</summary>
internal sealed record JournalEntry(string Kind, ItemEntry? Item, Guid CharacterId, CharacterStateDto? State, MissionEntry? Mission = null)
{
    private const int MaxAmount = 1_000_000;
    private const int MaxSlot = 9_999;
    private const int LastEquipmentSlot = 6;
    private const int MaxAttachments = 5;

    /// <summary>The entry, or what is wrong with it. Looks only at the entry itself, not at what is stored.</summary>
    public static (JournalEntry? Entry, string? Problem) Parse(JournalEntryDto? dto)
    {
        switch (dto?.kind)
        {
            case JournalKinds.Item:
                var (item, problem) = ParseItem(dto.item);
                return item is null ? (null, problem) : (new JournalEntry(dto.kind, item, Guid.Empty, null), null);

            case JournalKinds.State or JournalKinds.Died or JournalKinds.Left:
                return TryId(dto.characterId, out var character)
                    ? (new JournalEntry(dto.kind, null, character, dto.kind == JournalKinds.State ? dto.state : null), null)
                    : (null, "characterId is not a UUID");

            // Never a reason to refuse a batch, which stops the game server: the replay leaves out what makes no sense.
            case JournalKinds.Mission:
                return (new JournalEntry(dto.kind, null, TryId(dto.characterId, out var who) ? who : Guid.Empty, null, MissionEntry.Of(dto.mission)), null);

            default:
                return (null, "unknown kind");
        }
    }

    private static (ItemEntry? Item, string? Problem) ParseItem(ItemChangeDto? dto)
    {
        if (dto is null || !TryId(dto.itemId, out var id))
        {
            return (null, "itemId is not a UUID");
        }

        if (!IsDefinitionId(dto.definitionId))
        {
            return (null, "definitionId is not an item id");
        }

        Guid? related = null;
        if (!string.IsNullOrEmpty(dto.relatedId))
        {
            if (!TryId(dto.relatedId, out var other))
            {
                return (null, "relatedId is not a UUID");
            }

            related = other;
        }

        if (!TryState(dto.before, out var before, out var problem))
        {
            return (null, "before: " + problem);
        }

        return TryState(dto.after, out var after, out problem)
            ? (new ItemEntry(id, dto.definitionId, dto.reason ?? "", related, before, after), null)
            : (null, "after: " + problem);
    }

    private static bool TryState(ItemStateDto? dto, out ItemValue? value, out string? problem)
    {
        value = null;
        problem = null;
        var ownerId = Guid.Empty;
        string? container = null;
        var slot = 0;
        switch (dto?.owner)
        {
            case ItemOwners.None:
                return true;

            case ItemOwners.World:
                break;

            case ItemOwners.Stash:
                slot = dto.slot;
                break;

            case ItemOwners.Character:
                slot = dto.slot;
                container = dto.container switch
                {
                    ItemContainers.Equipment => ItemContainers.Equipment,
                    ItemContainers.Backpack => ItemContainers.Backpack,
                    _ => null,
                };
                if (container is null || (container == ItemContainers.Equipment && slot > LastEquipmentSlot))
                {
                    problem = "no such container or equipment slot";
                    return false;
                }

                break;

            default:
                problem = "unknown owner";
                return false;
        }

        if (dto.owner != ItemOwners.World && !TryId(dto.ownerId, out ownerId))
        {
            problem = "ownerId is not a UUID";
            return false;
        }

        if (slot is < 0 or > MaxSlot || dto.quantity is < 1 or > MaxAmount || dto.durability is < 0 or > MaxAmount
            || dto.loadedRounds is < 0 or > MaxAmount)
        {
            problem = "a number is out of range";
            return false;
        }

        if (dto.loadedRounds > 0 ? !IsDefinitionId(dto.loadedAmmoId) : !string.IsNullOrEmpty(dto.loadedAmmoId))
        {
            problem = "loadedAmmoId and loadedRounds do not belong together";
            return false;
        }

        if (!string.IsNullOrEmpty(dto.attachments) && (dto.quantity != 1 || !AreAttachments(dto.attachments)))
        {
            problem = "attachments are not the parts of one weapon";
            return false;
        }

        value = new ItemValue(dto.owner, ownerId, container, slot, dto.quantity, dto.durability,
            dto.loadedRounds > 0 ? dto.loadedAmmoId : null, dto.loadedRounds, dto.attachments);
        return true;
    }

    private static bool AreAttachments(string text) =>
        text.Split(',') is { Length: <= MaxAttachments } ids && ids.All(IsDefinitionId) && ids.Distinct().Count() == ids.Length;

    private static bool TryId(string? text, out Guid id) => Guid.TryParseExact(text, "D", out id) && id != Guid.Empty;

    /// <summary>The same rule as the game's <c>ItemCatalog</c>: lower-case words with dots between them.</summary>
    internal static bool IsDefinitionId(string? id) =>
        id is { Length: > 0 and <= ItemInstance.DefinitionIdMaxLength }
        && id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '_' or '.')
        && id.Split('.') is { Length: > 1 } words
        && words.All(w => w.Length > 0);
}
