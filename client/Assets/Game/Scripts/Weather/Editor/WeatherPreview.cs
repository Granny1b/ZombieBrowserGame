using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Weather.Editor
{
    /// <summary>
    /// Shows a mix in the open scene and puts everything back: when it is disposed, before the scene is saved or closed, and
    /// before play mode. The scene is never marked as changed. What somebody changes in the scene's light meanwhile is kept.
    /// </summary>
    public sealed class WeatherPreview : IDisposable
    {
        private Scene _scene;
        private Light _sun;
        private SceneLight _own, _written;
        private Vector3 _paintedSun;
        private Material _ownSky, _sky;
        private bool _shows;

        public WeatherPreview()
        {
            EditorSceneManager.sceneSaving += OnSaving;
            EditorSceneManager.sceneClosing += OnClosing;
            EditorApplication.playModeStateChanged += OnPlayMode;
        }

        /// <summary>Every time it begins to show: the scene may have got another light, or be another one.</summary>
        private void Read()
        {
            _scene = SceneManager.GetActiveScene();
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
            _paintedSun = WeatherView.PaintedSun(_ownSky, _sun);
            UnityEngine.Object.DestroyImmediate(_sky);
            _sky = null;
            var copy = AssetDatabase.LoadAssetAtPath<Shader>(WeatherLocalLook.PathOf(WeatherShaders.All[0]));
            if (copy != null && _ownSky != null && _ownSky.shader.name == WeatherShaders.All[0].Shader)
            {
                _sky = new Material(_ownSky) { shader = copy, hideFlags = HideFlags.HideAndDontSave };
            }
        }

        /// <param name="day">Null = the map's own evening.</param>
        /// <param name="minutes">Since midnight.</param>
        public void Show(WeatherCatalog catalog, float[] shares, DayProfile day = null, double minutes = 0d)
        {
            if (_shows)
            {
                KeepChanges();
            }
            else
            {
                Read();
            }

            var time = day != null ? DayLook.Of(_own, _paintedSun, day, minutes, 1f) : _own;
            var look = WeatherLook.Of(time, catalog.Kinds, shares, WeatherLook.Brightness(time.FogColour, _own.FogColour));
            look.Write(_sun);
            _written = SceneLight.Read(_sun);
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
            WeatherView.Shaders(default);
            if (_scene.isLoaded)
            {
                // Ambient light, fog and sky are those of the active scene, which may be another one by now.
                var active = SceneManager.GetActiveScene();
                if (active != _scene)
                {
                    SceneManager.SetActiveScene(_scene);
                }

                KeepChanges();
                _own.Write(_sun);
                RenderSettings.skybox = _ownSky;
                if (active != _scene)
                {
                    SceneManager.SetActiveScene(active);
                }
            }

            SceneView.RepaintAll();
        }

        /// <summary>What is not as the preview left it was changed by somebody, and is the scene's own from now on.</summary>
        private void KeepChanges()
        {
            var now = SceneLight.Read(_sun);
            if (!now.SunColour.Equals(_written.SunColour)) _own.SunColour = now.SunColour;
            if (now.SunIntensity != _written.SunIntensity) _own.SunIntensity = now.SunIntensity;
            if (now.SunShadow != _written.SunShadow) _own.SunShadow = now.SunShadow;
            if (!now.SunRotation.Equals(_written.SunRotation)) _own.SunRotation = now.SunRotation;
            if (!now.AmbientSky.Equals(_written.AmbientSky)) _own.AmbientSky = now.AmbientSky;
            if (!now.AmbientSide.Equals(_written.AmbientSide)) _own.AmbientSide = now.AmbientSide;
            if (!now.AmbientGround.Equals(_written.AmbientGround)) _own.AmbientGround = now.AmbientGround;
            if (now.FogStart != _written.FogStart) _own.FogStart = now.FogStart;
            if (now.FogEnd != _written.FogEnd) _own.FogEnd = now.FogEnd;
            if (!now.FogColour.Equals(_written.FogColour)) _own.FogColour = now.FogColour;
            if (RenderSettings.skybox != (_sky != null ? _sky : _ownSky)) _ownSky = RenderSettings.skybox;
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
