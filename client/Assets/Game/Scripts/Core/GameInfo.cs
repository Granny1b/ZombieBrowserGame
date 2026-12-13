using UnityEngine;

namespace Game.Core
{
    /// <summary>
    /// Build-wide facts that any assembly may ask about: which kind of player this is and which version it runs.
    /// Gameplay code checks <see cref="IsDedicatedServer"/> instead of sprinkling <c>#if UNITY_SERVER</c> everywhere
    /// when the branch is not security relevant. Authority-only code (hit validation, loot rolls, inventory) must
    /// still be compiled out of clients with <c>#if UNITY_SERVER</c> or live in a server-only assembly.
    /// </summary>
    public static class GameInfo
    {
        /// <summary>Stable product identifier used in logs, the server registry and the API user agent.</summary>
        public const string ProductId = "zombiegrandz";

        /// <summary>True in the headless Linux dedicated server build (Server subtarget), false in WebGL/Windows clients and the editor.</summary>
        /// <remarks>A property rather than a const so callers' <c>if (GameInfo.IsDedicatedServer)</c> does not raise CS0162 (unreachable code).</remarks>
        public static bool IsDedicatedServer =>
#if UNITY_SERVER
            true;
#else
            false;
#endif

        /// <summary>The player version (Project Settings → Player → Version, <c>PlayerSettings.bundleVersion</c>).</summary>
        public static string Version => Application.version;

        /// <summary>Short build description for logs and debug overlays, e.g. "zombiegrandz 0.1.0 (server)".</summary>
        public static string Describe() =>
            $"{ProductId} {Version} ({(IsDedicatedServer ? "server" : "client")}, {Application.platform})";
    }
}
