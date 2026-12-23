using System.Collections.Generic;
using UnityEngine;

namespace Game.Net
{
    /// <summary>
    /// Server: where one player's scope looks, and which players it brought (ADR 038). The direction is the server's own and turns
    /// slowly: a changed client can send any direction in any tick, and would otherwise look around in a full circle while its
    /// picture stands still. The sight opens after <see cref="OpenTicks"/> ticks of aiming in which the player's look stayed within
    /// <see cref="SlackDegrees"/> of that direction, and closes when the look runs away from it. In the last two
    /// directions in which it was open it opens at once, for as long as players are held: who looks away for a moment and back loses
    /// nobody. Pure; allocates nothing per tick.
    /// </summary>
    public sealed class ScopeView
    {
        public const int OpenTicks = 10;

        /// <summary>While aiming. A sprinting player 80 m away crosses at 5 degrees per second.</summary>
        public const float TurnPerSecond = 60f;

        /// <summary>
        /// While not aiming, so that somebody who turned round and then aims does not wait. Lowering the scope to turn faster gains
        /// nothing: with the opening time it covers less than turning while aiming.
        /// </summary>
        public const float FreeTurnPerSecond = 180f;

        /// <summary>What <see cref="ScopeSight.HalfAngleDegrees"/> has to spare around the picture of a scope of 4.</summary>
        public const float SlackDegrees = 4f;

        /// <summary>How many players are still sent only because of <see cref="ScopeSight.HoldTicks"/>.</summary>
        public const int MaxHeldPlayers = 4;

        private struct Seen
        {
            public int Id;
            public uint Until;
            public bool IsHeld; // not seen when last asked
        }

        /// <summary>One in which it was open, and how many ticks ago that ended.</summary>
        private struct Direction
        {
            public float Yaw;
            public uint Ago;

            public bool IsThere(float yaw) => Ago < ScopeSight.HoldTicks && Mathf.Abs(Mathf.DeltaAngle(Yaw, yaw)) <= SlackDegrees;
        }

        private readonly List<Seen> _seen = new List<Seen>(32);
        private float _yaw;
        private int _steady;
        private Direction _last = new Direction { Ago = uint.MaxValue };
        private Direction _before = new Direction { Ago = uint.MaxValue };
        private bool _started;

        /// <summary>What it sees now.</summary>
        public ScopeSight Sight { get; private set; }

        /// <summary>Once per server tick, also for a player that does not aim. <paramref name="zoom"/>: 0 without a sight.</summary>
        public void Step(bool alive, bool aiming, float zoom, Vector3 feet, float yaw)
        {
            var looks = alive && aiming && zoom >= ScopeSight.MinZoom;
            var turn = (looks ? TurnPerSecond : FreeTurnPerSecond) / NetworkTimings.ServerTickRate;
            _yaw = _started ? Mathf.Repeat(Mathf.MoveTowardsAngle(_yaw, yaw, turn), 360f) : yaw;
            _started = true;
            if (looks && _steady < OpenTicks && (_last.IsThere(yaw) || _before.IsThere(yaw)))
            {
                _yaw = _last.IsThere(yaw) ? _last.Yaw : _before.Yaw;
                _steady = OpenTicks;
            }

            _steady = looks && Mathf.Abs(Mathf.DeltaAngle(_yaw, yaw)) <= SlackDegrees ? Mathf.Min(_steady + 1, OpenTicks) : 0;
            var wasOpen = Sight.IsOpen;
            Sight = _steady == OpenTicks ? ScopeSight.Of(alive, aiming, zoom, feet, _yaw) : default;
            if (_last.Ago < uint.MaxValue) _last.Ago++;
            if (_before.Ago < uint.MaxValue) _before.Ago++;
            if (Sight.IsOpen)
            {
                if (!wasOpen && !_last.IsThere(_yaw)) _before = _last;
                _last = new Direction { Yaw = _yaw };
            }
        }

        /// <summary>Whether this player gets the one with <paramref name="id"/> through the scope: seen now, or a moment ago and one of the few that are held.</summary>
        public bool KeepsPlayer(int id, Vector3 place, uint tick)
        {
            var at = -1;
            var held = 0;
            for (var i = _seen.Count - 1; i >= 0; i--)
            {
                if (_seen[i].Id == id) at = i;
                else if (_seen[i].IsHeld && tick < _seen[i].Until) held++;
            }

            var seen = at >= 0 ? _seen[at] : new Seen { Id = id };
            var keeps = Sight.Keeps(place, tick, ref seen.Until);
            var wasHeld = seen.IsHeld;
            seen.IsHeld = keeps && !Sight.Sees(place);
            if (!keeps || seen.IsHeld && !wasHeld && held >= MaxHeldPlayers)
            {
                if (at >= 0) _seen.RemoveAt(at);
                return false;
            }

            if (at >= 0) _seen[at] = seen;
            else _seen.Add(seen);
            return true;
        }

        /// <summary>That player is gone; its number can be somebody else's soon.</summary>
        public void Forget(int id)
        {
            for (var i = _seen.Count - 1; i >= 0; i--)
            {
                if (_seen[i].Id == id) _seen.RemoveAt(i);
            }
        }
    }
}
