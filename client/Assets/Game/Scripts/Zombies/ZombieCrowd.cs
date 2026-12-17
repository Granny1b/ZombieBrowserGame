using System;
using System.Collections.Generic;
using Game.Net;
using UnityEngine;

namespace Game.Zombies
{
    /// <summary>One zombie as a client knows it: what it was told, and how it is drawn at the current view time.</summary>
    public sealed class ZombieGhost
    {
        private const int MaxKeys = 8;

        private readonly ZombieKey[] _keys = new ZombieKey[MaxKeys];
        private int _count;

        internal readonly List<ZombieEvent> Pending = new List<ZombieEvent>(4);
        internal uint EnterTick;

        public int Index { get; internal set; }
        public int Definition { get; internal set; }
        public uint Outfit { get; internal set; }

        /// <summary>Loss and death as drawn now (events of later ticks are still waiting).</summary>
        public LimbLoss Loss { get; internal set; }
        public bool Dead { get; internal set; }

        /// <summary>The helmet it spawned with is gone (always false for a type without one).</summary>
        public bool HelmetLost { get; internal set; }

        /// <summary>The view has reached the tick it entered at; before that it is not shown and cannot be hit.</summary>
        public bool Drawn { get; internal set; }

        /// <summary>It may be aimed at: drawn, and alive at both ticks the view blends.</summary>
        public bool Hittable { get; internal set; }

        public HitboxPose Pose { get; internal set; }
        public ZombieKeyFlags Flags { get; internal set; }

        /// <summary>Whatever draws it (set by the listener).</summary>
        public object View { get; set; }

        internal void Start(in ZombieEnter enter, uint tick)
        {
            Index = enter.Index;
            Definition = enter.Definition;
            Outfit = enter.Outfit;
            Loss = enter.Loss;
            Dead = enter.Dead;
            HelmetLost = enter.HelmetLost;
            EnterTick = tick;
            Drawn = Hittable = false;
            Pending.Clear();
            _count = 0;
            if (enter.To.Tick > tick)
            {
                _keys[_count++] = enter.From;
            }

            _keys[_count++] = enter.To;
        }

        internal void Move(in ZombieMove move, uint tick)
        {
            var last = _keys[_count - 1];
            if (last.Tick < tick)
            {
                last.Tick = tick; // it stood there until now
                Add(last);
            }

            Add(move.Apply(last, tick));
        }

        private void Add(in ZombieKey key)
        {
            if (_count == MaxKeys)
            {
                Array.Copy(_keys, 1, _keys, 0, MaxKeys - 1);
                _count--;
            }

            _keys[_count++] = key;
        }

        /// <summary>The same pose the server recorded for this tick.</summary>
        public HitboxPose PoseAt(uint tick, LimbLoss loss)
        {
            var i = 0;
            while (i < _count && _keys[i].Tick < tick)
            {
                i++;
            }

            var from = _keys[Math.Max(0, i - 1)];
            var to = _keys[Math.Min(_count - 1, i)];
            if (i == 0)
            {
                from = to; // before the first keyframe: hold it
            }

            return ZombieKey.Pose(Index, Definition, from, to, loss, tick);
        }

        internal ZombieKeyFlags FlagsAt(uint tick)
        {
            for (var i = 0; i < _count; i++)
            {
                if (_keys[i].Tick >= tick)
                {
                    return _keys[i].Flags;
                }
            }

            return _keys[_count - 1].Flags;
        }
    }

    /// <summary>Hears what becomes visible. Called in view order, never for anything the client did not see happen.</summary>
    public interface IZombieCrowdListener
    {
        /// <summary>It appears as it is: no effects for what happened before.</summary>
        void Entered(ZombieGhost ghost);

        void Left(ZombieGhost ghost);

        /// <summary>An event of the tick the view just reached; the ghost already has the new state.</summary>
        void Happened(ZombieGhost ghost, in ZombieEvent what);

        /// <summary>This client's own shot met it as drawn, before any word from the server: show a puff, nothing more.</summary>
        void OwnShot(ZombieGhost ghost, Vector3 point, Vector3 direction);
    }

    /// <summary>
    /// The client's crowd (ADR 006 Z6): applies the server's messages and works out, for the shared view time, where each
    /// zombie is drawn. Poses are blended exactly like the server's rewind blends them, so the limb under the crosshair is
    /// the limb the server tests.
    /// </summary>
    public sealed class ZombieCrowd : ICrowdView
    {
        /// <summary>Events older than this are history when the view jumps (a browser tab that was hidden).</summary>
        public const uint MaxCatchUpTicks = RemoteShotCursor.MaxCatchUpTicks;

        private readonly Dictionary<int, ZombieGhost> _byIndex = new Dictionary<int, ZombieGhost>();
        private readonly List<ZombieGhost> _ghosts = new List<ZombieGhost>(64);
        private readonly Stack<ZombieGhost> _pool = new Stack<ZombieGhost>();

        public IZombieCrowdListener Listener { get; set; }
        public IReadOnlyList<ZombieGhost> Ghosts => _ghosts;
        public ViewTime View { get; private set; }
        public bool AnyDrawn { get; private set; }

        public uint EarliestEnterTick
        {
            get
            {
                var earliest = uint.MaxValue;
                for (var i = 0; i < _ghosts.Count; i++)
                {
                    earliest = Math.Min(earliest, _ghosts[i].EnterTick);
                }

                return earliest;
            }
        }

        /// <summary>Entries about zombies this client does not have (always 0 on an ordered channel).</summary>
        public int Unknown { get; private set; }

        public bool TryGet(int index, out ZombieGhost ghost) => _byIndex.TryGetValue(index, out ghost);

        public void Clear()
        {
            for (var i = _ghosts.Count - 1; i >= 0; i--)
            {
                Remove(_ghosts[i]);
            }

            View = default;
            AnyDrawn = false;
            Unknown = 0;
        }

        public void Apply(ZombieMessage m)
        {
            foreach (var index in m.Leaves)
            {
                if (_byIndex.TryGetValue(index, out var ghost)) Remove(ghost);
                else Unknown++;
            }

            foreach (var enter in m.Enters)
            {
                if (_byIndex.TryGetValue(enter.Index, out var old))
                {
                    Remove(old);
                }

                var ghost = _pool.Count > 0 ? _pool.Pop() : new ZombieGhost();
                ghost.Start(enter, m.Tick);
                _byIndex[enter.Index] = ghost;
                _ghosts.Add(ghost);
            }

            foreach (var move in m.Moves)
            {
                if (_byIndex.TryGetValue(move.Index, out var ghost)) ghost.Move(move, m.Tick);
                else Unknown++;
            }

            foreach (var e in m.Events)
            {
                if (_byIndex.TryGetValue(e.Index, out var ghost)) ghost.Pending.Add(e);
                else Unknown++;
            }
        }

        /// <summary>Moves the picture to <paramref name="view"/>: shows new ones, plays events that are due, places everybody.</summary>
        public void Advance(ViewTime view)
        {
            View = view;
            AnyDrawn = false;
            // Discrete fields switch half-way, like PoseInterpolation.Discrete does on the server.
            var shown = PoseInterpolation.Discrete(view.Tick, view.Tick + 1u, view.Alpha);
            var latest = view.Alpha > 0f ? view.Tick + 1u : view.Tick;
            for (var i = 0; i < _ghosts.Count; i++)
            {
                var ghost = _ghosts[i];
                if (!ghost.Drawn)
                {
                    if (view.Tick < ghost.EnterTick)
                    {
                        continue;
                    }

                    ghost.Drawn = true;
                    Place(ghost, view, shown);
                    Listener?.Entered(ghost);
                }

                if (SkipOld(ghost, shown))
                {
                    Listener?.Left(ghost);
                    Place(ghost, view, shown);
                    Listener?.Entered(ghost); // as it is now, without effects
                }

                Play(ghost, shown);
                Place(ghost, view, shown);
                ghost.Hittable = !ghost.Dead && !DiesBy(ghost, latest);
                AnyDrawn = true;
            }
        }

        public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out HitboxHit hit, out HitboxPose pose)
        {
            hit = HitboxHit.Miss;
            pose = default;
            for (var i = 0; i < _ghosts.Count; i++)
            {
                var ghost = _ghosts[i];
                if (ghost.Drawn && ghost.Hittable &&
                    HitboxLayout.Raycast(ghost.Pose, origin, direction, maxDistance, out HitboxHit candidate) &&
                    candidate.Beats(hit))
                {
                    hit = candidate;
                    pose = ghost.Pose;
                }
            }

            return hit.IsHit;
        }

        public bool AnyWithin(Vector3 place, float metres)
        {
            for (var i = 0; i < _ghosts.Count; i++)
            {
                var ghost = _ghosts[i];
                if (ghost.Drawn && ghost.Hittable && (ghost.Pose.Feet - place).sqrMagnitude <= metres * metres)
                {
                    return true;
                }
            }

            return false;
        }

        public void OwnShot(int entityId, Vector3 point, Vector3 direction)
        {
            if (_byIndex.TryGetValue(CrowdIds.ToIndex(entityId), out var ghost) && ghost.Drawn)
            {
                Listener?.OwnShot(ghost, point, direction);
            }
        }

        public bool TryGetBotTarget(Vector3 eye, int choice, out Vector3 point)
        {
            point = default;
            ZombieGhost nearest = null;
            var best = float.PositiveInfinity;
            for (var i = 0; i < _ghosts.Count; i++)
            {
                var ghost = _ghosts[i];
                var distance = (ghost.Pose.Feet - eye).sqrMagnitude;
                if (ghost.Drawn && ghost.Hittable && distance < best)
                {
                    best = distance;
                    nearest = ghost;
                }
            }

            var shapes = nearest != null ? HitBodies.Get(nearest.Pose.Body) : null;
            if (shapes == null)
            {
                return false;
            }

            var first = (int)((uint)choice % ZombieAnatomy.Count);
            for (var i = 0; i < ZombieAnatomy.Count; i++)
            {
                if (shapes.TryGetCentre(nearest.Pose, (first + i) % ZombieAnatomy.Count, out point))
                {
                    return true;
                }
            }

            return false;
        }

        private void Play(ZombieGhost ghost, uint shown)
        {
            var pending = ghost.Pending;
            if (pending.Count == 0)
            {
                return;
            }

            var done = 0;
            while (done < pending.Count && pending[done].Tick <= shown)
            {
                var e = pending[done++];
                ApplyTo(ghost, e);
                Listener?.Happened(ghost, e);
            }

            pending.RemoveRange(0, done);
        }

        /// <summary>Takes over what old events changed, without playing them. True when the zombie looks different now.</summary>
        private static bool SkipOld(ZombieGhost ghost, uint shown)
        {
            var pending = ghost.Pending;
            var done = 0;
            var changed = false;
            while (done < pending.Count && pending[done].Tick + MaxCatchUpTicks < shown)
            {
                changed |= ApplyTo(ghost, pending[done++]);
            }

            if (done > 0)
            {
                pending.RemoveRange(0, done);
            }

            return changed;
        }

        private static bool ApplyTo(ZombieGhost ghost, in ZombieEvent e)
        {
            switch (e.Kind)
            {
                case ZombieEventKind.Sever:
                    ghost.Loss = ZombieAnatomy.Sever(ghost.Loss, e.Part);
                    return true;
                case ZombieEventKind.Death:
                    ghost.Dead = true;
                    return true;
                case ZombieEventKind.HelmetLost:
                    ghost.HelmetLost = true;
                    return true;
                default:
                    return false;
            }
        }

        private static bool DiesBy(ZombieGhost ghost, uint tick)
        {
            foreach (var e in ghost.Pending)
            {
                if (e.Kind == ZombieEventKind.Death && e.Tick <= tick)
                {
                    return true;
                }
            }

            return false;
        }

        private static void Place(ZombieGhost ghost, ViewTime view, uint shown)
        {
            var pose = ghost.PoseAt(view.Tick, ghost.Loss);
            if (view.Alpha > 0f)
            {
                var next = ghost.PoseAt(view.Tick + 1u, ghost.Loss);
                pose.Feet = PoseInterpolation.Feet(pose.Feet, next.Feet, view.Alpha);
                pose.Yaw = PoseInterpolation.Yaw(pose.Yaw, next.Yaw, view.Alpha);
                pose.Body = PoseInterpolation.Discrete(pose.Body, next.Body, view.Alpha);
            }

            ghost.Pose = pose;
            ghost.Flags = ghost.FlagsAt(shown);
        }

        private void Remove(ZombieGhost ghost)
        {
            if (ghost.Drawn)
            {
                Listener?.Left(ghost);
            }

            ghost.View = null;
            ghost.Pending.Clear();
            _byIndex.Remove(ghost.Index);
            _ghosts.Remove(ghost);
            _pool.Push(ghost);
        }
    }
}
