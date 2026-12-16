using System.Globalization;
using Game.Api.Accounts;
using Game.Api.Data;
using Game.Api.GameServers;
using Game.Contracts.Characters;
using Game.Contracts.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Game.Api.Characters;

/// <summary>The characters of one account, for the menu (ADR 010 P1, P5).</summary>
internal sealed class CharacterService(
    AppDbContext db, RunService runs, TimeProvider time, IOptionsMonitor<PersistenceOptions> options)
{
    public async Task<CharacterListResponse> ListAsync(Guid accountId, CancellationToken cancellationToken)
    {
        await runs.EndLostRunOfAsync(accountId, caller: null, cancellationToken);
        var characters = await db.Characters.AsNoTracking().Where(c => c.AccountId == accountId)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).ToListAsync(cancellationToken);
        var inWorld = await InWorldAsync(accountId, cancellationToken);
        var selected = await db.Accounts.Where(a => a.Id == accountId).Select(a => a.SelectedCharacterId)
            .SingleAsync(cancellationToken);
        return new CharacterListResponse
        {
            characters = [.. characters.Select(c => ToDto(c, inWorld))],
            selectedCharacterId = selected?.ToString() ?? "",
            maxCharacters = options.CurrentValue.CharactersPerAccount,
        };
    }

    /// <summary>Null when the account has no such character.</summary>
    public async Task<CharacterDetailsResponse?> GetAsync(Guid accountId, Guid characterId, CancellationToken cancellationToken)
    {
        await runs.EndLostRunOfAsync(accountId, caller: null, cancellationToken);
        var character = await db.Characters.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == characterId && c.AccountId == accountId, cancellationToken);
        if (character is null)
        {
            return null;
        }

        var items = await db.ItemInstances.AsNoTracking().Where(i => i.CharacterId == characterId).ToListAsync(cancellationToken);
        return new CharacterDetailsResponse
        {
            character = ToDto(character, await InWorldAsync(accountId, cancellationToken)),
            items = items.ToDtos(),
        };
    }

    /// <summary>Makes a character and selects it. <paramref name="name"/> was checked. Null = done, else an error code.</summary>
    public async Task<string?> CreateAsync(Guid accountId, string name, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Locked, so that two requests at once cannot both be "the last one allowed".
        var account = (await db.Accounts.FromSql($"SELECT * FROM accounts WHERE id = {accountId} FOR UPDATE")
            .ToListAsync(cancellationToken)).Single();
        if (await db.Characters.CountAsync(c => c.AccountId == accountId, cancellationToken) >= options.CurrentValue.CharactersPerAccount)
        {
            return ApiErrorCodes.TooManyCharacters;
        }

        var character = new Character
        {
            Id = Guid.NewGuid(),
            AccountId = accountId,
            Name = name,
            NameKey = Names.KeyOf(name),
            CreatedAt = time.GetUtcNow(),
            KitDue = true,
        };
        db.Characters.Add(character);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return ApiErrorCodes.NameTaken;
        }

        account.SelectedCharacterId = character.Id;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    /// <summary>False when the account has no such character.</summary>
    public async Task<bool> SelectAsync(Guid accountId, Guid characterId, CancellationToken cancellationToken) =>
        await db.Accounts
            .Where(a => a.Id == accountId && db.Characters.Any(c => c.Id == characterId && c.AccountId == accountId))
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.SelectedCharacterId, characterId), cancellationToken) == 1;

    /// <summary>The account's character that is in the world, if any: there can be only one.</summary>
    private Task<Guid?> InWorldAsync(Guid accountId, CancellationToken cancellationToken) =>
        db.WorldSessions.Where(s => s.AccountId == accountId && s.EndedAt == null)
            .Select(s => (Guid?)s.CharacterId).SingleOrDefaultAsync(cancellationToken);

    private static CharacterDto ToDto(Character character, Guid? inWorld) => new()
    {
        id = character.Id.ToString(),
        name = character.Name,
        createdAt = character.CreatedAt.UtcDateTime.ToString(ContractFormats.DateTimeUtc, CultureInfo.InvariantCulture),
        deaths = character.Deaths,
        inWorld = character.Id == inWorld,
    };
}
