using System;
using Game.Weapons;

namespace Game.Inventory
{
    /// <summary>
    /// Where a game server saves its characters (ADR 011 S1). Address and token come from the environment only: a command line is
    /// visible to everybody on the machine, and it is logged.
    /// </summary>
    public sealed class SaveOptions
    {
        public const string UrlVariable = "GAMESERVER_API_URL";
        public const string TokenVariable = "GAMESERVER_SERVICE_TOKEN";
        public const string ContentVersionVariable = "GAMESERVER_CONTENT_VERSION";
        private const int ShortestToken = 32; // as the API demands

        /// <summary>For example <c>http://api:8080</c>, without <c>/api</c>.</summary>
        public string ApiUrl;

        /// <summary>Never log it.</summary>
        public string Token;

        public string ServerId;
        public string MapId;
        public string Build;

        /// <summary>
        /// The published version of the weapon numbers (ADR 040): 0 = those of the build, <see cref="WeaponVersionLoader.Latest"/>
        /// = whatever was published last. The run is told what the server really plays with (<see cref="RunningWeapons.Version"/>).
        /// </summary>
        public long ContentVersion;

        /// <summary>
        /// Null without an address: nothing is saved. An address that cannot work is a <paramref name="problem"/>, and then
        /// the server must not start: it would let people play and lose everything.
        /// </summary>
        public static SaveOptions FromEnvironment(Func<string, string> variable, out string problem)
        {
            problem = null;
            var url = variable(UrlVariable)?.Trim();
            if (string.IsNullOrEmpty(url))
            {
                return null;
            }

            var token = variable(TokenVariable)?.Trim() ?? string.Empty;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme != "http" && address.Scheme != "https")
            {
                problem = $"{UrlVariable} is not an http address";
            }
            else if (token.Length < ShortestToken || token.StartsWith("change-me", StringComparison.OrdinalIgnoreCase))
            {
                problem = $"{UrlVariable} is set, but {TokenVariable} is missing, shorter than {ShortestToken} characters or the example";
            }

            var pinned = variable(ContentVersionVariable)?.Trim();
            var version = 0L;
            if (string.Equals(pinned, "latest", StringComparison.OrdinalIgnoreCase))
            {
                version = WeaponVersionLoader.Latest;
            }
            else if (!string.IsNullOrEmpty(pinned)
                && !long.TryParse(pinned, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out version))
            {
                problem ??= $"{ContentVersionVariable} is not a version number (0 = the numbers of the build, latest = the newest version)";
            }

            return new SaveOptions { ApiUrl = url.TrimEnd('/'), Token = token, ContentVersion = version };
        }
    }

    public enum SaveStatus
    {
        /// <summary>This server saves nothing; everybody gets a throw-away character.</summary>
        Off,
        Starting,
        Ready,

        /// <summary>The API does not answer. The game goes on, but nobody can join.</summary>
        Stalled,

        /// <summary>Nothing is saved any more: the server has to start again.</summary>
        Failed,
    }
}
