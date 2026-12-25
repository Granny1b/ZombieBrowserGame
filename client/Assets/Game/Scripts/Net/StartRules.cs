using System.Collections.Generic;
using UnityEngine;

namespace Game.Net
{
    /// <summary>What makes a player start fairly safe (ADR 047). Numbers for the owner to turn; only the server uses them.</summary>
    [CreateAssetMenu(menuName = "Game/Map/Start Rules", fileName = ResourcePath)]
    public sealed class StartRules : ScriptableObject
    {
        public const string ResourcePath = "StartRules";

        [Min(0f), Tooltip("No living zombie nearer than this, metres. A normal one sees 25 m.")]
        public float ZombiesM = 60f;

        [Min(0f), Tooltip("No other living player nearer than this, metres.")]
        public float PlayersM = 90f;

        [Min(0f), Tooltip("At least this far from the player who killed them, metres.")]
        public float KillerM = 250f;

        [Range(1, 6), Tooltip("Places of the map from this danger on (1 to 5) are kept away from. 6 = none.")]
        public int DangerTier = 3;

        [Min(0f), Tooltip("That far from the edge of such a place, metres.")]
        public float DangerM = 90f;

        private static StartRules _active;

        /// <summary>The saved rules, or the ones written here when there is no file.</summary>
        public static StartRules Active
        {
            get
            {
                if (_active == null) _active = Resources.Load<StartRules>(ResourcePath);
                if (_active == null) _active = CreateInstance<StartRules>();
                return _active;
            }
        }
    }

    /// <summary>
    /// Server: which of a map's player starts somebody begins or comes back at. Pure. Each start gets a number: 1 = everything the
    /// rules want kept away is far enough, 0.5 = the worst of it is half as far as wanted. One of the best is drawn, so on a quiet
    /// map it is any safe one, and on a crowded one still the least bad.
    /// </summary>
    public static class SafeStarts
    {
        /// <summary>Starts this much worse than the best one are as good: nobody can foresee which one it will be.</summary>
        private const float AsGood = 0.1f;

        /// <param name="zombieM">Metres to the nearest living zombie.</param>
        /// <param name="others">Where the other living players are.</param>
        /// <param name="killer">Null when nobody killed them.</param>
        public static float Rate(StartRules rules, Vector3 start, float zombieM, IReadOnlyList<Vector3> others, Vector3? killer,
            IReadOnlyList<MapZone> zones)
        {
            var safe = Mathf.Min(1f, Share(zombieM, rules.ZombiesM));
            for (var i = 0; i < others.Count; i++) safe = Mathf.Min(safe, Share(Flat(others[i], start), rules.PlayersM));
            if (killer is { } at) safe = Mathf.Min(safe, Share(Flat(at, start), rules.KillerM));
            for (var i = 0; i < zones.Count; i++)
            {
                if (zones[i].IsSafe || zones[i].Tier < rules.DangerTier) continue;
                safe = Mathf.Min(safe, Share(Flat(zones[i].Centre, start) - zones[i].Radius, rules.DangerM));
            }

            return safe;
        }

        /// <summary>The index of one of the best, -1 when there are none.</summary>
        /// <param name="random">0 (inclusive) to 1.</param>
        public static int Choose(IReadOnlyList<float> safety, float random)
        {
            var best = float.NegativeInfinity;
            for (var i = 0; i < safety.Count; i++) best = Mathf.Max(best, safety[i]);
            var good = 0;
            for (var i = 0; i < safety.Count; i++) good += safety[i] >= best - AsGood ? 1 : 0;
            var left = Mathf.Min((int)(random * good), good - 1);
            for (var i = 0; i < safety.Count; i++)
            {
                if (safety[i] >= best - AsGood && left-- == 0) return i;
            }

            return -1;
        }

        private static float Share(float metres, float wanted) => wanted <= 0f ? 1f : Mathf.Max(0f, metres) / wanted;

        private static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;
    }
}
