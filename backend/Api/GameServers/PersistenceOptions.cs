namespace Game.Api.GameServers;

/// <summary>Settings from the "Persistence" section (ADR 010, "Owner decisions" and P4).</summary>
public sealed class PersistenceOptions
{
    public const string SectionName = "Persistence";

    /// <summary>Most characters one account may have. <c>CHARACTERS_PER_ACCOUNT</c>.</summary>
    public int CharactersPerAccount { get; set; } = 3;

    /// <summary>Slots of every stash. <c>STASH_SLOTS</c>. Lowering it deletes nothing: what is above it can only come out.</summary>
    public int StashSlots { get; set; } = 200;

    /// <summary>A game server that has been silent this long no longer keeps its players' characters locked.</summary>
    public int ServerLostAfterSeconds { get; set; } = 120;
}
