using UnityEngine;

namespace Game.Core
{
    /// <summary>The voices of <see cref="GameAudio"/>.</summary>
    [DefaultExecutionOrder(2000)] // after the camera and everything that moves
    internal sealed class GameAudioHost : MonoBehaviour
    {
        private const float BehindWall = 0.5f;
        private const float StopSeconds = 0.04f;
        private const float DuckHold = 0.06f;
        private const float DuckPerSecond = 4f;

        private struct Channel
        {
            public AudioSource Source;
            public SoundSet.Sound Sound;
            public Transform With;
            public Vector3 At;
            public bool Active, Own, Started, Following;
            public float Volume, Near, Far, StartAt, StopAt, Wall;
            public float Loudness; // as it is now, without the player's own volume
            public int Priority, Serial;
        }

        private readonly Channel[] _channels = new Channel[GameAudio.VoiceCount];
        private Transform _ears;
        private float _nextLook;
        private float _duck, _duckUntil;
        private int _duckPriority;
        private int _serial;
        private int _wallTurn;

        private void Awake()
        {
            for (var i = 0; i < _channels.Length; i++)
            {
                var child = new GameObject("Voice " + i);
                child.transform.SetParent(transform, false);
                var source = child.AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.dopplerLevel = 0f;
                source.rolloffMode = AudioRolloffMode.Linear;
                source.minDistance = 10f; // the distance is in the volume; the source only gives the direction
                source.maxDistance = 500f;
                _channels[i].Source = source;
            }

            FindEars();
        }

        private void FindEars()
        {
            _nextLook = Time.unscaledTime + 0.5f;
            var listener = FindFirstObjectByType<AudioListener>();
            _ears = listener != null ? listener.transform : null;
        }

        public float Distance(Vector3 at)
        {
            if (_ears == null && Time.unscaledTime >= _nextLook)
            {
                FindEars();
            }

            return _ears != null ? Vector3.Distance(_ears.position, at) : 0f;
        }

        public bool IsPlaying(int index, int serial) => _channels[index].Active && _channels[index].Serial == serial;

        public void Stop(int index, int serial)
        {
            if (IsPlaying(index, serial) && _channels[index].StopAt <= 0f)
            {
                _channels[index].StopAt = Time.unscaledTime + StopSeconds;
            }
        }

        public GameAudio.Voice Begin(AudioClip clip, SoundSet.Sound sound, Vector3 at, Transform with, bool own, float volume, float pitch,
            float near, float far, int priority, float delay)
        {
            var index = Take(sound, priority, volume * (own ? 1f : GameAudio.Loudness(Distance(with != null ? with.TransformPoint(at) : at), near, far)));
            if (index < 0)
            {
                return default;
            }

            ref var c = ref _channels[index];
            c.Sound = sound;
            c.With = with;
            c.Following = with != null;
            c.At = at;
            c.Own = own;
            c.Active = true;
            c.Started = false;
            c.Volume = volume;
            c.Near = near;
            c.Far = far;
            c.Priority = priority;
            c.StartAt = Time.unscaledTime + delay;
            c.StopAt = 0f;
            c.Wall = 1f;
            c.Serial = ++_serial;
            c.Source.Stop();
            c.Source.clip = clip;
            c.Source.pitch = Mathf.Clamp(pitch, 0.4f, 2.5f);
            c.Source.spatialBlend = own ? 0f : 1f;
            if (!own)
            {
                c.Wall = Wall(c);
            }

            if (sound != null && sound.Duck > 0f)
            {
                var duck = sound.Duck * (own ? 1f : 0.6f * GameAudio.Loudness(Distance(at), near, far * 0.4f));
                if (duck >= _duck)
                {
                    _duck = duck;
                    _duckPriority = priority;
                    _duckUntil = Time.unscaledTime + DuckHold;
                }
            }

            // In this frame: a gun's sound must not wait for LateUpdate of the next one.
            if (delay <= 0f)
            {
                Place(ref c);
                c.Source.Play();
                c.Started = true;
            }

            return new GameAudio.Voice(index, c.Serial);
        }

        private int Take(SoundSet.Sound sound, int priority, float loudness)
        {
            int free = -1, first = -1, same = 0, weakest = -1;
            var weakestScore = priority + loudness;
            for (var i = 0; i < _channels.Length; i++)
            {
                ref var c = ref _channels[i];
                if (!c.Active)
                {
                    free = free < 0 ? i : free;
                    continue;
                }

                if (sound != null && c.Sound == sound && c.StopAt <= 0f)
                {
                    // The first to go: somebody else's before the player's own, then the oldest.
                    same++;
                    if (first < 0 || (_channels[first].Own && !c.Own) || (_channels[first].Own == c.Own && c.Serial < _channels[first].Serial))
                    {
                        first = i;
                    }
                }

                var score = c.Priority + c.Loudness; // the new sound's loudness knows nothing of the player's volume either
                if (score < weakestScore)
                {
                    weakestScore = score;
                    weakest = i;
                }
            }

            if (sound != null && same >= sound.Voices)
            {
                if (free < 0)
                {
                    return first;
                }

                _channels[first].StopAt = Time.unscaledTime + StopSeconds; // fades, so automatic fire does not click
            }

            return free >= 0 ? free : weakest;
        }

        private static float Master => GameAudio.Set != null ? GameAudio.Set.Master : 0.9f;

        private static Vector3 PlaceOf(in Channel c) => c.With != null ? c.With.TransformPoint(c.At) : c.At;

        private float Wall(in Channel c)
        {
            var at = PlaceOf(c);
            return _ears != null && GameAudio.Occluder != null && GameAudio.Occluder(_ears.position, at) ? BehindWall : 1f;
        }

        private void Place(ref Channel c)
        {
            var volume = c.Volume * Master;
            if (!c.Own && _ears != null)
            {
                var way = PlaceOf(c) - _ears.position;
                var distance = way.magnitude;
                volume *= GameAudio.Loudness(distance, c.Near, c.Far) * c.Wall;
                c.Source.transform.position = _ears.position + (distance > 1f ? way / distance : way);
            }

            if (c.Priority < _duckPriority)
            {
                volume *= 1f - _duck;
            }

            if (c.StopAt > 0f)
            {
                volume *= Mathf.Clamp01((c.StopAt - Time.unscaledTime) / StopSeconds);
            }

            c.Loudness = Mathf.Clamp01(volume);
            c.Source.volume = c.Loudness * GameSettings.Active.LoudnessOf(SoundGroup.Effects);
        }

        private void LateUpdate()
        {
            var now = Time.unscaledTime;
            if ((_ears == null || !_ears.gameObject.activeInHierarchy) && now >= _nextLook)
            {
                FindEars();
            }

            if (now > _duckUntil)
            {
                _duck = Mathf.Max(0f, _duck - DuckPerSecond * Time.unscaledDeltaTime);
                if (_duck <= 0f) _duckPriority = 0;
            }

            // One ray per frame, in turn: a sound that goes round a corner fades in half a second.
            _wallTurn = (_wallTurn + 1) % _channels.Length;
            for (var i = 0; i < _channels.Length; i++)
            {
                ref var c = ref _channels[i];
                if (!c.Active)
                {
                    continue;
                }

                if (c.Following && c.With == null) // its zombie or player is gone
                {
                    c.Source.Stop();
                    c.Active = false;
                    continue;
                }

                if (!c.Started)
                {
                    if (now < c.StartAt)
                    {
                        continue;
                    }

                    c.Started = true;
                    Place(ref c);
                    c.Source.Play();
                    continue;
                }

                if (!c.Source.isPlaying || (c.StopAt > 0f && now >= c.StopAt))
                {
                    c.Source.Stop();
                    c.Active = false;
                    c.With = null;
                    continue;
                }

                if (i == _wallTurn && !c.Own)
                {
                    c.Wall = Wall(c);
                }

                Place(ref c);
            }
        }
    }
}
