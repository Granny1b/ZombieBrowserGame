using System;
using System.Collections.Generic;
using Game.Net;
using UnityEngine;

namespace Game.Missions.Server
{
    /// <summary>
    /// The zombies that come for a step (ADR 039). Who calls them, and how often, <see cref="MissionServer"/> says; here is
    /// where they stand. A step has one post, whoever does the mission: never more than its number live there, so several
    /// players, or the same one with several characters, cannot fill the place. No step ever waits for a guard.
    /// </summary>
    internal sealed class MissionGuards
    {
        /// <summary>So close to the place, seen from above, a player has arrived.</summary>
        public const float ArrivalM = 30f;

        /// <summary>They come from between these distances.</summary>
        public const float NearestM = 20f, FarthestM = 60f;

        /// <summary>No spot now: ask again after a second, and give up after half a minute or when the step is over.</summary>
        public const int RetryTicks = NetworkTimings.ServerTickRate, GiveUpTicks = 30 * NetworkTimings.ServerTickRate;

        private sealed class Post
        {
            public readonly List<CrowdHandle> Guards = new List<CrowdHandle>();
            public Func<bool> IsWanted;
            public string ZombieId;
            public Vector3 Place;
            public int Missing;
            public uint NextTry, Until;
        }

        private readonly Dictionary<(int Mission, int Step), Post> _posts = new Dictionary<(int, int), Post>();
        private readonly List<Post> _waiting = new List<Post>();
        private IMissionWorld _world;

        public void Begin(IMissionWorld world)
        {
            _world = world;
            _posts.Clear();
            _waiting.Clear();
        }

        /// <param name="isWanted">False once the step that called them is over: who has not come by then stays away.</param>
        /// <returns>How many are to come: fewer than asked for when some still live there.</returns>
        public int Call(int mission, int step, MissionGuard guard, Vector3 place, uint tick, Func<bool> isWanted)
        {
            if (!_posts.TryGetValue((mission, step), out var post))
            {
                _posts.Add((mission, step), post = new Post());
            }

            post.Guards.RemoveAll(g => !_world.Lives(g));
            (post.ZombieId, post.Place, post.IsWanted) = (guard.ZombieId, place, isWanted);
            post.Missing = guard.Number - post.Guards.Count;
            (post.NextTry, post.Until) = (tick, tick + GiveUpTicks);
            if (post.Missing > 0 && !_waiting.Contains(post))
            {
                _waiting.Add(post);
            }

            return Math.Max(0, post.Missing);
        }

        /// <summary>At most one is placed or looked for in a tick: finding a spot costs something.</summary>
        public void Tick(uint tick)
        {
            for (var i = 0; i < _waiting.Count; i++)
            {
                var post = _waiting[i];
                if (post.Missing <= 0 || (int)(tick - post.Until) >= 0 || !post.IsWanted())
                {
                    _waiting.RemoveAt(i--);
                    continue;
                }

                if ((int)(tick - post.NextTry) < 0)
                {
                    continue;
                }

                if (_world.TryPlaceGuard(post.ZombieId, post.Place, NearestM, FarthestM, out var guard))
                {
                    post.Guards.Add(guard);
                    post.Missing--;
                }
                else
                {
                    post.NextTry = tick + RetryTicks;
                }

                return;
            }
        }
    }
}
