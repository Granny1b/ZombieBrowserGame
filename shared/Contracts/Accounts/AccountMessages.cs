using System;

namespace Game.Contracts.Accounts
{
    /// <summary>Limits for names and passwords (ADR 010 P2), so the client can check before it sends.</summary>
    public static class AccountRules
    {
        /// <summary>Shortest account or character name.</summary>
        public const int NameMinLength = 3;

        /// <summary>Longest account or character name. Letters a-z, digits, '_' and '-'; starts with a letter.</summary>
        public const int NameMaxLength = 20;

        /// <summary>Shortest password, in characters.</summary>
        public const int PasswordMinLength = 10;

        /// <summary>Longest password, in characters.</summary>
        public const int PasswordMaxLength = 128;
    }

    /// <summary>Body of <c>POST</c> <see cref="Api.ApiRoutes.Accounts"/> (make an account) and <see cref="Api.ApiRoutes.AuthLogin"/>.</summary>
    [Serializable]
    public class CredentialsRequest
    {
        /// <summary>The account name. Upper and lower case are the same name.</summary>
        public string name;

        /// <summary>The password. Never log it.</summary>
        public string password;

        /// <summary>Making an account only: the invite code, when the server asks for one (ADR 036). Never log it.</summary>
        public string invite;
    }

    /// <summary>Body of <c>POST</c> <see cref="Api.ApiRoutes.AuthRefresh"/>.</summary>
    [Serializable]
    public class RefreshRequest
    {
        /// <summary>The refresh token of the last answer. It changes with every use.</summary>
        public string refreshToken;
    }

    /// <summary>Answer of register (201), log in and refresh (200).</summary>
    [Serializable]
    public class AuthResponse
    {
        /// <summary>The account id (UUID).</summary>
        public string accountId;

        /// <summary>The account name as it was registered.</summary>
        public string name;

        /// <summary>Send it as <c>Authorization: Bearer ...</c> to the player routes. Never to a game server.</summary>
        public string accessToken;

        /// <summary>When <see cref="accessToken"/> stops working, ISO-8601 UTC (<see cref="Common.ContractFormats.DateTimeUtc"/>).</summary>
        public string accessTokenExpiresAt;

        /// <summary>Gets the next pair of tokens. Store the new one each time; the old one gives the same answer for one more minute, then it ends the login.</summary>
        public string refreshToken;

        /// <summary>When <see cref="refreshToken"/> stops working, ISO-8601 UTC.</summary>
        public string refreshTokenExpiresAt;
    }
}
