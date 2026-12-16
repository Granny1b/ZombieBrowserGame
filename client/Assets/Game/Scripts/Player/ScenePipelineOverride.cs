using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Player
{
    /// <summary>
    /// Browser only: a big map brings its own lighter render settings and uses them while its scene is loaded. Windows
    /// keeps the project's (its build does not have the shader variants of the light ones).
    /// </summary>
    [DefaultExecutionOrder(-1000)]
    public sealed class ScenePipelineOverride : MonoBehaviour
    {
        public RenderPipelineAsset Pipeline;

#if UNITY_WEBGL && !UNITY_EDITOR
        private RenderPipelineAsset _previous;

        private void OnEnable()
        {
            _previous = QualitySettings.renderPipeline;
            if (Pipeline != null)
            {
                QualitySettings.renderPipeline = Pipeline;
            }
        }

        private void OnDisable() => QualitySettings.renderPipeline = _previous;
#endif
    }
}
