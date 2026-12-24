using System;
using Game.Contracts.Content;

namespace Game.Contracts.GameServer
{
    /// <summary>
    /// Body of <c>POST</c> <see cref="Api.ApiRoutes.GameServerContentWeapons"/> (ADR 045): an admin in the world of this run
    /// publishes the weapons. The API checks the admin itself. Answer: <see cref="PublishContentResponse"/>.
    /// </summary>
    [Serializable]
    public class RunPublishRequest
    {
        /// <summary>The admin who does it. Has to be in the world of this run.</summary>
        public string actorAccountId;

        /// <summary>
        /// The whole catalog. <see cref="PublishContentRequest.publishedBy"/> and <see cref="PublishContentRequest.notes"/> are
        /// ignored: everybody can read them, so the API writes its own words.
        /// </summary>
        public PublishContentRequest content;
    }

    /// <summary>Body of <c>POST</c> <see cref="Api.ApiRoutes.GameServerBans"/>. The API checks the actor's role itself.</summary>
    [Serializable]
    public class BanListRequest
    {
        /// <summary>The admin who asks. Has to be in the world of this run.</summary>
        public string actorAccountId;
    }

    /// <summary>One ban or mute that still lasts. An account that has both is in the list twice.</summary>
    [Serializable]
    public class BanDto
    {
        /// <summary>The account (UUID), for <see cref="ModerationRequest.targetAccountId"/>.</summary>
        public string accountId;

        /// <summary>Its characters, the oldest first; empty when it has none. Never the account's name: that is half of a login.</summary>
        public string[] characterNames;

        /// <summary>One of <see cref="ModerationActions"/>.</summary>
        public string action;

        /// <summary>When it ends, ISO-8601 UTC.</summary>
        public string until;

        /// <summary>When it was given, ISO-8601 UTC; empty when that was not written down.</summary>
        public string givenAt;

        /// <summary>Why; may be empty.</summary>
        public string reason;
    }

    /// <summary>Answer of <c>POST</c> <see cref="Api.ApiRoutes.GameServerBans"/>.</summary>
    [Serializable]
    public class BanListResponse
    {
        /// <summary>The last given first, at most <see cref="GameServerRules.MaxBansListed"/>. Also of players who were never in this run.</summary>
        public BanDto[] bans;

        /// <summary>There are more than these.</summary>
        public bool more;
    }
}
