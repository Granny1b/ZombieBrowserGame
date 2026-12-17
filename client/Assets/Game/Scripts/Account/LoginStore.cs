using UnityEngine;
#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

namespace Game.Account
{
    /// <summary>Keeps the refresh token between visits, and nothing else. All tabs of a browser share it.</summary>
    public interface ILoginStore
    {
        /// <summary>Empty = none.</summary>
        string Read();

        void Write(string refreshToken);
    }

    public sealed class LoginStore : ILoginStore
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")]
        private static extern string ZgzLoginRead();

        [DllImport("__Internal")]
        private static extern void ZgzLoginWrite(string text);

        [DllImport("__Internal")]
        private static extern void ZgzReload();

        private string _kept; // for this visit, when the browser stores nothing for the page

        public string Read() => _kept ?? ZgzLoginRead() ?? string.Empty;

        public void Write(string refreshToken)
        {
            refreshToken ??= string.Empty;
            ZgzLoginWrite(refreshToken);
            _kept = (ZgzLoginRead() ?? string.Empty) == refreshToken ? null : refreshToken;
        }

        public static void ReloadPage() => ZgzReload();
#else
        private const string Key = "zgz.login";

        public string Read() => PlayerPrefs.GetString(Key, string.Empty);

        public void Write(string refreshToken)
        {
            if (string.IsNullOrEmpty(refreshToken))
            {
                PlayerPrefs.DeleteKey(Key);
            }
            else
            {
                PlayerPrefs.SetString(Key, refreshToken);
            }

            PlayerPrefs.Save();
        }

        public static void ReloadPage()
        {
        }
#endif
    }
}
