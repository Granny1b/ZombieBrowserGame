using System;
using System.Collections;
using Game.Core;
using Game.Net;
using UnityEngine;

namespace Game.Weather
{
    /// <summary>
    /// Rain, wind and thunder (ADR 048 D6). No files: all of it is noise that <see cref="WeatherNoise"/> makes when the first
    /// weather comes, so there is nothing to download and the loops have no gap. Quiet enough that steps are heard, and as loud
    /// for everybody as the other effects: it is information.
    /// </summary>
    public sealed class WeatherSound : MonoBehaviour
    {
        private const float RoofLook = 0.25f; // seconds between two looks up
        private const float RoofMetres = 40f;

        private const float RainLoud = 0.30f, RoofLoud = 0.26f, WindLoud = 0.34f, ThunderLoud = 0.8f;
        private const float SpeedOfSound = 343f;

        private AudioSource _rain, _roof, _wind;
        private AudioClip[] _claps;
        private bool _begun, _ready;
        private float _under, _isUnder, _nextLook;
        private float _rainNow, _windNow;
        private uint _heard = uint.MaxValue;

        /// <summary>One for the even spans and one for the odd ones: a clap may still roll when the next flash comes.</summary>
        private readonly Clap[] _thunder = { new Clap(), new Clap() };

        private sealed class Clap
        {
            public AudioSource Source;
            public AudioClip Sound;
            public float At, Loud;
        }

        /// <summary>Every picture.</summary>
        public void Hear(in SceneLight look, double tick)
        {
            if (!_begun)
            {
                if (look.Rain <= 0f && look.Wind <= 0f && look.Flashes <= 0f)
                {
                    return;
                }

                _begun = true;
                StartCoroutine(Make());
            }

            if (!_ready)
            {
                return;
            }

            var ears = Camera.main;
            if (ears != null && Time.unscaledTime >= _nextLook)
            {
                _nextLook = Time.unscaledTime + RoofLook;
                _isUnder = Physics.Raycast(ears.transform.position, Vector3.up, RoofMetres, GameLayers.LevelMask, QueryTriggerInteraction.Ignore) ? 1f : 0f;
            }

            var step = Time.unscaledDeltaTime * 1.5f;
            _under = Mathf.MoveTowards(_under, _isUnder, step);
            _rainNow = Mathf.MoveTowards(_rainNow, Mathf.Sqrt(look.Rain), step);
            _windNow = Mathf.MoveTowards(_windNow, Mathf.Clamp01(look.Wind / 14f), step);
            var loud = GameSettings.Active.LoudnessOf(SoundGroup.Effects);
            Play(_rain, _rainNow * Mathf.Lerp(1f, 0.25f, _under) * RainLoud * loud);
            Play(_roof, _rainNow * _under * RoofLoud * loud);
            Play(_wind, _windNow * Mathf.Lerp(1f, 0.4f, _under) * WindLoud * loud);
            Thunder(look.Flashes, tick, loud);
        }

        private void Thunder(float flashes, double tick, float loud)
        {
            var whole = (uint)(long)Math.Floor(tick);
            var span = whole / Lightning.SpanTicks;
            if (span != _heard && flashes > 0f && Lightning.TryOf(span, flashes, out var begins, out var metres) && whole % Lightning.SpanTicks >= begins)
            {
                _heard = span;
                if (whole % Lightning.SpanTicks < begins + NetworkTimings.ServerTickRate) // not one from before we came
                {
                    var clap = _thunder[span & 1];
                    clap.At = Time.unscaledTime + metres / SpeedOfSound;
                    clap.Loud = Mathf.Lerp(1f, 0.35f, metres / 2650f);
                    clap.Sound = _claps[metres < 900f ? 0 : 1];
                }
            }

            foreach (var clap in _thunder)
            {
                if (clap.At > 0f && Time.unscaledTime >= clap.At)
                {
                    clap.At = 0f;
                    clap.Source.clip = clap.Sound;
                    clap.Source.Play();
                }

                clap.Source.volume = clap.Loud * Mathf.Lerp(1f, 0.6f, _under) * ThunderLoud * loud;
            }
        }

        private static void Play(AudioSource source, float volume)
        {
            source.volume = volume;
            if (volume > 0.001f != source.isPlaying)
            {
                if (volume > 0.001f) source.Play();
                else source.Stop();
            }
        }

        /// <summary>One sound in a picture, so that none of them takes long.</summary>
        private IEnumerator Make()
        {
            _rain = Source("Rain", WeatherNoise.Rain(), true);
            yield return null;
            _roof = Source("Rain on a roof", WeatherNoise.Roof(), true);
            yield return null;
            _wind = Source("Wind", WeatherNoise.Wind(), true);
            yield return null;
            var near = Clip("Thunder", WeatherNoise.Thunder(true));
            yield return null;
            _claps = new[] { near, Clip("Far thunder", WeatherNoise.Thunder(false)) };
            foreach (var clap in _thunder)
            {
                clap.Source = Source("Thunder", (null, 0), false);
            }

            _ready = true;
        }

        private AudioSource Source(string what, (float[] Samples, int Rate) sound, bool loops)
        {
            var source = gameObject.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.loop = loops;
            source.spatialBlend = 0f;
            source.volume = 0f;
            source.clip = sound.Samples != null ? Clip(what, sound) : null;
            return source;
        }

        private static AudioClip Clip(string what, (float[] Samples, int Rate) sound)
        {
            var clip = AudioClip.Create(what, sound.Samples.Length, 1, sound.Rate, false);
            clip.SetData(sound.Samples, 0);
            return clip;
        }

        private void OnDestroy()
        {
            foreach (var source in new[] { _rain, _roof, _wind })
            {
                if (source != null) Destroy(source.clip);
            }

            foreach (var clap in _claps ?? Array.Empty<AudioClip>())
            {
                Destroy(clap);
            }
        }
    }

    /// <summary>The samples of the weather's sounds, made from noise. The same every time. Pure.</summary>
    public static class WeatherNoise
    {
        private const int Rate = 22050;

        private sealed class Noise
        {
            private uint _state;

            public Noise(uint seed) => _state = seed;

            /// <summary>-1 to 1.</summary>
            public float Next()
            {
                _state ^= _state << 13;
                _state ^= _state >> 17;
                _state ^= _state << 5;
                return _state * (2f / 4294967296f) - 1f;
            }
        }

        /// <summary>Outside: a bright hiss, and single drops near by.</summary>
        public static (float[], int) Rain()
        {
            var noise = new Noise(4801);
            var all = Loop(5f, (samples, count) =>
            {
                float low = 0f, dull = 0f;
                for (var i = 0; i < count; i++)
                {
                    var white = noise.Next();
                    low += 0.16f * (white - low);
                    dull += 0.62f * (white - low - dull);
                    samples[i] = dull * 0.32f;
                }

                Drops(samples, count, noise, 260f, 0.10f, 0.0012f, 0.004f, 1800f, 5200f);
            });
            return (all, Rate);
        }

        /// <summary>Under a roof: the same rain through wood and tin, lower.</summary>
        public static (float[], int) Roof()
        {
            var noise = new Noise(4802);
            var all = Loop(5f, (samples, count) =>
            {
                float one = 0f, two = 0f;
                for (var i = 0; i < count; i++)
                {
                    one += 0.11f * (noise.Next() - one);
                    two += 0.11f * (one - two);
                    samples[i] = two * 1.5f;
                }

                Drops(samples, count, noise, 90f, 0.16f, 0.004f, 0.016f, 180f, 620f);
            });
            return (all, Rate);
        }

        /// <summary>Slow gusts: noise in a narrow band that wanders up and down.</summary>
        public static (float[], int) Wind()
        {
            const float seconds = 12f;
            var noise = new Noise(4803);
            var all = Loop(seconds, (samples, count) =>
            {
                float low = 0f, band = 0f;
                for (var i = 0; i < count; i++)
                {
                    // Whole waves in the loop, so its end fits its beginning.
                    var t = 2f * Mathf.PI * i / (seconds * Rate);
                    var gust = 0.5f + 0.27f * Mathf.Sin(t * 2f) + 0.23f * Mathf.Sin(t * 5f + 1.3f);
                    var f = 2f * Mathf.Sin(Mathf.PI * Mathf.Lerp(170f, 460f, gust) / Rate);
                    low += f * band;
                    var high = noise.Next() - low - 0.42f * band;
                    band += f * high;
                    samples[i] = band * Mathf.Lerp(0.10f, 0.34f, gust);
                }
            });
            return (all, Rate);
        }

        /// <summary>A near one cracks before it rolls.</summary>
        public static (float[], int) Thunder(bool near)
        {
            var noise = new Noise(near ? 4804u : 4805u);
            var count = (int)(Rate * (near ? 5f : 6.5f));
            var samples = new float[count];
            var rolls = near ? new[] { (0.02f, 1f, 1.1f), (0.5f, 0.75f, 1.3f), (1.3f, 0.5f, 1.4f), (2.3f, 0.3f, 1.2f) }
                : new[] { (0.1f, 0.6f, 1.6f), (1.0f, 1f, 1.7f), (2.2f, 0.7f, 1.8f), (3.4f, 0.4f, 1.6f) };
            float one = 0f, two = 0f, crack = 0f;
            var cut = near ? 0.055f : 0.026f;
            for (var i = 0; i < count; i++)
            {
                var t = i / (float)Rate;
                var loud = 0f;
                foreach (var (at, strength, fade) in rolls)
                {
                    var since = t - at;
                    if (since > 0f) loud += strength * Mathf.Min(1f, since * (near ? 60f : 6f)) * Mathf.Exp(-since * 3f / fade);
                }

                var white = noise.Next();
                one += cut * (white - one);
                two += cut * (one - two);
                crack += 0.4f * (white - crack);
                samples[i] = two * loud * 6f + (near ? crack * 0.5f * Mathf.Exp(-t * 16f) : 0f);
                samples[i] *= Mathf.Clamp01((count - i) / (Rate * 0.5f));
            }

            Limit(samples, 0.9f);
            return (samples, Rate);
        }

        /// <summary>Short rings at random moments.</summary>
        private static void Drops(float[] samples, int count, Noise noise, float perSecond, float loud, float shortest, float longest, float lowest, float highest)
        {
            var drops = (int)(perSecond * count / Rate);
            for (var d = 0; d < drops; d++)
            {
                var at = (int)((noise.Next() * 0.5f + 0.5f) * (count - 1));
                var fade = Mathf.Lerp(shortest, longest, noise.Next() * 0.5f + 0.5f) * Rate;
                var step = 2f * Mathf.PI * Mathf.Lerp(lowest, highest, noise.Next() * 0.5f + 0.5f) / Rate;
                var strength = noise.Next();
                strength *= strength * strength * loud;
                var end = Mathf.Min(count, at + (int)(fade * 5f));
                for (var i = at; i < end; i++)
                {
                    samples[i] += strength * Mathf.Exp((at - i) / fade) * Mathf.Sin((i - at) * step);
                }
            }
        }

        /// <summary>Makes a little more than needed and mixes the rest into the beginning: the loop has no seam.</summary>
        private static float[] Loop(float seconds, Action<float[], int> fill)
        {
            var count = (int)(seconds * Rate);
            var over = Rate / 4;
            var raw = new float[count + over];
            fill(raw, raw.Length);
            var samples = new float[count];
            Array.Copy(raw, samples, count);
            for (var i = 0; i < over; i++)
            {
                var t = i / (float)over;
                samples[i] = raw[i] * Mathf.Sqrt(t) + raw[count + i] * Mathf.Sqrt(1f - t); // noise adds up by its power
            }

            Limit(samples, 0.8f);
            return samples;
        }

        private static void Limit(float[] samples, float peak)
        {
            var most = 0f;
            foreach (var sample in samples) most = Mathf.Max(most, Mathf.Abs(sample));
            var by = most > 0f ? peak / most : 0f;
            for (var i = 0; i < samples.Length; i++) samples[i] *= by;
        }
    }
}
