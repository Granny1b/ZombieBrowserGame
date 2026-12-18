using System;

namespace Game.Contracts.Social
{
    /// <summary>
    /// Another account, as a friend, a request or a blocked one. Players only ever see character names: the account name is
    /// the login name.
    /// </summary>
    [Serializable]
    public class FriendDto
    {
        /// <summary>The account id (UUID), for <see cref="SocialAccountRequest"/>.</summary>
        public string accountId;

        /// <summary>The name of its character.</summary>
        public string characterName;

        /// <summary>In the menu or in the world. Only told about friends.</summary>
        public bool online;

        /// <summary>On a game server now. Only told about friends.</summary>
        public bool inWorld;
    }

    /// <summary>A member of the own party.</summary>
    [Serializable]
    public class PartyMemberDto
    {
        /// <summary>The account id (UUID).</summary>
        public string accountId;

        /// <summary>The name of its character.</summary>
        public string characterName;

        /// <summary>In the menu or in the world.</summary>
        public bool online;

        /// <summary>On a game server now.</summary>
        public bool inWorld;

        /// <summary>Has pressed Ready.</summary>
        public bool ready;
    }

    /// <summary>The own party.</summary>
    [Serializable]
    public class PartyDto
    {
        /// <summary>The party id (UUID); empty when the account is in none, and then nothing else here counts.</summary>
        public string id;

        /// <summary>The account that may invite, put out and start.</summary>
        public string leaderAccountId;

        /// <summary>Everybody in it, the account itself too; who came first is first.</summary>
        public PartyMemberDto[] members;

        /// <summary>Goes up by one with every start: it only tells one start from the next, <see cref="called"/> decides.</summary>
        public int startNo;

        /// <summary>The server of the last start; empty before the first.</summary>
        public string startServerId;

        /// <summary>
        /// This account is to go in now. True for 30 seconds after a start, for the leader and for everybody who waited in the
        /// menu. Ends with the next ready (yes or no), when the account is in the world, or when it is out of the party.
        /// </summary>
        public bool called;

        /// <summary>How many a party may have.</summary>
        public int maxMembers;
    }

    /// <summary>An invitation to somebody else's party.</summary>
    [Serializable]
    public class PartyInviteDto
    {
        /// <summary>The party id (UUID), for <see cref="PartyAnswerRequest"/>.</summary>
        public string partyId;

        /// <summary>The character name of who invited.</summary>
        public string fromName;

        /// <summary>When it stops working, ISO-8601 UTC (<see cref="Common.ContractFormats.DateTimeUtc"/>).</summary>
        public string expiresAt;
    }

    /// <summary>Answer of <see cref="Api.ApiRoutes.Social"/> and of every other friend and party route: how it all stands now.</summary>
    [Serializable]
    public class SocialResponse
    {
        /// <summary>The friends.</summary>
        public FriendDto[] friends;

        /// <summary>Who wants to be a friend and waits for an answer.</summary>
        public FriendDto[] requests;

        /// <summary>Who was asked and has not answered.</summary>
        public FriendDto[] sent;

        /// <summary>Who this account has blocked.</summary>
        public FriendDto[] blocked;

        /// <summary>The own party; <see cref="PartyDto.id"/> is empty when there is none.</summary>
        public PartyDto party;

        /// <summary>Invitations that still work.</summary>
        public PartyInviteDto[] invites;

        /// <summary>Ask again after this many seconds.</summary>
        public int pollSeconds;
    }

    /// <summary>Body of <c>POST</c> <see cref="Api.ApiRoutes.SocialFriendRequest"/>.</summary>
    [Serializable]
    public class SocialNameRequest
    {
        /// <summary>The name of one of the other account's characters.</summary>
        public string characterName;
    }

    /// <summary>Body of every <c>POST</c> about one other account: friend answer and remove, block and unblock, party invite, kick and leader.</summary>
    [Serializable]
    public class SocialAccountRequest
    {
        /// <summary>The other account (UUID).</summary>
        public string accountId;

        /// <summary>Only for <see cref="Api.ApiRoutes.SocialFriendAnswer"/>: yes or no.</summary>
        public bool accept;
    }

    /// <summary>Body of <c>POST</c> <see cref="Api.ApiRoutes.PartyAnswer"/>.</summary>
    [Serializable]
    public class PartyAnswerRequest
    {
        /// <summary>The party of the invitation.</summary>
        public string partyId;

        /// <summary>Yes or no.</summary>
        public bool accept;
    }

    /// <summary>Body of <c>POST</c> <see cref="Api.ApiRoutes.PartyReady"/>.</summary>
    [Serializable]
    public class PartyReadyRequest
    {
        /// <summary>Ready, or not any more.</summary>
        public bool ready;
    }

    /// <summary>Body of <c>POST</c> <see cref="Api.ApiRoutes.PartyStart"/>.</summary>
    [Serializable]
    public class PartyStartRequest
    {
        /// <summary>The game server to go to, for example <c>1</c> (as <see cref="Characters.JoinTicketRequest.serverId"/>).</summary>
        public string serverId;
    }
}
