using System;
using Game.Core;
using UnityEngine;
using UnityEngine.Audio;

namespace Game.Zombies
{
    /// <summary>Local presentation. Samples the destination state during blends and never infers damage.</summary>
    [RequireComponent(typeof(ModularZombie)), DisallowMultipleComponent]
    public sealed class ZombieAudio : MonoBehaviour
    {
        public ZombieSoundBank bank;
        public AudioMixerGroup output;
        [Range(0, 1)] public float voiceLevel = .8f;
        [Range(0, 1)] public float bodyLevel = .74f;
        [Range(0, 1)] public float movementLevel = .67f;
        [Min(2)] public float audibleRange = 24f;
        public event Action<ZombieSound> Played;

        private ModularZombie body;
        private Animator animator;
        private ZombieSoundBank.Track track;
        private int state, waitingFor, nextBody;
        private float cursor, nextBreath, voicePitch;
        private System.Random random;
        private int[] previous;
        private readonly AudioSource[] channels = new AudioSource[4];

        private void Awake()
        {
            if (GameInfo.IsDedicatedServer) { enabled = false; return; }
            body = GetComponent<ModularZombie>();
            animator = GetComponent<Animator>();
            random = new System.Random(GetInstanceID());
            voicePitch = Range(.91f, 1.07f);
        }

        private float Range(float low, float high) => Mathf.Lerp(low, high, (float)random.NextDouble());

        private void OnEnable()
        {
            if (!body) return;
            body.PartSevered += OnSever;
            body.PresentationReset += ResetPlayback;
            body.MotionStarted += Begin;
            ResetPlayback();
        }

        private void OnDisable()
        {
            if (!body) return;
            body.PartSevered -= OnSever;
            body.PresentationReset -= ResetPlayback;
            body.MotionStarted -= Begin;
            ResetPlayback();
        }

        private void ResetPlayback()
        {
            foreach (var source in channels)
                if (source) source.Stop();
            track = null;
            state = waitingFor = 0;
            nextBreath = Time.time + Range(.3f, 2.7f);
        }

        private void Begin(string clip, float normalized)
        {
            if (!bank) return;
            state = waitingFor = Animator.StringToHash(clip);
            track = bank.Find(state);
            // Snapshots may begin partway through an action or on a settled corpse.
            cursor = normalized > 0 ? normalized : -.001f;
            if (body.IsDead && channels[0]) channels[0].Stop();
        }

        private void LateUpdate()
        {
            if (!bank || !animator.isActiveAndEnabled || !animator.isInitialized || !animator.runtimeAnimatorController) return;
            var info = animator.IsInTransition(0) ? animator.GetNextAnimatorStateInfo(0) : animator.GetCurrentAnimatorStateInfo(0);
            if (waitingFor != 0 && info.shortNameHash != waitingFor) return;
            waitingFor = 0;
            if (state != info.shortNameHash)
            {
                state = info.shortNameHash;
                track = bank.Find(state);
                cursor = -.001f;
            }
            if (track == null) return;
            float now = track.loop ? info.normalizedTime : Mathf.Min(1, info.normalizedTime);
            if (now <= cursor) return;
            // Do not dump a backlog of old contacts when animation resumes after culling.
            float from = Mathf.Max(cursor, now - .24f / Mathf.Max(.01f, track.seconds));
            int cycle = track.loop ? Mathf.Max(0, Mathf.FloorToInt(from)) : 0;
            for (; cycle <= Mathf.FloorToInt(now); ++cycle)
            {
                foreach (var cue in track.cues)
                {
                    float at = cycle + cue.at;
                    if (at > from && at <= now) Emit(cue.sound, cue.gain, cue.side);
                }
                if (!track.loop) break;
            }
            cursor = now;
        }

        private void OnSever(ZombiePart part)
        {
            Emit(ZombieSound.Sever, 1);
            if (!body.IsDead) Emit(ZombieSound.Pain, .88f);
        }

        // Call these from confirmed gameplay events. A swing or jaw snap alone never signals a hit.
        public void PlayImpact() => Emit(ZombieSound.Impact, 1);
        public void PlayAlert(bool scream = false) => Emit(scream ? ZombieSound.Scream : ZombieSound.Alert, 1);
        public void PlayPain() => Emit(ZombieSound.Pain, .9f);

        private AudioSource Channel(int index)
        {
            if (channels[index]) return channels[index];
            var child = new GameObject(index == 0 ? "Voice" : index == 1 ? "Ground" : "Body " + (index - 1));
            child.transform.SetParent(transform, false);
            var source = channels[index] = child.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.spatialBlend = 1;
            source.dopplerLevel = 0;
            source.rolloffMode = AudioRolloffMode.Linear;
            source.minDistance = 1.35f;
            source.priority = index == 0 ? 108 : index == 1 ? 180 : 135;
            return source;
        }

        private void Emit(ZombieSound sound, float gain, int side = 0)
        {
            if (!isActiveAndEnabled || !body || !bank || bank.sheet?.groups == null) return;
            bool vocal = sound <= ZombieSound.Death;
            bool movement = sound >= ZombieSound.Step;
            if (vocal && (ZombieAnatomy.Headless(body.Loss) || (body.IsDead && sound != ZombieSound.Death))) return;
            if (sound == ZombieSound.Palm && side != 0 &&
                ZombieAnatomy.Missing(body.Loss, side > 0 ? ZombiePart.HandL : ZombiePart.HandR)) return;
            if (sound == ZombieSound.Step || sound == ZombieSound.Run)
            {
                if (body.NeedsCrawl) return;
            }
            if (sound == ZombieSound.Breath || sound == ZombieSound.Groan)
            {
                if (Time.time < nextBreath || (channels[0] && channels[0].isPlaying)) return;
                nextBreath = Time.time + Range(3.1f, 6.7f);
            }

            var groups = bank.sheet.groups;
            int id = (int)sound;
            if ((uint)id >= groups.Length) return;
            var clips = groups[id]?.clips;
            if (clips == null || clips.Length == 0) return;
            if (previous == null || previous.Length != groups.Length) previous = new int[groups.Length];
            int pick = random.Next(clips.Length);
            if (clips.Length > 1 && previous[id] == pick + 1)
                pick = (pick + random.Next(1, clips.Length)) % clips.Length;
            if (!clips[pick]) return;
            previous[id] = pick + 1;

            // Keep the ground channel free for the long drag beneath each palm contact.
            int index = vocal ? 0 : movement && sound != ZombieSound.Palm ? 1 : 2 + (nextBody++ & 1);
            var source = Channel(index);
            float height = movement || sound == ZombieSound.Fall ? .12f : body.NeedsCrawl ? .36f : vocal ? 1.47f : .91f;
            source.transform.localPosition = new Vector3(.16f * side, height, 0);
            source.outputAudioMixerGroup = output;
            source.maxDistance = audibleRange * (movement ? .48f : vocal ? 1 : .73f);
            source.pitch = vocal ? voicePitch * Range(.962f, 1.038f) : Range(.91f, 1.09f);
            source.volume = gain * (vocal ? voiceLevel : movement ? movementLevel : bodyLevel) * Range(.91f, 1);
            source.clip = clips[pick];
            source.Play();
            Played?.Invoke(sound);
        }
    }
}
