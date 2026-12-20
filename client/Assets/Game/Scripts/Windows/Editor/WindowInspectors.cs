using Game.DevTools.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Game.Windows.Editor
{
    /// <summary>The window kinds and rules: what is wrong, in plain words, and the opening each frame leaves.</summary>
    [CustomEditor(typeof(WindowCatalog))]
    public sealed class WindowCatalogInspector : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var catalog = (WindowCatalog)target;
            foreach (var problem in catalog.Validate())
            {
                EditorGUILayout.HelpBox(problem, MessageType.Error);
            }

            foreach (var variant in catalog.Variants)
            {
                if (variant?.Frame != null && variant.Frame.Length == 4)
                {
                    EditorGUILayout.HelpBox($"{variant.Id}: the frame leaves an opening of {variant.OpeningTop - variant.OpeningBottom:0.000} m " +
                                            $"(from {variant.OpeningBottom:0.00} m); the glass shows {variant.Pane.Size.y:0.000} m. " +
                                            "Players and the map must be rebuilt after a change.", MessageType.Info);
                }
            }

            DrawDefaultInspector();
        }
    }

    /// <summary>A map's windows: what is wrong, and a button that proposes them from the island.</summary>
    [CustomEditor(typeof(WindowLayout))]
    public sealed class WindowLayoutInspector : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var layout = (WindowLayout)target;
            foreach (var problem in layout.Validate(WindowBuilder.LoadCatalog()))
            {
                EditorGUILayout.HelpBox(problem, MessageType.Error);
            }

            EditorGUILayout.HelpBox("After a change: Tools > Setup > Create Alder Vale Map, then build server and web page together.",
                MessageType.Info);
            if (layout.name == LocalMapGenerator.AlderVale && GUILayout.Button("Capture from island") &&
                EditorUtility.DisplayDialog("Capture windows", "Open the island (unchanged) and propose the windows again? Ids in the " +
                                                               "layout are kept for walls that are still there.", "Capture", "Cancel"))
            {
                if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                {
                    var setup = EditorSceneManager.GetSceneManagerSetup();
                    try
                    {
                        WindowBuilder.CaptureAlderVale();
                    }
                    finally
                    {
                        if (setup.Length > 0)
                        {
                            EditorSceneManager.RestoreSceneManagerSetup(setup);
                        }
                    }
                }

                GUIUtility.ExitGUI();
            }

            DrawDefaultInspector();
        }
    }
}
