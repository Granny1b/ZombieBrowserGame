using System;

namespace Game.Contracts.Reports
{
    /// <summary>Limits of a bug report (ADR 041), so the client can keep to them before it sends.</summary>
    public static class ReportRules
    {
        /// <summary>Longest <see cref="ReportRequest.text"/>, in characters.</summary>
        public const int MaxTextLength = 1000;

        /// <summary>Longest <see cref="ReportRequest.log"/>, in characters.</summary>
        public const int MaxLogLength = 40000;

        /// <summary>Largest picture, in bytes before base64.</summary>
        public const int MaxPictureBytes = 250 * 1024;

        /// <summary>Largest body, in bytes.</summary>
        public const int MaxBodyBytes = 512 * 1024;
    }

    /// <summary>Body of <c>POST</c> <see cref="Api.ApiRoutes.Reports"/>. The client takes addresses and secrets out before it sends.</summary>
    [Serializable]
    public class ReportRequest
    {
        /// <summary>
        /// The report's id (UUID), made by the client when the player begins: sending the same one again stores nothing twice.
        /// Empty: the API makes one.
        /// </summary>
        public string id;

        /// <summary>What the player wrote.</summary>
        public string text;

        /// <summary>The character it plays; empty in the menu.</summary>
        public string characterId;

        /// <summary>The game server it is on; empty in the menu.</summary>
        public string serverId;

        /// <summary>The map; empty in the menu.</summary>
        public string mapId;

        /// <summary>Where it stands; 0 in the menu.</summary>
        public float x;

        /// <summary>Where it stands.</summary>
        public float y;

        /// <summary>Where it stands.</summary>
        public float z;

        /// <summary>The build of the client.</summary>
        public string build;

        /// <summary>The hash of its content.</summary>
        public string contentHash;

        /// <summary>The graphics card and the browser or system, in a few words.</summary>
        public string device;

        /// <summary>Pictures per second just before.</summary>
        public float framesPerSecond;

        /// <summary>The last lines of the log.</summary>
        public string log;

        /// <summary>A JPG as base64; empty when the player left it out.</summary>
        public string picture;
    }

    /// <summary>Answer of <c>POST</c> <see cref="Api.ApiRoutes.Reports"/>.</summary>
    [Serializable]
    public class ReportResponse
    {
        /// <summary>The report's id (UUID).</summary>
        public string id;
    }
}
