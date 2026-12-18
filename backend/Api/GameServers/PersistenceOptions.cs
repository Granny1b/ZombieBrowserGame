using System.ComponentModel.DataAnnotations;

namespace Game.Api.GameServers;

/// <summary>Settings from the "Persistence" section (ADR 010, "Owner decisions" and P4).</summary>
public sealed class PersistenceOptions
{
    public const string SectionName = "Persistence";

    /// <summary>Most characters one account may have. <c>CHARACTERS_PER_ACCOUNT</c>.</summary>
    public int CharactersPerAccount { get; set; } = 3;

    /// <summary>
    /// Slots of every stash. <c>STASH_SLOTS</c>. Lowering it deletes nothing: what is above it can only come out. At most
    /// <see cref="MaxStashSlots"/>: the game server keeps a stash slot in one byte, with 255 for "none", so a larger stash
    /// would show different things in the menu and at the chest. The API does not start with more.
    /// </summary>
    [Range(1, MaxStashSlots, ErrorMessage = "STASH_SLOTS must be between 1 and 254: the game cannot show more.")]
    public int StashSlots { get; set; } = 200;

    public const int MaxStashSlots = 254;

    /// <summary>A game server that has been silent this long no longer keeps its players' characters locked.</summary>
    public int ServerLostAfterSeconds { get; set; } = 120;
}
