using Game.Contracts.Characters;
using Game.Contracts.GameServer;
using Game.Contracts.Items;

namespace Game.Api.Tests.Persistence;

/// <summary>Short ways to write journal entries.</summary>
internal static class Journal
{
    public const string Ammo = "ammo.556";
    public const string Rifle = "weapon.ar";
    public const string Vest = "armor.vest";
    public const string Silencer = "attachment.silencer";
    public const string LongMagazine = "attachment.magazine_large";

    public static ItemStateDto None => new() { owner = ItemOwners.None };

    public static ItemStateDto Ground(int quantity = 1, int durability = 0, string ammo = "", int rounds = 0) => new()
    {
        owner = ItemOwners.World, quantity = quantity, durability = durability, loadedAmmoId = ammo, loadedRounds = rounds,
    };

    public static ItemStateDto Pack(string character, int slot, int quantity = 1, int durability = 0, string ammo = "", int rounds = 0) => new()
    {
        owner = ItemOwners.Character, ownerId = character, container = ItemContainers.Backpack, slot = slot,
        quantity = quantity, durability = durability, loadedAmmoId = ammo, loadedRounds = rounds,
    };

    public static ItemStateDto Worn(string character, int slot, int durability = 0, string ammo = "", int rounds = 0)
    {
        var state = Pack(character, slot, 1, durability, ammo, rounds);
        state.container = ItemContainers.Equipment;
        return state;
    }

    public static ItemStateDto InStash(string account, int slot, int quantity = 1, int durability = 0) => new()
    {
        owner = ItemOwners.Stash, ownerId = account, slot = slot, quantity = quantity, durability = durability,
    };

    /// <summary>The same with these parts on it (ADR 034).</summary>
    public static ItemStateDto With(this ItemStateDto state, string parts)
    {
        state.attachments = parts;
        return state;
    }

    public static JournalEntryDto Item(string id, string definition, string reason, ItemStateDto before, ItemStateDto after) => new()
    {
        kind = JournalKinds.Item,
        item = new ItemChangeDto { itemId = id, definitionId = definition, reason = reason, before = before, after = after },
    };

    public static JournalEntryDto State(string character, float x = 1, int health = 10000) => new()
    {
        kind = JournalKinds.State, characterId = character,
        state = new CharacterStateDto { x = x, y = 2, z = 3, yaw = 90, healthCentiHp = health },
    };

    /// <summary>A checkpoint with food, water and bleeding (ADR 023 S8).</summary>
    public static JournalEntryDto State(string character, int food, int water, bool bleeding, float x = 1)
    {
        var entry = State(character, x);
        (entry.state.hasNeeds, entry.state.food, entry.state.water, entry.state.bleeding) = (true, food, water, bleeding);
        return entry;
    }

    public static JournalEntryDto Died(string character) => new() { kind = JournalKinds.Died, characterId = character };

    public static JournalEntryDto Left(string character) => new() { kind = JournalKinds.Left, characterId = character };

    /// <summary>How far a character is with a mission (ADR 039). No step: not under way.</summary>
    public static JournalEntryDto Mission(string character, string mission, int? step, string openAgainAt = "") => new()
    {
        kind = JournalKinds.Mission, characterId = character,
        mission = new MissionProgressDto { missionId = mission, started = step is not null, step = step ?? 0, openAgainAt = openAgainAt },
    };

    /// <summary>Something from the ground into a backpack: how a test gets an item into the database.</summary>
    public static JournalEntryDto Found(string id, string definition, string character, int slot, int quantity = 1, int durability = 0) =>
        Item(id, definition, ItemReasons.Pickup, Ground(quantity, durability), Pack(character, slot, quantity, durability));

    public static string NewId() => Guid.NewGuid().ToString();
}
