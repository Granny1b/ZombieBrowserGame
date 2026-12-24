using System;

namespace Game.Contracts.GameServer
{
    /// <summary>Values of <see cref="PlayerStandingDto.role"/>. Empty or unknown counts as <see cref="Player"/>.</summary>
    public static class PlayerRoles
    {
        /// <summary>Everybody.</summary>
        public const string Player = "player";

        /// <summary>May use the admin panel in the game. Only given by a command on the API's machine, never over HTTP.</summary>
        public const string Admin = "admin";
    }

    /// <summary>
    /// What an account may do right now, and with whom it plays. A missing one, or one with empty fields (an API that does not
    /// know it yet), is an ordinary player without a party.
    /// </summary>
    [Serializable]
    public class PlayerStandingDto
    {
        /// <summary>The account id (UUID).</summary>
        public string accountId;

        /// <summary>The character it plays (UUID).</summary>
        public string characterId;

        /// <summary>One of <see cref="PlayerRoles"/>.</summary>
        public string role;

        /// <summary>The party of the account (UUID); empty when it is in none.</summary>
        public string partyId;

        /// <summary>It may not write in the chat until then, ISO-8601 UTC; empty, or a time that has passed, when it may.</summary>
        public string mutedUntil;

        /// <summary>It may not play until then, ISO-8601 UTC; empty, or a time that has passed, when it may.</summary>
        public string bannedUntil;

        /// <summary>
        /// Characters in the same run that it blocked or that blocked it (ADR 042). An older API sends none.
        /// </summary>
        public string[] apartFrom;
    }

    /// <summary>Answer of <c>GET</c> <see cref="Api.ApiRoutes.GameServerPlayers"/>.</summary>
    [Serializable]
    public class RunPlayersResponse
    {
        /// <summary>Every character that is in the world of this run, banned ones too.</summary>
        public PlayerStandingDto[] players;
    }

    /// <summary>Values of <see cref="ModerationRequest.action"/>. With 0 minutes each of them ends what was given before.</summary>
    public static class ModerationActions
    {
        /// <summary>The account may not write in the chat.</summary>
        public const string Mute = "mute";

        /// <summary>The account may not play.</summary>
        public const string Ban = "ban";
    }

    /// <summary>Body of <c>POST</c> <see cref="Api.ApiRoutes.GameServerModeration"/>. The API checks the actor's role itself.</summary>
    [Serializable]
    public class ModerationRequest
    {
        /// <summary>The admin who does it. Has to be in the world of this run.</summary>
        public string actorAccountId;

        /// <summary>
        /// The account it is done to; never an admin. With 0 <see cref="minutes"/> any account (ADR 045), else one that is or was
        /// in this run.
        /// </summary>
        public string targetAccountId;

        /// <summary>One of <see cref="ModerationActions"/>.</summary>
        public string action;

        /// <summary>How long, counted from now; 0 = it ends now. Ending what is not there changes nothing and is no error.</summary>
        public int minutes;

        /// <summary>Why, for the records; at most <see cref="GameServerRules.MaxReasonLength"/> characters. May be empty.</summary>
        public string reason;
    }

    /// <summary>Answer of <c>POST</c> <see cref="Api.ApiRoutes.GameServerModeration"/>: how the account stands now.</summary>
    [Serializable]
    public class ModerationResponse
    {
        /// <summary>The account it was done to.</summary>
        public string targetAccountId;

        /// <summary>As <see cref="PlayerStandingDto.mutedUntil"/>.</summary>
        public string mutedUntil;

        /// <summary>As <see cref="PlayerStandingDto.bannedUntil"/>.</summary>
        public string bannedUntil;
    }
}
