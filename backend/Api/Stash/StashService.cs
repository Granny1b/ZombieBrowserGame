using Game.Api.Data;
using Game.Api.GameServers;
using Game.Contracts.Common;
using Game.Contracts.Items;
using Game.Contracts.Stash;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Game.Api.Stash;

/// <summary>The stash from the main menu (ADR 010 P8). In the world it is changed by the journal.</summary>
internal sealed class StashService(
    AppDbContext db, RunService runs, TimeProvider time, IOptionsMonitor<PersistenceOptions> options)
{
    /// <summary>
    /// The backpack slots a character has without wearing a pack (<c>CarrySettings.BaseSlots</c>, ADR 007 "Starting
    /// values"). The API knows no backpacks, so from the menu it uses no others.
    /// </summary>
    public const int BaseBackpackSlots = 8;

    /// <summary><c>EquipSlot.Backpack</c>.</summary>
    private const int WornBackpackSlot = 6;

    public async Task<StashResponse> GetAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var items = await db.ItemInstances.AsNoTracking().Where(i => i.StashAccountId == accountId).ToListAsync(cancellationToken);
        return new StashResponse { slots = options.CurrentValue.StashSlots, items = items.ToDtos() };
    }

    /// <summary>
    /// Moves one whole item between a character and the stash. Gives the item in its new place, also when it was there
    /// already (a repeated request), or an error code.
    /// </summary>
    public async Task<(ItemDto? Item, string? Error)> MoveAsync(
        Guid accountId, Guid characterId, Guid itemId, bool deposit, CancellationToken cancellationToken)
    {
        await runs.EndLostRunOfAsync(accountId, caller: null, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // With the account locked and nobody in the world, nothing else can change these items (ADR 010 P4).
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM accounts WHERE id = {accountId} FOR UPDATE", cancellationToken);
        if (!await db.Characters.AnyAsync(c => c.Id == characterId && c.AccountId == accountId, cancellationToken))
        {
            return (null, ApiErrorCodes.UnknownCharacter);
        }

        if (await db.WorldSessions.AnyAsync(s => s.AccountId == accountId && s.EndedAt == null, cancellationToken))
        {
            return (null, ApiErrorCodes.InWorld);
        }

        var item = await db.ItemInstances.SingleOrDefaultAsync(
            i => i.Id == itemId && (i.CharacterId == characterId || i.StashAccountId == accountId), cancellationToken);
        if (item is null)
        {
            return (null, ApiErrorCodes.ItemGone);
        }

        if (item.StashAccountId is not null == deposit)
        {
            return (item.ToDto(), null);
        }

        if (deposit && item is { Container: ItemContainers.Equipment, Slot: WornBackpackSlot }
            && await db.ItemInstances.AnyAsync(
                i => i.CharacterId == characterId && i.Container == ItemContainers.Backpack && i.Slot >= BaseBackpackSlots,
                cancellationToken))
        {
            return (null, ApiErrorCodes.BackpackInUse);
        }

        var there = deposit
            ? db.ItemInstances.Where(i => i.StashAccountId == accountId)
            : db.ItemInstances.Where(i => i.CharacterId == characterId && i.Container == ItemContainers.Backpack);
        var taken = await there.Select(i => i.Slot!.Value).ToListAsync(cancellationToken);
        var slots = deposit ? options.CurrentValue.StashSlots : BaseBackpackSlots;
        var slot = Enumerable.Range(0, slots).Except(taken).DefaultIfEmpty(-1).First();
        if (slot < 0)
        {
            return (null, ApiErrorCodes.NoSpace);
        }

        var now = time.GetUtcNow();
        item.CharacterId = deposit ? null : characterId;
        item.StashAccountId = deposit ? accountId : null;
        item.Container = deposit ? null : ItemContainers.Backpack;
        item.Slot = slot;
        item.UpdatedAt = now;
        db.ItemAudit.Add(new ItemAuditEntry
        {
            ItemId = item.Id,
            DefinitionId = item.DefinitionId,
            Reason = ItemReasons.Move,
            FromOwner = deposit ? ItemOwners.Character : ItemOwners.Stash,
            FromId = deposit ? characterId : accountId,
            ToOwner = deposit ? ItemOwners.Stash : ItemOwners.Character,
            ToId = deposit ? accountId : characterId,
            QuantityBefore = item.Quantity,
            QuantityAfter = item.Quantity,
            DurabilityBefore = item.Durability,
            DurabilityAfter = item.Durability,
            LoadedAmmoBefore = item.LoadedAmmoId,
            LoadedAmmoAfter = item.LoadedAmmoId,
            LoadedRoundsBefore = item.LoadedRounds,
            LoadedRoundsAfter = item.LoadedRounds,
            AttachmentsBefore = item.Attachments,
            AttachmentsAfter = item.Attachments,
            At = now,
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (item.ToDto(), null);
    }
}
