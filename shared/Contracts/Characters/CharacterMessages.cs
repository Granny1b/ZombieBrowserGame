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

    /// <summary>
    /// Position, direction, health and needs of a character in the world: the checkpoint of ADR 010 P6, with food, water and
    /// bleeding of ADR 023 S8.
    /// </summary>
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

        /// <summary>
        /// <see cref="food"/>, <see cref="water"/> and <see cref="bleeding"/> are set. False from a game server that is older
        /// than them: then the API keeps what it has, because JSON has no "missing" and a 0 would mean starving.
        /// </summary>
        public bool hasNeeds;

        /// <summary>Food in per mille, 0 (empty) to <see cref="GameServer.GameServerRules.FullNeeds"/> (full); only with <see cref="hasNeeds"/>.</summary>
        public int food;

        /// <summary>Water in per mille, 0 (empty) to <see cref="GameServer.GameServerRules.FullNeeds"/> (full); only with <see cref="hasNeeds"/>.</summary>
        public int water;

        /// <summary>It bleeds until a bandage or a medkit stops it; only with <see cref="hasNeeds"/>.</summary>
        public bool bleeding;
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

        /// <summary>The published content that server plays with (ADR 040): load it before connecting. 0 = what the build has.</summary>
        public long contentVersion;
    }
}
