using Game.Api.Data;
using Game.Contracts.Items;

namespace Game.Api.GameServers;

/// <summary>Stored items as contracts.</summary>
internal static class ItemMapping
{
    public static ItemDto ToDto(this ItemInstance item) => new()
    {
        itemId = item.Id.ToString(),
        definitionId = item.DefinitionId,
        container = item.Container ?? "",
        slot = item.Slot ?? 0,
        quantity = item.Quantity,
        durability = item.Durability,
        loadedAmmoId = item.LoadedAmmoId ?? "",
        loadedRounds = item.LoadedRounds,
    };

    /// <summary>In a fixed order: equipment, backpack; by slot.</summary>
    public static ItemDto[] ToDtos(this IEnumerable<ItemInstance> items) =>
        [.. items.OrderByDescending(i => i.Container, StringComparer.Ordinal).ThenBy(i => i.Slot).Select(ToDto)];
}
