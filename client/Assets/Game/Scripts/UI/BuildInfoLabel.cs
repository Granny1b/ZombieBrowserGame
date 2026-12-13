using Game.Core;
using UnityEngine;

namespace Game.UI
{
    /// <summary>
    /// Small "product version (platform)" label in the bottom-right corner of every client build, so testers and
    /// bug reports always show which build was running (e.g. which WebGL deploy the browser actually loaded).
    /// Created automatically after the first scene loads; not created on the dedicated server.
    /// </summary>
    public sealed class BuildInfoLabel : MonoBehaviour
    {
        private string _text;
        private GUIStyle _style;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (GameInfo.IsDedicatedServer || Application.isBatchMode)
            {
                return;
            }

            var go = new GameObject(nameof(BuildInfoLabel));
            DontDestroyOnLoad(go);
            go.AddComponent<BuildInfoLabel>();
        }

        private void Awake()
        {
            _text = GameInfo.Describe();
        }

        private void OnGUI()
        {
            _style ??= new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                alignment = TextAnchor.LowerRight,
                normal = { textColor = new Color(1f, 1f, 1f, 0.6f) },
            };
            const float width = 400f, height = 20f, margin = 6f;
            GUI.Label(new Rect(Screen.width - width - margin, Screen.height - height - margin, width, height), _text, _style);
        }
    }
}
