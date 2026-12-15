using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Net.Server
{
    /// <summary>
    /// Server-side lag compensation (ADR 001 section 9.1 point 5): a ring buffer of every player's hitbox pose for
    /// the last <see cref="Capacity"/> ticks (48 at 30 Hz = 1.6 s; <see cref="HitValidationService.MaxRewindTicks"/>
    /// explains what has to fit: the rewind window plus the time a shot may wait for its input tick). Use it as rewind, raycast, restore:
    /// <code>
    /// using (var scope = history.Rewind(clientViewTime)) { history.Raycast(origin, dir, range, shooterId, out var hit); }
    /// </code>
    /// The hitboxes are the <see cref="HitboxLayout"/> capsules placed at the recorded poses (pure maths, no physics
    /// colliders to move). "Rewind" to a whole tick selects that tick's frame; to a fraction between two ticks it
    /// blends the two frames with <see cref="PoseInterpolation"/>, the same interpolation the client draws remote
    /// players with (feet, yaw, pitch, and the discrete rule for the posture), so the server tests exactly the poses the
    /// client saw. "Restore" goes back to the newest frame.
    /// </summary>
    public sealed class HitboxHistory
    {
        /// <summary>
        /// <see cref="HitValidationService.MaxRewindTicks"/> (14) + <see cref="ShotRules.MaxBufferTimeoutTicks"/> (30) +
        /// the interpolation partner and the tick being simulated, rounded up (the view's age counts from the tick the
        /// shot arrived in, but it is rewound when its input has run, up to the timeout later).
        /// </summary>
        public const int DefaultCapacity = 48;

        private sealed class Frame
        {
            public uint Tick;
            public int Count;
            public HitboxPose[] Poses = new HitboxPose[8];
        }

        private const int Newest = -1;
        private const int Blended = -2;

        private readonly Frame[] _frames;
        private readonly Frame _blend = new Frame(); // interpolated poses of a fractional rewind
        private int _newest = -1; // index of the newest frame
        private int _frameCount;
        private int _active = Newest; // frame used by Raycast: an index, Newest or Blended
        private ViewTime _activeView; // the view time of the active poses (for the target filter)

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
        public bool IsRewound => _active != Newest;

        public NetTick NewestTick => _frameCount > 0 ? new NetTick(_frames[_newest].Tick) : default;
        public NetTick OldestTick => _frameCount > 0 ? new NetTick(_frames[OldestIndex].Tick) : default;

        /// <summary>The tick <see cref="Raycast"/> currently tests against (the earlier one of a blend).</summary>
        public NetTick ActiveTick => _frameCount > 0 ? new NetTick(ActiveFrame.Tick) : default;

        /// <summary>The view time of the poses <see cref="Raycast"/> currently tests against.</summary>
        public ViewTime ActiveView => _active == Newest ? new ViewTime(NewestTick.Value, 0f) : _activeView;

        private int OldestIndex => (_newest - _frameCount + 1 + _frames.Length) % _frames.Length;

        private Frame ActiveFrame => _active == Blended ? _blend : _frames[_active >= 0 ? _active : _newest];

        /// <summary>How often <see cref="Record"/> saw the tick go backwards and started over (a server restart).</summary>
        public int Restarts { get; private set; }

        /// <summary>
        /// Stores a pose for <paramref name="tick"/>. The first pose of a newer tick starts a new frame and, when the
        /// buffer is full, overwrites the oldest one. A tick older than the newest frame means the tick clock started
        /// again (the server was restarted in the same process): the old frames are dropped and recording starts
        /// over. It never throws, because it runs inside the netcode library's tick loop.
        /// </summary>
        public void Record(NetTick tick, int entityId, Vector3 feet, float yaw) =>
            Record(tick, new HitboxPose { EntityId = entityId, Feet = feet, Yaw = yaw });

        /// <summary>
        /// Stores <paramref name="pose"/> for <paramref name="tick"/> (see <see cref="Record(NetTick,int,Vector3,float)"/>,
        /// which records a standing pose with pitch 0).
        /// </summary>
        public void Record(NetTick tick, in HitboxPose pose)
        {
            var entityId = pose.EntityId;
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

            // Crowd members are recorded exactly once per tick by one loop (ADR 006), so they skip the search for an
            // earlier pose of the same tick, which would cost the square of the crowd.
            if (!CrowdIds.IsCrowd(entityId))
            {
                for (var i = 0; i < frame.Count; i++)
                {
                    if (frame.Poses[i].EntityId == entityId)
                    {
                        frame.Poses[i] = pose;
                        return;
                    }
                }
            }

            if (frame.Count == frame.Poses.Length)
            {
                Array.Resize(ref frame.Poses, frame.Poses.Length * 2);
            }

            frame.Poses[frame.Count++] = pose;
        }

        /// <summary>
        /// Makes <see cref="Raycast"/> use the poses of a whole <paramref name="tick"/>, clamped to the recorded range
        /// (<see cref="RewindScope.Exact"/> tells whether it was). Dispose the scope to restore the newest poses.
        /// </summary>
        public RewindScope Rewind(NetTick tick) => Rewind(new ViewTime(tick.Value, 0f));

        /// <summary>
        /// Makes <see cref="Raycast"/> use the poses at <paramref name="view"/>: the frame of <c>view.Tick</c>, blended
        /// towards the next tick's frame by <c>view.Alpha</c>. Outside the recorded range it clamps to the oldest or
        /// newest frame (<see cref="RewindScope.Exact"/> is then false). Dispose the scope to restore the newest poses.
        /// A player recorded in only one of the two frames (spawned or despawned in between) keeps that pose.
        /// </summary>
        public RewindScope Rewind(ViewTime view)
        {
            if (_frameCount == 0)
            {
                return new RewindScope(this, default, false);
            }

            // Walk back from the newest frame to the newest one at or before the view tick.
            var index = _newest;
            var stepsBack = 0;
            for (; stepsBack < _frameCount; stepsBack++)
            {
                index = (_newest - stepsBack + _frames.Length) % _frames.Length;
                if (_frames[index].Tick <= view.Tick)
                {
                    break;
                }
            }

            var from = _frames[index];
            if (stepsBack == _frameCount)
            {
                // Older than the oldest frame: clamp to it.
                return Activate(index, new ViewTime(from.Tick, 0f), false);
            }

            var onTick = from.Tick == view.Tick;
            if (view.Alpha <= 0f || index == _newest)
            {
                // A whole tick, or newer than the newest frame (clamped).
                return Activate(index, new ViewTime(from.Tick, 0f), onTick && view.Alpha <= 0f);
            }

            var to = _frames[(index + 1) % _frames.Length];
            float alpha;
            bool exact;
            if (onTick && to.Tick == view.Tick + 1u)
            {
                alpha = view.Alpha; // the normal case: the client's alpha, bit for bit
                exact = true;
            }
            else
            {
                // A tick is missing from the history (the server skipped it): bridge the gap like the client does.
                alpha = (float)((view.Value - from.Tick) / (to.Tick - (double)from.Tick));
                exact = false;
            }

            Blend(from, to, alpha);
            return Activate(Blended, onTick ? view : ViewTime.FromTicks(from.Tick + (double)alpha), exact);
        }

        private RewindScope Activate(int active, ViewTime view, bool exact)
        {
            _active = active;
            _activeView = view;
            return new RewindScope(this, view, exact);
        }

        private void Blend(Frame from, Frame to, float alpha)
        {
            _blend.Tick = from.Tick;
            _blend.Count = 0;
            if (_blend.Poses.Length < from.Count)
            {
                Array.Resize(ref _blend.Poses, Math.Max(from.Count, _blend.Poses.Length * 2));
            }

            for (var i = 0; i < from.Count; i++)
            {
                var pose = from.Poses[i];
                if (TryFindPose(to, pose.EntityId, i, out var next))
                {
                    pose.Feet = PoseInterpolation.Feet(pose.Feet, next.Feet, alpha);
                    pose.Yaw = PoseInterpolation.Yaw(pose.Yaw, next.Yaw, alpha);
                    pose.Pitch = PoseInterpolation.Pitch(pose.Pitch, next.Pitch, alpha);
                    pose.Posture = PoseInterpolation.Discrete(pose.Posture, next.Posture, alpha);
                    pose.Body = PoseInterpolation.Discrete(pose.Body, next.Body, alpha);
                    pose.Missing = PoseInterpolation.Discrete(pose.Missing, next.Missing, alpha);
                }

                _blend.Poses[_blend.Count++] = pose;
            }
        }

        /// <summary>Players are recorded in the same order every tick, so <paramref name="hint"/> is usually right.</summary>
        private static bool TryFindPose(Frame frame, int entityId, int hint, out HitboxPose pose)
        {
            if (hint < frame.Count && frame.Poses[hint].EntityId == entityId)
            {
                pose = frame.Poses[hint];
                return true;
            }

            for (var p = 0; p < frame.Count; p++)
            {
                if (frame.Poses[p].EntityId == entityId)
                {
                    pose = frame.Poses[p];
                    return true;
                }
            }

            pose = default;
            return false;
        }

        /// <summary>Back to the newest poses (what <see cref="RewindScope.Dispose"/> calls).</summary>
        public void Restore() => _active = Newest;

        /// <summary>Forgets every recorded frame (server start/stop). The pose arrays are kept for reuse.</summary>
        public void Clear()
        {
            _newest = -1;
            _frameCount = 0;
            _active = Newest;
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

        /// <summary>The pose <see cref="Raycast"/> currently uses for <paramref name="entityId"/> (rewound or newest).</summary>
        public bool TryGetActivePose(int entityId, out HitboxPose pose)
        {
            if (_frameCount == 0)
            {
                pose = default;
                return false;
            }

            return TryFindPose(ActiveFrame, entityId, 0, out pose);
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
        /// <param name="targets">
        /// Only these players can be hit (those the shooter's client was sent at <see cref="ActiveView"/>); null = all.
        /// </param>
        /// <param name="inflate">
        /// Added to every capsule's radius: where the ray first comes within this of a hitbox (the near-miss distance of
        /// <see cref="HitValidationService"/>'s direction check); 0 = the hitboxes themselves.
        /// </param>
        public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, int ignoreEntityId, out HitboxHit hit,
            IHitTargetFilter targets = null, float inflate = 0f)
        {
            hit = HitboxHit.Miss;
            if (_frameCount == 0)
            {
                return false;
            }

            var frame = ActiveFrame;
            var view = ActiveView;
            var nearest = maxDistance;
            for (var i = 0; i < frame.Count; i++)
            {
                var pose = frame.Poses[i];
                if (pose.EntityId == ignoreEntityId || (targets != null && !targets.CanHit(pose.EntityId, view)))
                {
                    continue;
                }

                if (HitboxLayout.Raycast(pose, origin, direction, nearest, out HitboxHit candidate, inflate))
                {
                    nearest = candidate.Distance;
                    hit = candidate;
                }
            }

            return hit.IsHit;
        }

        /// <summary>
        /// A melee sweep in the active frame (ADR 005 W7): the nearest player whose capsules, inflated by
        /// <paramref name="radius"/>, the segment reaches (distance 0 for one in front of the look it starts inside),
        /// ignoring the shooter and players <paramref name="targets"/> does not allow (<see cref="HitboxLayout.Sweep"/>).
        /// With <paramref name="level"/>, a player whose reached axis point the level hides from <paramref name="origin"/>
        /// is skipped (an inflated capsule must not reach through a thin wall, review finding on round 2). Of several bodies
        /// the swing starts inside, the one it passes nearest is hit, whatever order they were recorded in (ADR 006 review).
        /// </summary>
        public bool Sweep(Vector3 origin, Vector3 direction, float length, float radius, int ignoreEntityId,
            out HitboxHit hit, IHitTargetFilter targets = null, ILevelRaycaster level = null)
        {
            hit = HitboxHit.Miss;
            if (_frameCount == 0)
            {
                return false;
            }

            var frame = ActiveFrame;
            var view = ActiveView;
            for (var i = 0; i < frame.Count; i++)
            {
                var pose = frame.Poses[i];
                if (pose.EntityId == ignoreEntityId || (targets != null && !targets.CanHit(pose.EntityId, view)))
                {
                    continue;
                }

                // Always the whole swing: the gap to a body is measured along it.
                if (HitboxLayout.Sweep(pose, origin, direction, length, radius, out HitboxHit candidate, out var point) &&
                    (!hit.IsHit || candidate.Distance < hit.Distance ||
                     (candidate.Distance <= hit.Distance && candidate.InsideGap < hit.InsideGap)) &&
                    !Occluded(level, origin, point))
                {
                    hit = candidate;
                }
            }

            return hit.IsHit;
        }

        /// <summary>Whether level geometry lies between <paramref name="origin"/> and <paramref name="point"/>.</summary>
        private static bool Occluded(ILevelRaycaster level, Vector3 origin, Vector3 point)
        {
            if (level == null)
            {
                return false;
            }

            var toPoint = point - origin;
            var distance = toPoint.magnitude;
            return distance > 1e-3f && level.Raycast(origin, toPoint / distance, distance, out var wall) && wall < distance;
        }

        /// <summary>
        /// The players <see cref="Raycast"/> would test at <paramref name="view"/> (rewound like it, then restored) that
        /// <paramref name="targets"/> lets the shooter hit, without <paramref name="ignoreEntityId"/>, appended to
        /// <paramref name="into"/>. A shot that has to wait for its input decides its targets when it arrives
        /// (<see cref="HitValidationService.SubmitFire"/>), so a despawn report or a despawn in between cannot turn an
        /// honest shot into a miss.
        /// </summary>
        public void CollectTargets(ViewTime view, int ignoreEntityId, IHitTargetFilter targets, List<int> into)
        {
            if (_frameCount == 0)
            {
                return;
            }

            using (Rewind(view))
            {
                var frame = ActiveFrame;
                var active = ActiveView;
                for (var i = 0; i < frame.Count; i++)
                {
                    var id = frame.Poses[i].EntityId;
                    if (id != ignoreEntityId && (targets == null || targets.CanHit(id, active)))
                    {
                        into.Add(id);
                    }
                }
            }
        }
    }

    /// <summary>Restores the newest hitbox poses when disposed (see <see cref="HitboxHistory.Rewind(ViewTime)"/>).</summary>
    public readonly struct RewindScope : IDisposable
    {
        private readonly HitboxHistory _history;

        /// <summary>The view time whose poses are active.</summary>
        public readonly ViewTime View;

        /// <summary>
        /// False when the requested time was outside the recorded range (clamped) or a recorded tick it needed was
        /// missing (bridged).
        /// </summary>
        public readonly bool Exact;

        public RewindScope(HitboxHistory history, ViewTime view, bool exact)
        {
            _history = history;
            View = view;
            Exact = exact;
        }

        /// <summary>The (earlier) tick whose poses are active.</summary>
        public NetTick Tick => new NetTick(View.Tick);

        public void Dispose() => _history?.Restore();
    }
}
