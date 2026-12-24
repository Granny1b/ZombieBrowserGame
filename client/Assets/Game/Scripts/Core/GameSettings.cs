using System;
using UnityEngine;
#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

namespace Game.Core
{
    /// <summary>How much work a computer has with the picture. Stored as a number: append only.</summary>
    public enum PictureLevel
    {
        Low = 0,

        /// <summary>The picture as the build has it. Nothing is changed for it.</summary>
        Medium = 1,
        High = 2,
    }

    /// <summary>Sounds that get louder and quieter together. There is no music yet.</summary>
    public enum SoundGroup
    {
        Effects,
        Music,
    }

    /// <summary>
    /// What the player has set (ADR 035). One text in the browser, or in <see cref="PlayerPrefs"/> on a desktop; it is never
    /// sent anywhere and no rule of the game may depend on it. Whoever needs a value reads <see cref="Active"/> when it needs
    /// it, or listens to <see cref="Changed"/>. Change values only through <see cref="Change"/>.
    /// </summary>
    [Serializable]
    public sealed class GameSettings
    {
        /// <summary>Raise it when a stored value gets another meaning, and turn the older one into it in <see cref="Parse"/>.</summary>
        public const int CurrentVersion = 1;

        public const float SpeedLeast = 0.1f;
        public const float SpeedMost = 4f;

        /// <summary>Percent. At 50 the browser would show single squares instead of a soft picture.</summary>
        public const int SharpnessLeast = 60;

        public const int SharpnessMost = 100;

        // The names are what is stored: do not rename.
        public int version = CurrentVersion;

        /// <summary>1 = as the game was made.</summary>
        public float mouseSpeed = 1f;

        /// <summary>On top of <see cref="mouseSpeed"/>, while looking through a scope.</summary>
        public float scopeSpeed = 1f;

        /// <summary>The mouse away from the player looks down.</summary>
        public bool invert;

        /// <summary>0..1, over all groups.</summary>
        public float volume = 1f;

        public float effects = 1f;
        public float music = 1f;

        /// <summary><see cref="PictureLevel"/>.</summary>
        public int picture = (int)PictureLevel.Medium;

        /// <summary>Points drawn, in percent of the window's width; 0 = what the picture level has.</summary>
        public int sharpness;

        public bool screenEffects = true;
        public bool showFrameRate;

        /// <summary>Desktop only: a browser always waits for the screen.</summary>
        public bool vsync;

        public PictureLevel Picture => (PictureLevel)picture;

        /// <summary>What a sound of this group is multiplied with. The square: half way sounds half as loud.</summary>
        public float LoudnessOf(SoundGroup group)
        {
            var level = volume * (group == SoundGroup.Music ? music : effects);
            return level * level;
        }

        /// <summary>What the mouse's speed is multiplied with.</summary>
        /// <param name="scope">How far the scope's picture is open, 0..1.</param>
        public float SpeedAt(float scope) => mouseSpeed * Mathf.Lerp(1f, scopeSpeed, scope);

        /// <summary>A stored text. What is missing or makes no sense gets its default; this never throws.</summary>
        public static GameSettings Parse(string text)
        {
            var settings = new GameSettings();
            if (!string.IsNullOrWhiteSpace(text))
            {
                try
                {
                    JsonUtility.FromJsonOverwrite(text, settings);
                }
                catch (Exception)
                {
                    settings = new GameSettings(); // not JSON
                }
            }

            settings.Limit();
            return settings;
        }

        public override string ToString() => JsonUtility.ToJson(this);

        private void Limit()
        {
            version = CurrentVersion;
            mouseSpeed = Limit(mouseSpeed, SpeedLeast, SpeedMost);
            scopeSpeed = Limit(scopeSpeed, SpeedLeast, SpeedMost);
            volume = Limit(volume, 0f, 1f);
            effects = Limit(effects, 0f, 1f);
            music = Limit(music, 0f, 1f);
            picture = Enum.IsDefined(typeof(PictureLevel), picture) ? picture : (int)PictureLevel.Medium;
            sharpness = sharpness <= 0 ? 0 : Mathf.Clamp(sharpness, SharpnessLeast, SharpnessMost);
        }

        private static float Limit(float value, float least, float most) => float.IsNaN(value) ? 1f : Mathf.Clamp(value, least, most);

        // ------------------------------------------------------------------ the player's own

        private static GameSettings _active;
        private static bool _kept;

        /// <summary>Something was changed; <see cref="Active"/> has it already.</summary>
        public static event Action Changed;

        /// <summary>Never null. Without a player (a server, bots, the tests) these are the defaults, and nothing is stored.</summary>
        public static GameSettings Active
        {
            get
            {
                if (_active == null)
                {
                    _kept = Application.isPlaying && !Application.isBatchMode && !GameInfo.IsDedicatedServer;
                    _active = Parse(_kept ? Read() : string.Empty);
                }

                return _active;
            }
        }

        /// <summary>Changes something, keeps it within the limits, stores all of it and tells everybody.</summary>
        public static void Change(Action<GameSettings> change)
        {
            var settings = Active;
            change(settings);
            settings.Limit();
            if (_kept)
            {
                Write(settings.ToString());
            }

            Changed?.Invoke();
        }

        /// <summary>All as in the beginning.</summary>
        public static void Reset() => Change(settings => JsonUtility.FromJsonOverwrite(new GameSettings().ToString(), settings));

        /// <summary>From now on these, and nothing is stored: the benchmark and the tests must not depend on who sits there.</summary>
        public static void UseUnsaved(GameSettings settings)
        {
            settings.Limit();
            (_active, _kept) = (settings, false);
            Changed?.Invoke();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => (_active, _kept, Changed) = (null, false, null);

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")]
        private static extern string ZgzSettingsRead();

        [DllImport("__Internal")]
        private static extern void ZgzSettingsWrite(string text);

        private static string Read() => ZgzSettingsRead();

        private static void Write(string text) => ZgzSettingsWrite(text);
#else
        private const string Key = "zgz.settings";

        private static string Read() => PlayerPrefs.GetString(Key, string.Empty);

        private static void Write(string text)
        {
            PlayerPrefs.SetString(Key, text);
            PlayerPrefs.Save();
        }
#endif
    }
}
