using System.Collections.Generic;
using Game.Core;
using Game.Net;
using UnityEngine;

namespace Game.Weather
{
    /// <summary>
    /// Client only: puts the time of day of <see cref="ClientDay.Local"/> and the weather of <see cref="ClientWeather.Local"/> into
    /// the scene's light, air and sky (ADR 044 W4, ADR 048 D2), and lets it rain, snow and thunder. It keeps what the scene had
    /// when it started and goes back to exactly that. Does nothing while nothing changes.
    /// </summary>
    public sealed class WeatherView : MonoBehaviour
    {
        /// <summary>Read by the local copies of the evening's shaders (<c>WeatherShaders</c>). All 0 = the map's own picture.</summary>
        private static readonly int CoverId = Shader.PropertyToID("_ZgzWeatherSky"), SkyColourId = Shader.PropertyToID("_ZgzWeatherSkyColour"),
            LeavesId = Shader.PropertyToID("_ZgzWeatherLeaves"), SeaId = Shader.PropertyToID("_ZgzWeatherSea"), SunId = Shader.PropertyToID("_ZgzWeatherSun"),
            TopId = Shader.PropertyToID("_ZgzDayTop"), LowId = Shader.PropertyToID("_ZgzDayLow"), CloudId = Shader.PropertyToID("_ZgzDayCloud"),
            DiscId = Shader.PropertyToID("_ZgzDayDisc"), DiscColourId = Shader.PropertyToID("_ZgzDayDiscColour"), PaintedId = Shader.PropertyToID("_ZgzDaySun"),
            ShadeId = Shader.PropertyToID("_ZgzWeatherShade");

        /// <summary>While only the clock runs. The sun goes a fiftieth of a degree in that time.</summary>
        private const float ClockSeconds = 0.25f;

        private const float SoftFlash = 0.35f;

        private readonly List<(Light Light, float Own)> _lamps = new List<(Light, float)>();
        private Light _sun;
        private Vector3 _paintedSun;
        private SceneLight _own, _look, _shown;
        private WeatherState _of;
        private DayState _ofDay;
        private DayProfile _day;
        private WeatherDrops _drops;
        private WeatherSound _sound;
        private bool _wasChanging;
        private float _nextClock, _nightLight = 1f, _lampsAt;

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
            foreach (var light in FindObjectsByType<Light>(FindObjectsSortMode.None))
            {
                if (light.type != LightType.Directional && light.isActiveAndEnabled)
                {
                    _lamps.Add((light, light.intensity));
                }
                else if (_sun == null && light.type == LightType.Directional && light.isActiveAndEnabled)
                {
                    _sun = light;
                }
            }

            _own = _look = _shown = SceneLight.Read(_sun);
            _paintedSun = PaintedSun(RenderSettings.skybox, _sun);
            if (ClientWeather.Local.Catalog == null)
            {
                ClientWeather.Local.Catalog = WeatherCatalog.Load();
            }

            var catalog = ClientWeather.Local.Catalog;
            if (catalog != null)
            {
                _day = MapInfo.Active != null ? catalog.DayOf(MapInfo.Active.MapId) : null;
                _drops = gameObject.AddComponent<WeatherDrops>();
                _drops.Begin(catalog.Drops, FindFirstObjectByType<WeatherRoofs>());
                _sound = gameObject.AddComponent<WeatherSound>();
            }

            Shaders(default);
        }

        /// <summary>Where a map's own sky has the sun: there, or where the light comes from.</summary>
        public static Vector3 PaintedSun(Material sky, Light sun) =>
            sky != null && sky.HasVector("_Sun") ? (Vector3)sky.GetVector("_Sun") : sun != null ? -sun.transform.forward : Vector3.up;

        private void OnDestroy()
        {
            if (!_shown.Equals(_own))
            {
                Write(_own);
            }

            Shaders(default);
        }

        /// <summary>After the network's work of this frame.</summary>
        private void LateUpdate()
        {
            var (weather, day) = (ClientWeather.Local, ClientDay.Local);
            if (weather.Catalog == null)
            {
                return;
            }

            var tick = weather.Clock();
            var hasDay = _day != null && day.HasServer;
            var wanted = day.State.NightLight / 100f;
            _nightLight = _ofDay.Revision == 0 ? wanted : Mathf.MoveTowards(_nightLight, wanted, Time.unscaledDeltaTime * 0.5f);
            var isChanging = weather.State.IsChanging(tick) || hasDay && (day.State.IsMoving(tick) || _nightLight != wanted);
            var isNew = !weather.State.Equals(_of) || !day.State.Equals(_ofDay);
            var isDue = hasDay && day.State.Runs && Time.unscaledTime >= _nextClock;
            var isWorked = isNew || isChanging || _wasChanging || isDue;
            if (isWorked)
            {
                (_of, _ofDay, _wasChanging) = (weather.State, day.State, isChanging);
                _nextClock = Time.unscaledTime + ClockSeconds;
                var time = hasDay ? DayLook.Of(_own, _paintedSun, _day, day.State.At(tick), _nightLight) : _own;
                _look = WeatherLook.Of(time, weather.Catalog.Kinds, weather.Mix(), WeatherLook.Brightness(time.FogColour, _own.FogColour));
            }

            var flash = Lightning.At(tick, _look.Flashes) * (GameSettings.Active.screenEffects ? 1f : SoftFlash);
            var shown = flash > 0f ? WeatherLook.Flash(_look, flash) : _look;
            if (!shown.Equals(_shown))
            {
                Write(shown);
            }

            _drops.Show(_look.Rain, _look.Snow, WindAt(tick) * _look.Wind, WeatherLook.Falling(shown), Time.deltaTime);
            _sound.Hear(_look, tick);
        }

        /// <summary>Where the wind blows to. It turns slowly, the same for everybody.</summary>
        private static Vector2 WindAt(double tick)
        {
            var minutes = tick / (60d * NetworkTimings.ServerTickRate);
            var angle = (float)(0.7d + 0.9d * System.Math.Sin(minutes * 0.41d) + 0.4d * System.Math.Sin(minutes * 1.03d));
            return new Vector2(Mathf.Sin(angle), Mathf.Cos(angle));
        }

        private void Write(in SceneLight look)
        {
            _shown = look;
            look.Write(_sun);
            Shaders(look, WeatherLook.Shade(look, _own));
            if (look.Lamps == _lampsAt)
            {
                return;
            }

            _lampsAt = look.Lamps;
            foreach (var (lamp, own) in _lamps)
            {
                if (lamp != null)
                {
                    lamp.intensity = own * (1f + look.Lamps);
                }
            }
        }

        /// <param name="shade">See <see cref="WeatherLook.Shade"/>.</param>
        public static void Shaders(in SceneLight look, Vector3 shade = default)
        {
            Shader.SetGlobalVector(ShadeId, shade);
            Shader.SetGlobalFloat(CoverId, look.SkyCover);
            Shader.SetGlobalVector(SkyColourId, look.SkyColour.linear); // a vector: Unity must not change the numbers once more
            Shader.SetGlobalVector(LeavesId, look.Leaves);
            Shader.SetGlobalVector(SeaId, look.Sea);
            Shader.SetGlobalFloat(SunId, look.Glitter);
            Shader.SetGlobalVector(TopId, With(look.SkyTop, look.DaySky));
            Shader.SetGlobalVector(LowId, With(look.SkyLow, look.Stars));
            Shader.SetGlobalVector(CloudId, With(look.Clouds, look.CloudShare));
            Shader.SetGlobalVector(DiscId, new Vector4(look.Disc.x, look.Disc.y, look.Disc.z, look.DiscShare));
            Shader.SetGlobalVector(DiscColourId, With(look.DiscColour, look.IsMoon ? 1f : 0f));
            Shader.SetGlobalVector(PaintedId, look.PaintedSun);
        }

        private static Vector4 With(Color colour, float fourth)
        {
            var c = colour.linear;
            return new Vector4(c.r, c.g, c.b, fourth);
        }
    }
}
