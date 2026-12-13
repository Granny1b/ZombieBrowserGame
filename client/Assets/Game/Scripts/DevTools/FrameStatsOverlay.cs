using Game.Core;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Game.DevTools
{
    /// <summary>
    /// Smoothed FPS / frame-time readout in the top-left corner, to keep an eye on the WebGL budgets while testing.
    /// Created automatically in editor play mode and Development builds (<see cref="Debug.isDebugBuild"/>);
    /// never in release builds or on the dedicated server. Toggle with F3.
    /// </summary>
    public sealed class FrameStatsOverlay : MonoBehaviour
    {
        private const float SmoothingSeconds = 0.5f;

        private float _smoothedDelta;
        private bool _visible = true;
        private GUIStyle _style;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (!Debug.isDebugBuild || GameInfo.IsDedicatedServer || Application.isBatchMode)
            {
                return;
            }

            var go = new GameObject(nameof(FrameStatsOverlay));
            DontDestroyOnLoad(go);
            go.AddComponent<FrameStatsOverlay>();
        }

        private void Update()
        {
            var dt = Time.unscaledDeltaTime;
            // Frame-rate independent exponential smoothing with time constant SmoothingSeconds.
            _smoothedDelta = _smoothedDelta <= 0f
                ? dt
                : Mathf.Lerp(_smoothedDelta, dt, 1f - Mathf.Exp(-dt / SmoothingSeconds));

            var keyboard = Keyboard.current;
            if (keyboard != null && keyboard.f3Key.wasPressedThisFrame)
            {
                _visible = !_visible;
            }
        }

        private void OnGUI()
        {
            if (!_visible || _smoothedDelta <= 0f)
            {
                return;
            }

            _style ??= new GUIStyle(GUI.skin.label) { fontSize = 14, normal = { textColor = Color.white } };
            GUI.Label(new Rect(10f, 10f, 320f, 24f),
                $"{1f / _smoothedDelta:0} fps  {_smoothedDelta * 1000f:0.0} ms  (F3)", _style);
        }
    }
}
