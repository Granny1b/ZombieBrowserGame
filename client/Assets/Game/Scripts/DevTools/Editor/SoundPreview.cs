using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Plays a clip in a tool window, without Play mode (the game's own <c>GameAudio</c> is silent there). Unity's preview
    /// player is internal, so it is reached by reflection, with a hidden AudioSource behind it when it is not there. It has no
    /// volume, so a softer sound is played from a softer copy. A preview that does not work is a warning, never an exception.
    /// </summary>
    public static class SoundPreview
    {
        private const BindingFlags Statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private static readonly Type AudioUtil = typeof(AudioImporter).Assembly.GetType("UnityEditor.AudioUtil");
        private static readonly MethodInfo PlayClip = AudioUtil?.GetMethod("PlayPreviewClip", Statics, null, new[] { typeof(AudioClip), typeof(int), typeof(bool) }, null);
        private static readonly MethodInfo StopClips = AudioUtil?.GetMethod("StopAllPreviewClips", Statics, null, Type.EmptyTypes, null);
        private static readonly MethodInfo IsPlaying = AudioUtil?.GetMethod("IsPreviewClipPlaying", Statics, null, Type.EmptyTypes, null);

        private static AudioSource _source;
        private static AudioClip _softer;

        static SoundPreview()
        {
            AssemblyReloadEvents.beforeAssemblyReload += Stop; // else the hidden objects stay behind
        }

        /// <param name="volume">0..1, as <c>SoundSet.Sound.Volume</c>.</param>
        public static void Play(AudioClip clip, float volume = 1f)
        {
            Stop();
            if (clip == null || volume <= 0f)
            {
                return;
            }

            try
            {
                if (PlayClip == null || StopClips == null)
                {
                    PlayFromSource(clip, volume);
                    return;
                }

                _softer = Softer(clip, volume);
                PlayClip.Invoke(null, new object[] { _softer != null ? _softer : clip, 0, false });
                if (_softer != null && IsPlaying != null && !(bool)IsPlaying.Invoke(null, null))
                {
                    PlayClip.Invoke(null, new object[] { clip, 0, false }); // too loud is better than nothing
                }
            }
            catch (Exception e)
            {
                Warn(e);
            }
        }

        public static void Stop()
        {
            try
            {
                StopClips?.Invoke(null, null);
                if (_source != null)
                {
                    Object.DestroyImmediate(_source.gameObject);
                }

                if (_softer != null)
                {
                    Object.DestroyImmediate(_softer);
                }
            }
            catch (Exception e)
            {
                Warn(e);
            }
        }

        private static void PlayFromSource(AudioClip clip, float volume)
        {
            var go = EditorUtility.CreateGameObjectWithHideFlags("Sound preview", HideFlags.HideAndDontSave, typeof(AudioSource));
            _source = go.GetComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.spatialBlend = 0f;
            _source.clip = clip;
            _source.volume = volume;
            _source.Play();
        }

        /// <summary>Null when the clip can be played as it is, or its samples cannot be read.</summary>
        private static AudioClip Softer(AudioClip clip, float volume)
        {
            if (volume > 0.99f || clip.loadType != AudioClipLoadType.DecompressOnLoad || !clip.LoadAudioData())
            {
                return null;
            }

            var samples = new float[clip.samples * clip.channels];
            if (samples.Length == 0 || !clip.GetData(samples, 0))
            {
                return null;
            }

            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] *= volume;
            }

            var copy = AudioClip.Create(clip.name, clip.samples, clip.channels, clip.frequency, false);
            copy.hideFlags = HideFlags.HideAndDontSave;
            copy.SetData(samples, 0);
            return copy;
        }

        private static void Warn(Exception e) => Debug.LogWarning($"[Sound preview] {(e.InnerException ?? e).Message}");
    }
}
