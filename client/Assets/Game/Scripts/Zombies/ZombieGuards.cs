using System;
using Game.Net;
using UnityEngine;

namespace Game.Zombies
{
    /// <summary>
    /// Finds the place where a mission's guard appears (ADR 038): in a ring around the station, where nobody sees it, and with a
    /// way to the station that it can walk. Each look costs a few rays per player and perhaps a search for a way, so a tick has
    /// few of them for all who ask; whoever gets nothing asks again later.
    /// </summary>
    public sealed class ZombieGuards
    {
        /// <summary>Not nearer than this to any player, metres, whatever the mission asks for.</summary>
        public const float FromPlayersM = 20f;

        /// <summary>How many more may live than the server is set to: guards come on top of a full crowd.</summary>
        public const int MaxExtra = 32;

        /// <summary>Places looked at in one tick, for all who ask.</summary>
        public const int LooksPerTick = 24;

        /// <summary>Searches for a way in one tick: the one part that can cost much, when there is none.</summary>
        public const int WaysPerTick = 4;

        private uint _tick;
        private int _looks = LooksPerTick;
        private int _ways = WaysPerTick;

        /// <summary>Guards that appeared, and times that somebody asked and there was no place.</summary>
        public int Spawned { get; set; }
        public int NoPlace { get; private set; }

        /// <param name="random">0 (inclusive) to 1 (exclusive).</param>
        /// <param name="noticed">Whether a player is too near to a place, or would see a zombie appear there.</param>
        /// <param name="home">Where the way ends: at the station, or as near as one can walk.</param>
        public bool TryFind(IZombieServer server, uint tick, Vector3 place, float nearest, float farthest, Func<float> random,
            Predicate<Vector3> noticed, out Vector3 feet, out Vector3 home)
        {
            if (tick != _tick) (_tick, _looks, _ways) = (tick, LooksPerTick, WaysPerTick);
            nearest = Mathf.Max(0f, nearest);
            var map = MapInfo.Active;
            var longest = Mathf.Max(3f * farthest, 60f);
            for (; farthest >= nearest && _looks > 0 && _ways > 0; _looks--)
            {
                // As many per square metre near the station as far from it.
                var metres = Mathf.Sqrt(Mathf.Lerp(nearest * nearest, farthest * farthest, random()));
                var angle = random() * 2f * Mathf.PI;
                var wanted = place + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * metres;
                if (!server.TryStandNear(wanted, out feet))
                {
                    continue;
                }

                var way = feet - place;
                var flat = way.x * way.x + way.z * way.z;
                if (flat < nearest * nearest || flat > farthest * farthest || map != null && (map.IsSafeAt(feet) || feet.y < map.DrownHeight + 0.5f) ||
                    noticed(feet))
                {
                    continue;
                }

                _ways--;
                if (server.TryWay(feet, place, longest, out home))
                {
                    _looks--;
                    return true;
                }
            }

            NoPlace++;
            feet = home = default;
            return false;
        }
    }
}
