using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Weather.Editor
{
    /// <summary>
    /// Shows a mix in the open scene and puts everything back: when it is disposed, before the scene is saved or closed, and
    /// before play mode. The scene is never marked as changed.
    /// </summary>
    public sealed class WeatherPreview : IDisposable
    {
        private readonly Light _sun;
        private readonly SceneLight _own;
        private readonly Material _ownSky;
        private readonly Material _sky;
        private bool _shows;

        public WeatherPreview()
        {
            _sun = RenderSettings.sun;
            foreach (var light in _sun == null ? UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None) : Array.Empty<Light>())
            {
                if (light.type == LightType.Directional && light.isActiveAndEnabled)
                {
                    _sun = light;
                    break;
                }
            }

            _own = SceneLight.Read(_sun);
            _ownSky = RenderSettings.skybox;
            var copy = AssetDatabase.LoadAssetAtPath<Shader>(WeatherLocalLook.PathOf(WeatherShaders.All[0]));
            if (copy != null && _ownSky != null && _ownSky.shader.name == WeatherShaders.All[0].Shader)
            {
                _sky = new Material(_ownSky) { shader = copy, hideFlags = HideFlags.HideAndDontSave };
            }

            EditorSceneManager.sceneSaving += OnSaving;
            EditorSceneManager.sceneClosing += OnClosing;
            EditorApplication.playModeStateChanged += OnPlayMode;
        }

        public void Show(WeatherCatalog catalog, float[] shares)
        {
            var look = WeatherLook.Of(_own, catalog.Kinds, shares);
            look.Write(_sun);
            WeatherView.Shaders(look);
            RenderSettings.skybox = _sky != null ? _sky : _ownSky;
            _shows = true;
            SceneView.RepaintAll();
        }

        public void PutBack()
        {
            if (!_shows)
            {
                return;
            }

            _shows = false;
            _own.Write(_sun);
            RenderSettings.skybox = _ownSky;
            WeatherView.Shaders(default);
            SceneView.RepaintAll();
        }

        public void Dispose()
        {
            PutBack();
            EditorSceneManager.sceneSaving -= OnSaving;
            EditorSceneManager.sceneClosing -= OnClosing;
            EditorApplication.playModeStateChanged -= OnPlayMode;
            UnityEngine.Object.DestroyImmediate(_sky);
        }

        private void OnSaving(Scene scene, string path) => PutBack();

        private void OnClosing(Scene scene, bool removing) => PutBack();

        private void OnPlayMode(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingEditMode)
            {
                PutBack();
            }
        }
    }
}
