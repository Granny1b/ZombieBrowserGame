using Game.Contracts.Accounts;

namespace Game.Api.Accounts;

/// <summary>
/// Rules for account and character names. Only plain letters, so that nobody can look like somebody else with a letter from
/// another alphabet.
/// </summary>
internal static class Names
{
    public const string Rule = "A name has 3 to 20 characters: letters a-z, digits, '_' and '-', starting with a letter.";

    public static bool IsValid(string? name) =>
        name is { Length: >= AccountRules.NameMinLength and <= AccountRules.NameMaxLength }
        && char.IsAsciiLetter(name[0])
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    /// <summary>
    /// Nobody can call a new character like this, because in the chat and the list of kills it would look as if the game
    /// itself spoke. Characters from before keep their name.
    /// </summary>
    public static bool IsReserved(string name) => KeyOf(name) is "you" or "server" or "system" or "admin" or "moderator" or "zombie";

    /// <summary>Two names with the same key are the same name.</summary>
    public static string KeyOf(string name) => name.ToLowerInvariant();
}
