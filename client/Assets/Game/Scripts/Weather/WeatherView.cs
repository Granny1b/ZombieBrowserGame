using Game.Core;
using UnityEngine;

namespace Game.Weather
{
    /// <summary>
    /// Client only: puts the weather of <see cref="ClientWeather.Local"/> into the scene's light, air and sky (ADR 044 W4).
    /// It keeps what the scene had when it started and goes back to exactly that. Does nothing while nothing changes.
    /// </summary>
    public sealed class WeatherView : MonoBehaviour
    {
        /// <summary>Read by the local copies of the evening's shaders (<c>WeatherShaders</c>). All 0 = the map's own picture.</summary>
        private static readonly int CoverId = Shader.PropertyToID("_ZgzWeatherSky"), SkyColourId = Shader.PropertyToID("_ZgzWeatherSkyColour"),
            LeavesId = Shader.PropertyToID("_ZgzWeatherLeaves"), SeaId = Shader.PropertyToID("_ZgzWeatherSea"), SunId = Shader.PropertyToID("_ZgzWeatherSun");

        private Light _sun;
        private SceneLight _own, _shown;
        private WeatherState _of;
        private bool _isStill;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (!GameInfo.IsDedicatedServer && !Application.isBatchMode)
            {
                new GameObject("Weather").AddComponent<WeatherView>();
            }
        }

        private void Awake()
        {
            _sun = RenderSettings.sun;
            foreach (var light in _sun == null ? FindObjectsByType<Light>(FindObjectsSortMode.None) : System.Array.Empty<Light>())
            {
                if (light.type == LightType.Directional && light.isActiveAndEnabled)
                {
                    _sun = light;
                    break;
                }
            }

            _own = _shown = SceneLight.Read(_sun);
            if (ClientWeather.Local.Catalog == null)
            {
                ClientWeather.Local.Catalog = WeatherCatalog.Load();
            }

            Shaders(default);
        }

        private void OnDestroy()
        {
            if (!_shown.Equals(_own))
            {
                _own.Write(_sun);
            }

            Shaders(default);
        }

        /// <summary>After the network's work of this frame.</summary>
        private void LateUpdate()
        {
            var weather = ClientWeather.Local;
            if (weather.Catalog == null || _isStill && weather.State.Equals(_of))
            {
                return;
            }

            _of = weather.State;
            _isStill = !_of.IsChanging(weather.Clock());
            var look = WeatherLook.Of(_own, weather.Catalog.Kinds, weather.Mix());
            if (look.Equals(_shown))
            {
                return;
            }

            _shown = look;
            look.Write(_sun);
            Shaders(look);
        }

        public static void Shaders(in SceneLight look)
        {
            Shader.SetGlobalFloat(CoverId, look.SkyCover);
            Shader.SetGlobalVector(SkyColourId, look.SkyColour.linear); // a vector: Unity must not change the numbers once more
            Shader.SetGlobalVector(LeavesId, look.Leaves);
            Shader.SetGlobalVector(SeaId, look.Sea);
            Shader.SetGlobalFloat(SunId, look.Glitter);
        }
    }
}
