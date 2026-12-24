using System;

namespace Game.Contracts.Common
{
    /// <summary>
    /// Body of every error answer of the account, character, stash and game-server routes (ADR 010). The content routes
    /// have their own (<see cref="Content.ContentErrorResponse"/>).
    /// </summary>
    [Serializable]
    public class ApiErrorResponse
    {
        /// <summary>One of <see cref="ApiErrorCodes"/>: for programs.</summary>
        public string code;

        /// <summary>One sentence in English: for logs, not for players.</summary>
        public string error;

        /// <summary>
        /// With <see cref="ApiErrorCodes.TooManyRequests"/>: how long to wait, as in the Retry-After header. 0 = not told (any
        /// other code, or an older API).
        /// </summary>
        public int retryAfterSeconds;
    }

    /// <summary>Values of <see cref="ApiErrorResponse.code"/>.</summary>
    public static class ApiErrorCodes
    {
        /// <summary>400. The body is not what the route expects.</summary>
        public const string InvalidRequest = "invalid_request";

        /// <summary>429. Too many requests; wait as long as <see cref="ApiErrorResponse.retryAfterSeconds"/> says.</summary>
        public const string TooManyRequests = "too_many_requests";

        /// <summary>503. The route is switched off: the server lacks a usable secret.</summary>
        public const string Disabled = "disabled";

        /// <summary>401. Token missing, wrong, expired, or its login has ended.</summary>
        public const string Unauthorized = "unauthorized";

        /// <summary>403. The account is banned.</summary>
        public const string Banned = "banned";

        /// <summary>403. New accounts are switched off.</summary>
        public const string RegistrationClosed = "registration_closed";

        /// <summary>403. A new account needs an invite code and none was sent.</summary>
        public const string InviteNeeded = "invite_needed";

        /// <summary>403. The invite code is wrong.</summary>
        public const string InviteWrong = "invite_wrong";

        /// <summary>409. Another account or character has this name, or it belongs to the game.</summary>
        public const string NameTaken = "name_taken";

        /// <summary>401. Wrong name or password (which of the two is not told).</summary>
        public const string WrongLogin = "wrong_login";

        /// <summary>409. The account has as many characters as it may have.</summary>
        public const string TooManyCharacters = "too_many_characters";

        /// <summary>404. There is no such character on this account.</summary>
        public const string UnknownCharacter = "unknown_character";

        /// <summary>409. A character of this account is in the world, so its items belong to that game server now.</summary>
        public const string InWorld = "in_world";

        /// <summary>409. The game server is not running, or has not been heard from for a while.</summary>
        public const string ServerOffline = "server_offline";

        /// <summary>409. The item is not (or no longer) where the request needs it.</summary>
        public const string ItemGone = "item_gone";

        /// <summary>409. There is no free slot.</summary>
        public const string NoSpace = "no_space";

        /// <summary>409. The worn backpack cannot come off while something is in its extra slots.</summary>
        public const string BackpackInUse = "backpack_in_use";

        /// <summary>409. The join ticket is unknown, expired, already used, or for another server.</summary>
        public const string TicketRefused = "ticket_refused";

        /// <summary>409. The API does not have everything up to the sent journal number yet; the ticket is still good.</summary>
        public const string JournalBehind = "journal_behind";

        /// <summary>409. The run was replaced by a newer one, or counted as lost. The server must stop.</summary>
        public const string RunEnded = "run_ended";

        /// <summary>409. The batch does not continue where the API is; drop everything up to lastSeq and send the rest.</summary>
        public const string JournalOrder = "journal_order";

        /// <summary>400 or 409. The batch can never be accepted (ADR 010 P7). Do not skip it and do not repeat it.</summary>
        public const string JournalInvalid = "journal_invalid";

        /// <summary>404. Nobody has a character with this name, or there is no such account.</summary>
        public const string UnknownPlayer = "unknown_player";

        /// <summary>409. One of the two has blocked the other; also for a party with such a member in it.</summary>
        public const string Blocked = "blocked";

        /// <summary>409. The party has as many members as it may have.</summary>
        public const string PartyFull = "party_full";

        /// <summary>403. Only the party's leader may do this.</summary>
        public const string NotLeader = "not_leader";

        /// <summary>409. A member who waits in the menu is not ready. Who is offline or plays does not count, nor the leader.</summary>
        public const string NotReady = "not_ready";

        /// <summary>403. This account may not do this, for example moderate without being an admin.</summary>
        public const string NotAllowed = "not_allowed";

        /// <summary>409. The weapons were made from a version that is not the latest any more. Get the latest one and try again.</summary>
        public const string ContentOutdated = "content_outdated";
    }
}
