namespace Game.Net.FishNet
{
    /// <summary>
    /// The netcode packages this assembly wraps (ADR 001 section 5). Only <c>Game.Net.FishNet*</c> assemblies may
    /// reference FishNet or Bayou; everything else talks to <c>Game.Net</c> interfaces (enforced by AsmdefRulesTests).
    /// </summary>
    /// <remarks>
    /// Inside <c>namespace Game.Net.FishNet</c> a qualified name starting with <c>FishNet.</c> resolves to this
    /// namespace first. Put <c>using FishNet...;</c> directives at the top of the file (outside the namespace) or
    /// write <c>global::FishNet...</c>.
    /// </remarks>
    public static class FishNetPackages
    {
        /// <summary>
        /// FishNet code version: 4.7.5 (upstream commit 9de55ee, Apache-2.0 relicence), embedded in
        /// Packages/com.firstgeargames.fishnet with local patches listed in its ZGZ-PATCHES.txt (ADR 005 W22).
        /// </summary>
        public const string FishNetVersion = global::FishNet.Managing.NetworkManager.FISHNET_VERSION;

        /// <summary>Browser (WebSocket) transport: Bayou 4.1.5, vendored and patched in Packages/com.firstgeargames.fishnet.bayou.</summary>
        public static readonly System.Type BrowserTransport = typeof(global::FishNet.Transporting.Bayou.Bayou);
    }
}
