using Game.Core;
using Game.DevTools.Editor;
using Game.Net;
using Game.Weapons;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Game.DevTools.WeaponCreator
{
    /// <summary>
    /// "Try it": starts the game on the grey box as host with one weapon in the hands. The weapon is asked for as a bot asks
    /// for its own (<see cref="LaunchOptions.EditorWeaponKey"/>), which the server of an editor allows. What has to survive the
    /// domain reload on the way into play mode is in <see cref="SessionState"/>. "Firing range" is the same start with the
    /// targets of <see cref="FiringRange"/> (ADR 037).
    /// </summary>
    [InitializeOnLoad]
    public static class TryWeapon
    {
        private const double GiveUpSeconds = 15.0;

        private static double _started;

        static TryWeapon()
        {
            if (Wanted.Length > 0)
            {
                EditorApplication.playModeStateChanged += OnPlayModeChanged;
            }
        }

        private static string Wanted => SessionState.GetString(LaunchOptions.EditorWeaponKey, string.Empty);

        /// <summary>Why the game cannot be started now, in words for the owner, or null when it starts.</summary>
        public static string Start(WeaponDefinition weapon, bool firingRange = false)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return "The game is already running. Stop it first.";
            }

            if (EditorApplication.isCompiling || EditorUtility.scriptCompilationFailed)
            {
                return "Unity is still working on the code, or there is an error in it. Look at the Console.";
            }

            if (GameInfo.IsDedicatedServer)
            {
                return "Unity is set up to build the server now, and the server shows no game. Choose Windows or Web under File > Build Profiles.";
            }

            var scene = AssetDatabase.LoadAssetAtPath<SceneAsset>(GreyBoxSceneGenerator.ScenePath);
            if (scene == null)
            {
                return "The test map is missing. Use the menu Tools > Setup > Create Grey-Box Scene.";
            }

            AssetDatabase.SaveAssets();
            SessionState.SetString(LaunchOptions.EditorWeaponKey, weapon.Id);
            FiringRange.Wanted = firingRange;
            EditorSceneManager.playModeStartScene = scene;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            EditorApplication.EnterPlaymode();
            return null;
        }

        private static void OnPlayModeChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.EnteredPlayMode && Wanted.Length > 0)
            {
                _started = EditorApplication.timeSinceStartup;
                EditorApplication.update += Host;
            }
            else if (change == PlayModeStateChange.EnteredEditMode)
            {
                EditorApplication.update -= Host;
                EditorApplication.playModeStateChanged -= OnPlayModeChanged;
                SessionState.EraseString(LaunchOptions.EditorWeaponKey);
                FiringRange.Wanted = false;
                EditorSceneManager.playModeStartScene = null;
            }
        }

        /// <summary>Presses "Host" once the scene's network objects have started.</summary>
        private static void Host()
        {
            var session = NetServices.Session;
            if (session != null && Time.frameCount > 3)
            {
                EditorApplication.update -= Host;
                if (session.ServerState == NetConnectionState.Stopped && session.ClientState == NetConnectionState.Stopped)
                {
                    session.StartHost(NetServices.Launch?.Server ?? new ServerStartOptions());
                    WeaponChecklist.SetTried(Wanted, true);
                }
            }
            else if (EditorApplication.timeSinceStartup - _started > GiveUpSeconds)
            {
                EditorApplication.update -= Host;
                Debug.LogWarning("[Weapon Creator] the game did not start by itself. Press Host in the game.");
            }
        }
    }
}
