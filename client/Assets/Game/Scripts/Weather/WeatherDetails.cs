using UnityEngine;

namespace Game.Weather
{
    /// <summary>
    /// The grass that a terrain draws by itself: its materials hang on prefabs outside the scene, so <c>WeatherSceneProcessor</c>
    /// cannot exchange them like the others (ADR 048 D2). It leaves a pair of each here, and the shader is exchanged when the map
    /// starts. The materials get their own back, because in the editor they are the artist's files.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class WeatherDetails : MonoBehaviour
    {
        public Material[] Own = System.Array.Empty<Material>();

        /// <summary>The same with the shader that knows the weather. Never drawn: they bring the shader's variants into the build.</summary>
        public Material[] Copies = System.Array.Empty<Material>();

        private Shader[] _before;

        private void Start()
        {
            _before = new Shader[Own.Length];
            for (var i = 0; i < Own.Length; i++)
            {
                _before[i] = Own[i].shader;
                Use(Own[i], Copies[i].shader);
            }
        }

        private void OnDestroy()
        {
            for (var i = 0; _before != null && i < Own.Length; i++)
            {
                if (Own[i] != null) Use(Own[i], _before[i]);
            }
        }

        private static void Use(Material material, Shader shader)
        {
            var queue = material.renderQueue;
            material.shader = shader;
            material.renderQueue = queue;
        }
    }
}
