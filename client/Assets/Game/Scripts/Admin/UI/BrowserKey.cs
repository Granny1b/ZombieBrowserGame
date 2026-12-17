#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

namespace Game.Admin.UI
{
    /// <summary>
    /// F10 is the menu key of the browser too: Chrome takes every second press, the game loses the keyboard and the pause
    /// menu opens. For an admin the page keeps the key (<c>Plugins/WebGL/BrowserKey.jslib</c>). Does nothing elsewhere.
    /// </summary>
    internal static class BrowserKey
    {
        public static void Keep(bool keep)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            ZgzKeepF10(keep ? 1 : 0);
#endif
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")]
        private static extern void ZgzKeepF10(int keep);
#endif
    }
}
