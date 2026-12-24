using Game.Account;
using Game.Contracts.Accounts;
using Game.Contracts.Common;
using Game.Contracts.Servers;
using Game.Net;

namespace Game.UI
{
    /// <summary>What the menu says, in plain words.</summary>
    public static class MenuText
    {
        /// <summary>Why the player is in the menu and not in the game; empty when that needs no words.</summary>
        public static string Of(JoinRefusal why) => why switch
        {
            JoinRefusal.None => string.Empty,
            JoinRefusal.LoginNeeded => string.Empty,
            JoinRefusal.InWorld => "Another of your characters is still in the world. It leaves after a few seconds.",
            JoinRefusal.Banned => "This account is banned.",
            JoinRefusal.UnknownItems => "The game is being updated and does not know one of your items yet. Nothing is lost. Try again later.",
            JoinRefusal.OtherVersion => "There is a new version of the game. Load the page again to get it.",
            JoinRefusal.TakenOver => "This character is now played in another window.",
            JoinRefusal.ServerFull => "The server is full. You get in when a place is free.",
            JoinRefusal.Kicked => "An admin sent you out of the game.",
            JoinRefusal.Restarting => "The server starts again. You come back by yourself.",
            _ => "The game server is not ready.",
        };

        /// <summary>What went wrong with a request; empty for none.</summary>
        public static string Of(string code) => code switch
        {
            "" => string.Empty,
            AccountClient.NoAnswer => "No answer. Check your connection and try again.",
            ApiErrorCodes.TooManyRequests => "Too many tries. Wait a minute.",
            ApiErrorCodes.Disabled => "Accounts are switched off right now.",
            ApiErrorCodes.Unauthorized => "Please log in again.",
            ApiErrorCodes.Banned => "This account is banned.",
            ApiErrorCodes.RegistrationClosed => "New accounts are closed right now.",
            ApiErrorCodes.InviteNeeded => "A new account needs an invite code. Type it in.",
            ApiErrorCodes.InviteWrong => "That invite code is not right.",
            ApiErrorCodes.NameTaken => "That name is taken.",
            ApiErrorCodes.WrongLogin => "Wrong name or password.",
            ApiErrorCodes.TooManyCharacters => "You have as many characters as an account can have.",
            ApiErrorCodes.UnknownCharacter => "That character is not on this account.",
            ApiErrorCodes.InWorld => "A character is still in the world. It leaves after a few seconds.",
            ApiErrorCodes.ItemGone => "That item is not there any more.",
            ApiErrorCodes.NoSpace => "There is no room for it.",
            ApiErrorCodes.BackpackInUse => "Empty the backpack first.",
            _ => "That did not work. Try again.",
        };

        /// <summary>Too many tries, with the wait that the API told; 0 = it did not.</summary>
        public static string TooMany(int seconds) =>
            seconds <= 0 ? Of(ApiErrorCodes.TooManyRequests)
            : seconds <= 20 ? "Too many tries. Wait a few seconds."
            : seconds <= 60 ? "Too many tries. Wait a minute."
            : $"Too many tries. Wait {(seconds + 59) / 60} minutes.";

        /// <summary>A game server in one line; null = the player's own is not in the list.</summary>
        public static string Of(ServerDto server, string id) => server == null
            ? $"Server {id} is not there right now."
            : $"{NameOf(server)}   {(server.places > 0 ? $"{server.players} / {server.places} players" : server.players == 1 ? "1 player" : $"{server.players} players")}" +
              (IsFull(server) ? "   full" : string.Empty);

        public static bool IsFull(ServerDto server) => server.places > 0 && server.players >= server.places;

        public static string NameOf(ServerDto server)
        {
            var name = string.IsNullOrWhiteSpace(server.name) ? "Server " + server.id : server.name.Trim();
            return name.Length > 40 ? name.Substring(0, 40) : name;
        }

        /// <summary>Empty when the name is allowed.</summary>
        public static string NameProblem(string name)
        {
            name ??= string.Empty;
            if (name.Length < AccountRules.NameMinLength || name.Length > AccountRules.NameMaxLength)
            {
                return $"A name has {AccountRules.NameMinLength} to {AccountRules.NameMaxLength} letters.";
            }

            for (var i = 0; i < name.Length; i++)
            {
                var c = name[i];
                var letter = c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z';
                if (!letter && (i == 0 || !(c >= '0' && c <= '9' || c == '_' || c == '-')))
                {
                    return "A name starts with a letter and has only a-z, 0-9, _ and -.";
                }
            }

            return string.Empty;
        }

        /// <summary>Empty when the password is allowed.</summary>
        public static string PasswordProblem(string password) =>
            (password ?? string.Empty).Length < AccountRules.PasswordMinLength
                ? $"A password has at least {AccountRules.PasswordMinLength} characters."
                : password.Length > AccountRules.PasswordMaxLength
                    ? $"A password has at most {AccountRules.PasswordMaxLength} characters."
                    : string.Empty;
    }

    /// <summary>
    /// Opens the pause menu when the player lets go of the mouse. A browser takes Escape for itself, so the only sign is that
    /// the mouse is free. One that was caught for a moment only does not count: a browser refuses right after Escape. After
    /// another screen the mouse comes back when the key that closed it comes up, so the time until then does not count either.
    /// </summary>
    public struct PauseWatch
    {
        private const float CaughtSeconds = 0.5f;
        private const float FreeSeconds = 0.25f;

        private float _caught;
        private float _free;
        private bool _closing;

        /// <param name="otherScreen">A screen that needs the mouse is open, so it is free for that.</param>
        /// <param name="keyDown">Any key or mouse button is held.</param>
        /// <returns>True once: open the menu.</returns>
        public bool Step(bool locked, bool otherScreen, bool escape, bool keyDown, float seconds)
        {
            if (otherScreen)
            {
                _free = 0f;
                _closing = true;
                return false;
            }

            _closing &= keyDown && !locked;
            if (_closing && !escape)
            {
                return false;
            }

            if (locked)
            {
                _caught = _free > 0f ? seconds : _caught + seconds;
                _free = 0f;
                return false;
            }

            _free += seconds;
            if (escape || _caught >= CaughtSeconds && _free >= FreeSeconds)
            {
                this = default;
                return true;
            }

            return false;
        }
    }
}
