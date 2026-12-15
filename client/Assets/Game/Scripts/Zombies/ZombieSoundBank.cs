using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Zombies
{
    // Serialized by index in the cue sheet. Append new families at the end.
    public enum ZombieSound
    {
        Breath, Groan, Alert, Scream, Snarl, Heavy, Pain, Death, Swing, Bite,
        Impact, Sever, Fall, Step, Run, Scuff, Palm, Drag
    }

    [CreateAssetMenu(menuName = "Game/Zombie sound bank")]
    public sealed class ZombieSoundBank : ScriptableObject
    {
        [Serializable]
        public class Family
        {
            public string name;
            public int count;
            public AudioClip[] clips;
        }

        [Serializable]
        public struct Cue
        {
            [Range(0, 1)] public float at;
            public ZombieSound sound;
            [Range(0, 1)] public float gain;
            [Tooltip("1 for left, -1 for right, 0 for either")] public int side;
        }

        [Serializable]
        public class Track
        {
            public string name;
            public bool loop;
            public float seconds;
            public Cue[] cues;
        }

        [Serializable]
        public class Sheet
        {
            public Family[] groups;
            public Track[] tracks;
        }

        public Sheet sheet;
        [NonSerialized] private Dictionary<int, Track> lookup;

        private void OnValidate() => lookup = null;

        public Track Find(int state)
        {
            if (sheet?.tracks == null) return null;
            if (lookup == null)
            {
                lookup = new Dictionary<int, Track>(sheet.tracks.Length);
                foreach (var track in sheet.tracks)
                    lookup[Animator.StringToHash(track.name)] = track;
            }
            lookup.TryGetValue(state, out Track value);
            return value;
        }
    }
}
