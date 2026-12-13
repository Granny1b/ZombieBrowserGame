using System;
using UnityEngine;

namespace Game.Net.Server
{
    /// <summary>
    /// Server-side lag compensation (ADR 001 section 9.1 point 5): a ring buffer of every player's hitbox pose for
    /// the last <see cref="Capacity"/> ticks (16 at 30 Hz = 533 ms, twice the 250 ms rewind limit).
    /// Use it as rewind, raycast, restore:
    /// <code>
    /// using (var scope = history.Rewind(clientViewTick)) { history.Raycast(origin, dir, range, shooterId, out var hit); }
    /// </code>
    /// The hitboxes are the <see cref="HitboxLayout"/> capsules placed at the recorded poses (pure maths, no physics
    /// colliders to move), so "rewind" selects the frame of that tick and "restore" goes back to the newest frame.
    /// </summary>
    public sealed class HitboxHistory
    {
        public const int DefaultCapacity = 16;

        private sealed class Frame
        {
            public uint Tick;
            public int Count;
            public HitboxPose[] Poses = new HitboxPose[8];
        }

        private readonly Frame[] _frames;
        private int _newest = -1; // index of the newest frame
        private int _frameCount;
        private int _active = -1; // frame used by Raycast; -1 = newest

        public HitboxHistory(int capacity = DefaultCapacity)
        {
            if (capacity < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity));
            }

            _frames = new Frame[capacity];
            for (var i = 0; i < capacity; i++)
            {
                _frames[i] = new Frame();
            }
        }

        public int Capacity => _frames.Length;
        public int FrameCount => _frameCount;
        public bool IsRewound => _active >= 0;

        public NetTick NewestTick => _frameCount > 0 ? new NetTick(_frames[_newest].Tick) : default;
        public NetTick OldestTick => _frameCount > 0 ? new NetTick(_frames[OldestIndex].Tick) : default;

        /// <summary>The tick <see cref="Raycast"/> currently tests against.</summary>
        public NetTick ActiveTick => _frameCount > 0 ? new NetTick(_frames[ActiveIndex].Tick) : default;

        private int OldestIndex => (_newest - _frameCount + 1 + _frames.Length) % _frames.Length;
        private int ActiveIndex => _active >= 0 ? _active : _newest;

        /// <summary>How often <see cref="Record"/> saw the tick go backwards and started over (a server restart).</summary>
        public int Restarts { get; private set; }

        /// <summary>
        /// Stores a pose for <paramref name="tick"/>. The first pose of a newer tick starts a new frame and, when the
        /// buffer is full, overwrites the oldest one. A tick older than the newest frame means the tick clock started
        /// again (the server was restarted in the same process): the old frames are dropped and recording starts
        /// over. It never throws, because it runs inside the netcode library's tick loop.
        /// </summary>
        public void Record(NetTick tick, int entityId, Vector3 feet, float yaw)
        {
            if (_frameCount > 0 && tick.Value < _frames[_newest].Tick)
            {
                Clear();
                Restarts++;
            }

            if (_frameCount == 0 || tick.Value > _frames[_newest].Tick)
            {
                _newest = (_newest + 1) % _frames.Length;
                _frameCount = Math.Min(_frameCount + 1, _frames.Length);
                _frames[_newest].Tick = tick.Value;
                _frames[_newest].Count = 0;
            }

            var frame = _frames[_newest];
            for (var i = 0; i < frame.Count; i++)
            {
                if (frame.Poses[i].EntityId == entityId)
                {
                    frame.Poses[i] = new HitboxPose { EntityId = entityId, Feet = feet, Yaw = yaw };
                    return;
                }
            }

            if (frame.Count == frame.Poses.Length)
            {
                Array.Resize(ref frame.Poses, frame.Poses.Length * 2);
            }

            frame.Poses[frame.Count++] = new HitboxPose { EntityId = entityId, Feet = feet, Yaw = yaw };
        }

        /// <summary>
        /// Makes <see cref="Raycast"/> use the poses of <paramref name="tick"/>, clamped to the recorded range
        /// (<see cref="RewindScope.Exact"/> tells whether it was). Dispose the scope to restore the newest poses.
        /// </summary>
        public RewindScope Rewind(NetTick tick)
        {
            if (_frameCount == 0)
            {
                return new RewindScope(this, default, false);
            }

            // Walk back from the newest frame to the newest one at or before the tick.
            var index = _newest;
            for (var i = 0; i < _frameCount; i++)
            {
                var candidate = (_newest - i + _frames.Length) % _frames.Length;
                index = candidate;
                if (_frames[candidate].Tick <= tick.Value)
                {
                    break;
                }
            }

            _active = index;
            return new RewindScope(this, new NetTick(_frames[index].Tick), _frames[index].Tick == tick.Value);
        }

        /// <summary>Back to the newest poses (what <see cref="RewindScope.Dispose"/> calls).</summary>
        public void Restore() => _active = -1;

        /// <summary>Forgets every recorded frame (server start/stop). The pose arrays are kept for reuse.</summary>
        public void Clear()
        {
            _newest = -1;
            _frameCount = 0;
            _active = -1;
        }

        public bool TryGetPose(NetTick tick, int entityId, out HitboxPose pose)
        {
            for (var i = 0; i < _frameCount; i++)
            {
                var frame = _frames[(_newest - i + _frames.Length) % _frames.Length];
                if (frame.Tick != tick.Value)
                {
                    continue;
                }

                for (var p = 0; p < frame.Count; p++)
                {
                    if (frame.Poses[p].EntityId == entityId)
                    {
                        pose = frame.Poses[p];
                        return true;
                    }
                }

                break;
            }

            pose = default;
            return false;
        }

        /// <summary>
        /// The recorded tick at which <paramref name="entityId"/> stood closest to <paramref name="feet"/>. Diagnostic for
        /// tick alignment: compares where a client drew a target with where the server had it.
        /// </summary>
        public bool TryFindClosestTick(int entityId, Vector3 feet, out NetTick tick, out float distance)
        {
            tick = default;
            distance = float.PositiveInfinity;
            for (var i = 0; i < _frameCount; i++)
            {
                var frame = _frames[(_newest - i + _frames.Length) % _frames.Length];
                for (var p = 0; p < frame.Count; p++)
                {
                    if (frame.Poses[p].EntityId != entityId)
                    {
                        continue;
                    }

                    var d = Vector3.Distance(frame.Poses[p].Feet, feet);
                    if (d < distance)
                    {
                        distance = d;
                        tick = new NetTick(frame.Tick);
                    }

                    break;
                }
            }

            return !float.IsPositiveInfinity(distance);
        }

        /// <summary>Nearest hitbox along the ray in the active (rewound or newest) frame, ignoring the shooter.</summary>
        /// <param name="direction">Normalised.</param>
        public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, int ignoreEntityId, out HitboxHit hit)
        {
            hit = HitboxHit.Miss;
            if (_frameCount == 0)
            {
                return false;
            }

            var frame = _frames[ActiveIndex];
            var nearest = maxDistance;
            for (var i = 0; i < frame.Count; i++)
            {
                var pose = frame.Poses[i];
                if (pose.EntityId == ignoreEntityId)
                {
                    continue;
                }

                if (HitboxLayout.Raycast(pose.Feet, origin, direction, nearest, out var region, out var distance))
                {
                    nearest = distance;
                    hit = new HitboxHit { EntityId = pose.EntityId, Region = region, Distance = distance };
                }
            }

            return hit.IsHit;
        }
    }

    /// <summary>Restores the newest hitbox poses when disposed (see <see cref="HitboxHistory.Rewind"/>).</summary>
    public readonly struct RewindScope : IDisposable
    {
        private readonly HitboxHistory _history;

        /// <summary>The tick whose poses are active.</summary>
        public readonly NetTick Tick;

        /// <summary>False when the requested tick was not recorded and a neighbour was used.</summary>
        public readonly bool Exact;

        public RewindScope(HitboxHistory history, NetTick tick, bool exact)
        {
            _history = history;
            Tick = tick;
            Exact = exact;
        }

        public void Dispose() => _history?.Restore();
    }
}
