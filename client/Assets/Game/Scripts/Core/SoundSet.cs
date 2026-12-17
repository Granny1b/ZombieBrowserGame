using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Core
{
    /// <summary>
    /// The game's sounds by id (<c>sfx.weapon.pistol_light.fire</c>). The clips are made from bought packs, so the asset exists
    /// only in the git-ignored local registry (<see cref="GameAudio.SetId"/>, made by <c>Tools &gt; Setup &gt; Add Sounds To Local
    /// Registry</c>); without it the game is silent. Values edited in the inspector survive running the tool again.
    /// </summary>
    public sealed class SoundSet : ScriptableObject
    {
        [Serializable]
        public sealed class Sound
        {
            public string Id;

            [Tooltip("One is picked at random, never the same twice in a row.")]
            public AudioClip[] Clips = Array.Empty<AudioClip>();

            [Range(0f, 1f)] public float Volume = 1f;

            [Tooltip("Random pitch, +- this share.")]
            [Range(0f, 0.3f)] public float PitchSpread = 0.04f;

            [Tooltip("Full volume up to this distance, metres.")]
            [Min(0f)] public float Near = 2f;

            [Tooltip("Silent from this distance on, metres.")]
            [Min(0.1f)] public float Far = 30f;

            [Tooltip("At most so many at once; a new one ends the oldest.")]
            [Range(1, 12)] public int Voices = 4;

            [Tooltip("When all voices are busy, the lowest priority gives way.")]
            [Range(0, 10)] public int Priority = 5;

            [Tooltip("How much everything of a lower priority goes down while this starts, 0..1: room for the punch.")]
            [Range(0f, 1f)] public float Duck;

            [Tooltip("Travels at the speed of sound: far away it comes after the flash.")]
            public bool Travels;

            [Tooltip("Starts this much later, seconds (a round that goes in once the hand is at the gate).")]
            [Min(0f)] public float Delay;

            [NonSerialized] internal int Last = -1;
        }

        [Range(0f, 1f)] public float Master = 0.9f;
        public List<Sound> Sounds = new List<Sound>();

        [NonSerialized] private Dictionary<string, Sound> _byId;

        private void OnValidate() => _byId = null;

        /// <summary>Call after changing <see cref="Sounds"/> in code, so that <see cref="Find"/> looks again.</summary>
        public void Changed() => _byId = null;

        /// <summary>Null when there is no such sound.</summary>
        public Sound Find(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return null;
            }

            if (_byId == null)
            {
                _byId = new Dictionary<string, Sound>(Sounds.Count, StringComparer.Ordinal);
                foreach (var sound in Sounds)
                {
                    if (sound != null && !string.IsNullOrEmpty(sound.Id)) _byId[sound.Id] = sound;
                }
            }

            return _byId.TryGetValue(id, out var found) ? found : null;
        }
    }
}
