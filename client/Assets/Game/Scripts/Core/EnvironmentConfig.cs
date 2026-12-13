using System;
using UnityEngine;

namespace Game.Core
{
    /// <summary>
    /// Per-machine endpoints (game server, later the API) as named presets, e.g. "Local" and "Dev".
    /// The asset lives at <see cref="AssetPath"/> and is git-ignored, so no host name of a real environment is
    /// ever committed. Create it with Tools → Setup → Create Environment Config. Optional: without it the connect
    /// panel defaults to <c>ws://localhost:7770</c>, and WebGL builds derive the server from the page URL.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Environment Config", fileName = "EnvironmentConfig")]
    public sealed class EnvironmentConfig : ScriptableObject
    {
        public const string AssetPath = "Assets/Game/Config/EnvironmentConfig.asset";

        [Serializable]
        public sealed class Preset
        {
            public string Name = "Local";

            [Tooltip("Game server address for the connect panel: ws://host:7770 (direct), " +
                     "ws(s)://proxy-host[:port]/play/1 (through the proxy) or udp://host:7771.")]
            public string GameServerUrl = "ws://localhost:7770";
        }

        [SerializeField] private Preset[] _presets = { new Preset() };
        [SerializeField] private int _activePreset;

        public Preset[] Presets => _presets;

        public Preset Active => _presets != null && _presets.Length > 0
            ? _presets[Mathf.Clamp(_activePreset, 0, _presets.Length - 1)]
            : null;

        /// <summary>
        /// The local config, or null. Editor only for now: the asset is not part of player builds, so desktop builds
        /// use <c>-connect</c> or the panel's address field.
        /// </summary>
        public static EnvironmentConfig TryLoad()
        {
#if UNITY_EDITOR
            return UnityEditor.AssetDatabase.LoadAssetAtPath<EnvironmentConfig>(AssetPath);
#else
            return null;
#endif
        }
    }
}
