using UnityEngine;

namespace Game.Core
{
    /// <summary>
    /// Plays every sound of the game on clients (never on the dedicated server or in batch mode): a fixed pool of voices, so
    /// a horde never starts hundreds. Browsers have no mixer effects, filters or custom distance curves, so distance, walls
    /// and ducking are volume only, worked out here each frame: a voice sits one metre from the listener in the direction
    /// of its sound. No allocation per sound.
    /// </summary>
    public static class GameAudio
    {
        /// <summary>The <see cref="SoundSet"/> in the local registry (<c>Entry.Data</c>).</summary>
        public const string SetId = "sound.game";

        public const int VoiceCount = 28;
        private const float SpeedOfSound = 343f;

        private static GameAudioHost _host;
        private static SoundSet _set;
        private static bool _looked;

        /// <summary>What stops a sound on its way: from the listener to the sound, true = something solid is between. Set by the game.</summary>
        public static System.Func<Vector3, Vector3, bool> Occluder { get; set; }

        public static SoundSet Set
        {
            get
            {
                if (!_looked)
                {
                    _looked = true;
                    _set = AssetRegistry.Resolve(SetId, null)?.Data as SoundSet;
                }

                return _set;
            }
            set // tests
            {
                _set = value;
                _looked = true;
            }
        }

        /// <summary>A sound that was started; a default one is nothing and can be asked the same.</summary>
        public readonly struct Voice
        {
            private readonly int _index;
            private readonly int _serial;

            internal Voice(int index, int serial)
            {
                _index = index;
                _serial = serial;
            }

            public bool IsPlaying => _serial != 0 && _host != null && _host.IsPlaying(_index, _serial);

            /// <summary>Ends it with a very short fade, so it does not click.</summary>
            public void Stop()
            {
                if (_serial != 0 && _host != null) _host.Stop(_index, _serial);
            }
        }

        private static bool Silent => GameInfo.IsDedicatedServer || Application.isBatchMode || !Application.isPlaying;

        public static bool Has(string id) => Set != null && Set.Find(id) != null;

        /// <summary>At a place in the world.</summary>
        public static Voice Play(string id, Vector3 at, float gain = 1f, float pitch = 1f) => Start(id, at, null, false, gain, pitch);

        /// <summary>Moves with something (reload sounds, steps).</summary>
        public static Voice Play(string id, Transform with, Vector3 offset, float gain = 1f, float pitch = 1f) =>
            with != null ? Start(id, offset, with, false, gain, pitch) : default;

        /// <summary>In the player's ears: its own gun, hit markers, what it picks up.</summary>
        public static Voice PlayOwn(string id, float gain = 1f, float pitch = 1f) => Start(id, Vector3.zero, null, true, gain, pitch);

        /// <summary>One clip that is not in the set (the zombies have a sheet of their own).</summary>
        public static Voice PlayClip(AudioClip clip, Transform with, Vector3 offset, float volume, float pitch, float near, float far, int priority)
        {
            if (Silent || clip == null || with == null || !Host(out var host) || host.Distance(with.TransformPoint(offset)) >= far)
            {
                return default;
            }

            return host.Begin(clip, null, offset, with, false, volume, pitch, near, far, priority, 0f);
        }

        private static Voice Start(string id, Vector3 at, Transform with, bool own, float gain, float pitch)
        {
            if (Silent)
            {
                return default;
            }

            var sound = Set != null ? Set.Find(id) : null;
            if (sound == null || sound.Clips == null || sound.Clips.Length == 0 || gain <= 0f || !Host(out var host))
            {
                return default;
            }

            var pick = Pick(sound.Clips.Length, sound.Last, Random.value);
            sound.Last = pick;
            var clip = sound.Clips[pick];
            if (clip == null)
            {
                return default;
            }

            var distance = own ? 0f : host.Distance(with != null ? with.TransformPoint(at) : at);
            if (distance >= sound.Far)
            {
                return default;
            }

            return host.Begin(clip, sound, at, with, own, sound.Volume * gain, pitch * (1f + Random.Range(-sound.PitchSpread, sound.PitchSpread)),
                sound.Near, sound.Far, sound.Priority, sound.Delay + (sound.Travels && !own ? distance / SpeedOfSound : 0f));
        }

        /// <summary>One of <paramref name="count"/>, never <paramref name="last"/> again. <paramref name="random"/> is 0..1.</summary>
        public static int Pick(int count, int last, float random)
        {
            if (count <= 1)
            {
                return 0;
            }

            if (last < 0 || last >= count)
            {
                return Mathf.Min(count - 1, (int)(random * count));
            }

            var pick = Mathf.Min(count - 2, (int)(random * (count - 1)));
            return pick >= last ? pick + 1 : pick;
        }

        /// <summary>The share of its volume a sound has at a distance: full up to near, silent from far on, and fast off at first.</summary>
        public static float Loudness(float distance, float near, float far)
        {
            if (distance <= near)
            {
                return 1f;
            }

            var left = 1f - Mathf.Clamp01((distance - near) / Mathf.Max(0.01f, far - near));
            return left * left;
        }

        private static bool Host(out GameAudioHost host)
        {
            if (_host == null)
            {
                var go = new GameObject("Game audio");
                Object.DontDestroyOnLoad(go);
                _host = go.AddComponent<GameAudioHost>();
            }

            host = _host;
            return true;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _host = null;
            _set = null;
            _looked = false;
            Occluder = null;
        }
    }
}
