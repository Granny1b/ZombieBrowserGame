#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

namespace Game.UI
{
    /// <summary>
    /// ADR 005 W25 (browser key bindings): in a WebGL build, a <c>beforeunload</c> guard asks before the tab is closed or
    /// left while the player is connected (Ctrl+W and similar belong to the browser, not the game). Done with a small
    /// <c>.jslib</c> (<c>Plugins/WebGL/LeaveGuard.jslib</c>) armed by the HUD while the client is connected, instead of
    /// the ADR's custom WebGL template: the page template and the project settings stay as they are, and the guard is off
    /// in menus. A no-op everywhere else (editor, desktop, server).
    /// </summary>
    public static class LeaveGuard
    {
        public static bool Armed { get; private set; }

        public static void Set(bool armed)
        {
            if (armed == Armed)
            {
                return;
            }

            Armed = armed;
#if UNITY_WEBGL && !UNITY_EDITOR
            ZgzSetLeaveGuard(armed ? 1 : 0);
#endif
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Armed = false;

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")]
        private static extern void ZgzSetLeaveGuard(int armed);
#endif
    }
}
