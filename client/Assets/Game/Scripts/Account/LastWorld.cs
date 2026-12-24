using System;
using UnityEngine;
#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

namespace Game.Account
{
    /// <summary>
    /// Which game server a character played on last, kept between visits (ADR 035). After the page is loaded again its body
    /// may still stand there, and only that server takes it back. The API does not say which one it is.
    /// </summary>
    public sealed class LastWorld
    {
        private readonly Func<string> _read;
        private readonly Action<string> _write;

        public LastWorld(Func<string> read, Action<string> write) => (_read, _write) = (read, write);

        /// <summary>The one of this browser, or of this computer.</summary>
        public static LastWorld Stored() => new LastWorld(Read, Write);

        public void Remember(string character, string serverId)
        {
            var text = character + " " + serverId;
            if (text != _read())
            {
                _write(text);
            }
        }

        /// <summary>Empty = not known: it played somewhere else, or nothing is stored.</summary>
        public string ServerOf(string character)
        {
            var parts = (_read() ?? string.Empty).Split(' ');
            return parts.Length == 2 && parts[0].Length > 0 && parts[0] == character && ApiAddress.IsServerId(parts[1]) ? parts[1] : string.Empty;
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")]
        private static extern string ZgzWorldRead();

        [DllImport("__Internal")]
        private static extern void ZgzWorldWrite(string text);

        private static string Read() => ZgzWorldRead();

        private static void Write(string text) => ZgzWorldWrite(text);
#else
        private const string Key = "zgz.world";

        private static string Read() => PlayerPrefs.GetString(Key, string.Empty);

        private static void Write(string text)
        {
            PlayerPrefs.SetString(Key, text);
            PlayerPrefs.Save();
        }
#endif
    }
}
