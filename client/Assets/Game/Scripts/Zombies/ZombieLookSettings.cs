using System;
using Game.Core;
using UnityEngine;

namespace Game.Zombies
{
    /// <summary>
    /// How much work the client spends on drawing zombies (ADR 026). Looks only: not shared with the server, not in a hash.
    /// Edit <c>Content/Zombies/Resources/ZombieLook.asset</c>, also in play mode.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Zombie Look Settings", fileName = "ZombieLook")]
    public sealed class ZombieLookSettings : ScriptableObject
    {
        public const string ResourcePath = "ZombieLook";

        [Header("Moving at the full frame rate")]
        [Tooltip("So many living bodies nearest to the camera. Each costs skinning and an Animator in every frame.")]
        [Range(0, 40)] public int FullMotionCount = 10;

        [Tooltip("Metres. Beyond this no body moves at the full frame rate.")]
        [Min(0f)] public float FullMotionDistance = 25f;

        [Tooltip("A body takes the place of another only when it is this much nearer (1.15 = 15%).")]
        [Range(1f, 2f)] public float Slack = 1.15f;

        [Tooltip("So many bodies may start, and so many stop, to move at the full frame rate in one frame.")]
        [Range(1, 20)] public int SwapsPerFrame = 2;

        [Header("Baked poses for all the others")]
        [Tooltip("New poses in one frame, all bodies together. The rest wait for the next frame.")]
        [Range(1, 80)] public int BakesPerFrame = 8;

        [Tooltip("Poses per second at each detail level, 0 = the original mesh.")]
        public float[] PosesPerSecond = { 15f, 15f, 10f, 7f };

        [Header("Shadows")]
        [Range(0, 40)] public int ShadowCount = 10;
        [Min(0f)] public float ShadowDistance = 20f;

        [Header("Mesh detail")]
        [Tooltip("Metres at a vertical field of view of 50 degrees from which level 1, 2 and 3 are used. Aiming counts as nearer.")]
        public float[] DetailDistances = { 12f, 25f, 45f };

        [Tooltip("A coarser level starts this much farther away than a finer one ends (1.1 = 10%).")]
        [Range(1f, 2f)] public float DetailSlack = 1.1f;

        [Tooltip("And only after this many seconds, so that letting go of the aim does not swap everything twice.")]
        [Min(0f)] public float DetailDelay = 0.5f;

        private static ZombieLookSettings _active;
        private static ZombieLookSettings _ofLevel;
        private static PictureLevel _level;

        /// <summary>For the player's picture level. Medium is the asset itself, so changes to it in play mode are seen there only.</summary>
        public static ZombieLookSettings Active
        {
            get
            {
                if (_active == null) _active = Resources.Load<ZombieLookSettings>(ResourcePath);
                if (_active == null) _active = CreateInstance<ZombieLookSettings>();
                var level = GameSettings.Active.Picture;
                if (level == PictureLevel.Medium) return _active;
                if (_ofLevel == null || _level != level)
                {
                    if (_ofLevel != null) DestroyImmediate(_ofLevel);
                    (_ofLevel, _level) = (_active.For(level), level);
                }

                return _ofLevel;
            }
        }

        /// <summary>
        /// A copy with less or more work (ADR 035). Only looks: how many zombies there are, where they stand and when they
        /// strike is the same for everybody. Those next to the player move in full on every level.
        /// </summary>
        public ZombieLookSettings For(PictureLevel level)
        {
            var copy = Instantiate(this);
            copy.hideFlags = HideFlags.DontSave;
            if (level == PictureLevel.Medium) return copy;
            var isLow = level == PictureLevel.Low;
            copy.FullMotionCount = Share(FullMotionCount, isLow ? 0.5f : 1.6f);
            copy.FullMotionDistance = FullMotionDistance * (isLow ? 0.7f : 1.4f);
            copy.BakesPerFrame = Share(BakesPerFrame, isLow ? 0.5f : 1.5f);
            copy.ShadowCount = Share(ShadowCount, isLow ? 0.3f : 1f);
            copy.ShadowDistance = ShadowDistance * (isLow ? 0.7f : 1.5f);
            for (var i = 0; i < copy.PosesPerSecond.Length; i++) copy.PosesPerSecond[i] = PosesPerSecond[i] * (isLow ? 0.7f : 1.3f);
            for (var i = 0; i < copy.DetailDistances.Length; i++) copy.DetailDistances[i] = DetailDistances[i] * (isLow ? 0.7f : 1.4f);
            return copy;

            int Share(int count, float share) => count > 0 ? Mathf.Max(1, Mathf.RoundToInt(count * share)) : 0;
        }

        public int Levels => DetailDistances.Length + 1;

        /// <summary>The level at this distance, when each level starts <paramref name="slack"/> times farther away.</summary>
        public int LevelAt(float distance, float slack = 1f)
        {
            var level = 0;
            while (level < DetailDistances.Length && distance >= DetailDistances[level] * slack) level++;
            return level;
        }

        public float PoseInterval(int level) => 1f / Mathf.Max(0.5f, PosesPerSecond[Mathf.Min(level, PosesPerSecond.Length - 1)]);

        private void OnValidate()
        {
            if (DetailDistances == null || DetailDistances.Length != 3) DetailDistances = new[] { 12f, 25f, 45f };
            if (PosesPerSecond == null || PosesPerSecond.Length != 4) PosesPerSecond = new[] { 15f, 15f, 10f, 7f };
            Array.Sort(DetailDistances);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => _active = _ofLevel = null;
    }
}
