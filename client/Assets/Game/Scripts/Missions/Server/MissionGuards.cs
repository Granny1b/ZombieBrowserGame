using System;
using System.Collections.Generic;
using Game.Net;
using UnityEngine;

namespace Game.Missions.Server
{
    /// <summary>
    /// Which calls for guards a character has had (ADR 039). Every call has a number, and one call serves a character for one
    /// run of the mission only: else a friend who called them once and never finishes would keep them away for good.
    /// </summary>
    internal sealed class GuardCalls
    {
        private struct Calls
        {
            /// <summary>The one that serves the present run, 0 = none.</summary>
            public uint Now;

            /// <summary>The newest one that an earlier run used up.</summary>
            public uint Used;

            /// <summary>The newest one of its party from before it began the mission. It counts as long as the two are together.</summary>
            public uint Offered;
            public Guid OfferedBy;
        }

        private readonly Dictionary<(int Mission, int Step), Calls> _calls = new Dictionary<(int, int), Calls>();

        public bool IsEmpty => _calls.Count == 0;

        public uint Now(int mission, int step) => _calls.TryGetValue((mission, step), out var calls) ? calls.Now : 0u;

        public uint Offered(int mission, int step, out Guid by)
        {
            _calls.TryGetValue((mission, step), out var calls);
            by = calls.OfferedBy;
            return calls.Offered;
        }

        /// <summary>False when the present run has one already, or an earlier run used this one.</summary>
        public bool Take(int mission, int step, uint call)
        {
            _calls.TryGetValue((mission, step), out var calls);
            if (calls.Now != 0u || call <= calls.Used)
            {
                return false;
            }

            calls.Now = call;
            _calls[(mission, step)] = calls;
            return true;
        }

        public void Offer(int mission, int step, uint call, Guid by)
        {
            _calls.TryGetValue((mission, step), out var calls);
            if (calls.Now == 0u && call > calls.Used && call >= calls.Offered)
            {
                (calls.Offered, calls.OfferedBy) = (call, by);
                _calls[(mission, step)] = calls;
            }
        }

        public void EndRun(int mission, int steps)
        {
            for (var step = 0; step < steps; step++)
            {
                if (_calls.TryGetValue((mission, step), out var calls))
                {
                    _calls[(mission, step)] = new Calls { Used = Math.Max(calls.Used, Math.Max(calls.Now, calls.Offered)) };
                }
            }
        }
    }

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
