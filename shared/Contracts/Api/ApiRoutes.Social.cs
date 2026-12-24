namespace Game.Contracts.Api
{
    // Friends, party and lobby, and what a game server asks about its players (master plan F12).
    public static partial class ApiRoutes
    {
        // ---- Friends and party. Player token. Every answer is the whole Social.SocialResponse.

        /// <summary>GET. Friends, requests, party and invitations (<see cref="Social.SocialResponse"/>). Asking also counts as being online.</summary>
        public const string Social = Prefix + "/social";

        /// <summary>POST. Asks somebody to be a friend. <see cref="Social.SocialNameRequest"/>, <see cref="Social.SocialResponse"/>.</summary>
        public const string SocialFriendRequest = Social + "/friends/request";

        /// <summary>POST. Accepts or refuses a friend request. <see cref="Social.SocialAccountRequest"/>, <see cref="Social.SocialResponse"/>.</summary>
        public const string SocialFriendAnswer = Social + "/friends/answer";

        /// <summary>POST. Ends a friendship, or takes back an own request. <see cref="Social.SocialAccountRequest"/>, <see cref="Social.SocialResponse"/>.</summary>
        public const string SocialFriendRemove = Social + "/friends/remove";

        /// <summary>POST. Blocks an account, which also ends a friendship. <see cref="Social.SocialAccountRequest"/>, <see cref="Social.SocialResponse"/>.</summary>
        public const string SocialBlock = Social + "/block";

        /// <summary>POST. Takes a block away. <see cref="Social.SocialAccountRequest"/>, <see cref="Social.SocialResponse"/>.</summary>
        public const string SocialUnblock = Social + "/unblock";

        /// <summary>Common prefix of the party routes; not a route itself.</summary>
        public const string PartyPrefix = Prefix + "/party";

        /// <summary>POST. Invites somebody, and makes the party if there is none. <see cref="Social.SocialAccountRequest"/>, <see cref="Social.SocialResponse"/>.</summary>
        public const string PartyInvite = PartyPrefix + "/invite";

        /// <summary>POST. Accepts or refuses an invitation. <see cref="Social.PartyAnswerRequest"/>, <see cref="Social.SocialResponse"/>.</summary>
        public const string PartyAnswer = PartyPrefix + "/answer";

        /// <summary>POST. Leaves the party. No body, <see cref="Social.SocialResponse"/>.</summary>
        public const string PartyLeave = PartyPrefix + "/leave";

        /// <summary>POST. Leader only: puts a member out. <see cref="Social.SocialAccountRequest"/>, <see cref="Social.SocialResponse"/>.</summary>
        public const string PartyKick = PartyPrefix + "/kick";

        /// <summary>POST. Leader only: makes another member the leader. <see cref="Social.SocialAccountRequest"/>, <see cref="Social.SocialResponse"/>.</summary>
        public const string PartyLeader = PartyPrefix + "/leader";

        /// <summary>POST. Ready, or not any more. <see cref="Social.PartyReadyRequest"/>, <see cref="Social.SocialResponse"/>.</summary>
        public const string PartyReady = PartyPrefix + "/ready";

        /// <summary>POST. Leader only, when every other member who waits in the menu is ready: they all go to one server. <see cref="Social.PartyStartRequest"/>, <see cref="Social.SocialResponse"/>.</summary>
        public const string PartyStart = PartyPrefix + "/start";

        // ---- Game servers. Service token; not reachable through the public site.

        /// <summary>GET. The standing of everybody who is in the world of this run (<see cref="GameServer.RunPlayersResponse"/>); replace <c>{id}</c> with the run.</summary>
        public const string GameServerPlayers = GameServerRuns + "/{id}/players";

        /// <summary>POST. Mutes or bans an account for an admin who plays in this run. <see cref="GameServer.ModerationRequest"/>, <see cref="GameServer.ModerationResponse"/>.</summary>
        public const string GameServerModeration = GameServerRuns + "/{id}/moderation";

        /// <summary>
        /// POST. The bans and mutes that still last, for an admin who plays in this run (ADR 045). <see cref="GameServer.BanListRequest"/>,
        /// <see cref="GameServer.BanListResponse"/>. An older API answers 404 without a code.
        /// </summary>
        public const string GameServerBans = GameServerRuns + "/{id}/bans";
    }
}
