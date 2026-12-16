using System;
using UnityEditor;
using UnityEngine;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Runs an editor task the same way from a menu item and from <c>-batchmode -executeMethod</c>.
    /// In batch mode a failure logs the error and exits Unity with code 1, so scripts and CI see it.
    /// Success returns normally (pass <c>-quit</c> so Unity exits with code 0 afterwards).
    /// Interactively a failure is logged and shown in a dialog.
    /// </summary>
    internal static class EditorTaskRunner
    {
        public const int FailureExitCode = 1;

        public static void Run(string taskName, Action task)
        {
            try
            {
                task();
            }
            catch (Exception e)
            {
                Debug.LogError($"[{taskName}] FAILED: {e.Message}\n{e}");
                if (Application.isBatchMode)
                {
                    EditorApplication.Exit(FailureExitCode);
                }
                else
                {
                    EditorUtility.DisplayDialog(taskName + " failed", e.Message, "OK");
                }
            }
        }

        /// <summary>The argument after <paramref name="flag"/> on the editor command line, or null.</summary>
        public static string CommandLineValue(string flag)
        {
            var args = Environment.GetCommandLineArgs();
            var at = Array.FindIndex(args, a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
            return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
        }

        /// <summary>True when <paramref name="flag"/> (e.g. "-devBuild") is on the editor command line.</summary>
        public static bool HasCommandLineFlag(string flag)
        {
            foreach (var arg in Environment.GetCommandLineArgs())
            {
                if (string.Equals(arg, flag, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
