using System;
using Game.Contracts.Items;

namespace Game.Contracts.Characters
{
    /// <summary>A character as its owner sees it in the menu.</summary>
    [Serializable]
    public class CharacterDto
    {
        /// <summary>The character id (UUID).</summary>
        public string id;

        /// <summary>The name other players see.</summary>
        public string name;

        /// <summary>When it was made, ISO-8601 UTC (<see cref="Common.ContractFormats.DateTimeUtc"/>).</summary>
        public string createdAt;

        /// <summary>How often it died.</summary>
        public int deaths;

        /// <summary>It is on a game server now, so its items cannot be changed from the menu.</summary>
        public bool inWorld;
    }

    /// <summary>Position, direction and health of a character in the world: the checkpoint of ADR 010 P6.</summary>
    [Serializable]
    public class CharacterStateDto
    {
        /// <summary>Position, metres.</summary>
        public float x;

        /// <summary>Height, metres.</summary>
        public float y;

        /// <summary>Position, metres.</summary>
        public float z;

        /// <summary>Direction it faces, degrees.</summary>
        public float yaw;

        /// <summary>Health in hundredths of a point (100 HP = 10000), at least 1: a dead character has no state.</summary>
        public int healthCentiHp;
    }

    /// <summary>Body of <c>POST</c> <see cref="Api.ApiRoutes.Characters"/>.</summary>
    [Serializable]
    public class CreateCharacterRequest
    {
        /// <summary>Unique among all characters; same rules as account names (<see cref="Accounts.AccountRules"/>).</summary>
        public string name;
    }

    /// <summary>Answer of <c>GET</c> <see cref="Api.ApiRoutes.Characters"/>, oldest first; also of create (201) and select.</summary>
    [Serializable]
    public class CharacterListResponse
    {
        /// <summary>The account's characters.</summary>
        public CharacterDto[] characters;

        /// <summary>The one selected last; empty when there is none.</summary>
        public string selectedCharacterId;

        /// <summary>How many characters an account may have.</summary>
        public int maxCharacters;
    }

    /// <summary>Answer of <c>GET</c> <see cref="Api.ApiRoutes.Character"/>: what it carried when that was last stored.</summary>
    [Serializable]
    public class CharacterDetailsResponse
    {
        /// <summary>The character.</summary>
        public CharacterDto character;

        /// <summary>Equipment and backpack.</summary>
        public ItemDto[] items;
    }

    /// <summary>Body of <c>POST</c> <see cref="Api.ApiRoutes.CharacterJoin"/>.</summary>
    [Serializable]
    public class JoinTicketRequest
    {
        /// <summary>The game server to join, for example <c>1</c> (the number in <c>/play/1</c>).</summary>
        public string serverId;
    }

    /// <summary>Answer of <c>POST</c> <see cref="Api.ApiRoutes.CharacterJoin"/>.</summary>
    [Serializable]
    public class JoinTicketResponse
    {
        /// <summary>Hand it to the game server when connecting. Works once, on that server only.</summary>
        public string ticket;

        /// <summary>When it stops working, ISO-8601 UTC.</summary>
        public string expiresAt;

        /// <summary>The server it is for.</summary>
        public string serverId;
    }
}
