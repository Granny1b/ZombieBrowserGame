using System;
using Game.Player;
using Game.Weapons;
using UnityEngine;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Fits a recorded <see cref="BodyMotion"/> to our weapon: the actor's hands stood elsewhere on another shaft, so with
    /// ours the arms would be wrung or too short. Moves the weapon (and the elbows) as little as it takes to keep both arms of
    /// <see cref="ArmIk"/>, the same code as in the game, inside <see cref="AnimationLimits"/>, by smooth corrections at a few
    /// moments of the motion. Editor only, once per recording.
    /// </summary>
    internal sealed class MotionFitter
    {
        private const int Values = 8;

        private static readonly float[] Scale = { 0.05f, 0.05f, 0.05f, 14f, 14f, 14f, 45f, 45f }; // metres, degrees, elbow degrees

        private readonly BodyMotion.Frame[] _from;
        private readonly ArmIk _right, _left;
        private readonly Transform _top;
        private readonly Quaternion _axes; // the turned chest's axes in the bone's space
        private readonly Func<bool, Transform> _elbow, _hand;
        private readonly WeaponVisualDefinition.Entry _entry;
        private float[,] _knots;
        private readonly ArmIk.Joints[] _rest; // right, left: the arm starts from the same pose every time, as in the game
        private int _every = 12, _count; // a correction every so many frames, how many
        private float _swivelEase = 4f;
        private readonly Vector3[] _line, _out, _oldLine, _oldOut; // per frame and side: shoulder to wrist, and where the elbow points

        /// <summary>Degrees the worst joint is over its limit (negative: to spare), and metres the worst palm is off.</summary>
        public float WorstJoint { get; private set; }

        public float WorstPalm { get; private set; }

        public string WorstName { get; private set; }

        public MotionFitter(BodyMotion.Frame[] frames, Animator animator, ArmIk right, ArmIk left, Transform top, Quaternion topRest,
            WeaponVisualDefinition.Entry entry, ArmIk.Joints[] rest)
        {
            _rest = rest;
            _from = frames;
            _right = right;
            _left = left;
            _top = top;
            _axes = Quaternion.Inverse(topRest);
            _entry = entry;
            _elbow = l => animator.GetBoneTransform(l ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm);
            _hand = l => animator.GetBoneTransform(l ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
            _count = (frames.Length - 1) / _every + 1;
            _knots = new float[_count, Values];
            _line = new Vector3[frames.Length * 2];
            _out = new Vector3[frames.Length * 2];
            _oldLine = new Vector3[frames.Length * 2];
            _oldOut = new Vector3[frames.Length * 2];
        }

        public BodyMotion.Frame[] Fit()
        {
            var costs = new float[_from.Length];
            for (var i = 0; i < costs.Length; i++)
            {
                costs[i] = Cost(i, out _, out _, out _);
            }

            var trial = new float[costs.Length];
            // From coarse to fine, and the elbows' way last: all asked for at once it ends in a bad pose.
            foreach (var (every, ease) in new[] { (12, 4f), (6, 3f), (6, 1.5f), (3, 1.2f), (3, 0.6f), (2, 0.4f) })
            {
                Refine(every);
                for (var i = 0; i < costs.Length; i++)
                {
                    costs[i] = Cost(i, out _, out _, out _);
                }

                _swivelEase = ease;
                Pass(costs, trial);
            }

            WorstJoint = float.MinValue;
            WorstPalm = 0f;
            var result = new BodyMotion.Frame[_from.Length];
            for (var i = 0; i < result.Length; i++)
            {
                Cost(i, out var over, out var name, out var off);
                WorstPalm = Mathf.Max(WorstPalm, off);
                if (over > WorstJoint)
                {
                    WorstJoint = over;
                    WorstName = $"{name} in frame {i}";
                }

                result[i] = Moved(i);
            }

            return result;
        }

        /// <summary>The same corrections at more moments.</summary>
        private void Refine(int every)
        {
            var count = (_from.Length - 1) / every + 1;
            var knots = new float[count, Values];
            for (var k = 0; k < count; k++)
            {
                for (var v = 0; v < Values; v++)
                {
                    knots[k, v] = Offset(k * every, v) / Scale[v];
                }
            }

            (_knots, _count, _every) = (knots, count, every);
        }

        private void Pass(float[] costs, float[] trial)
        {
            for (var step = 0.6f; step > 0.015f; step *= 0.7f)
            {
                for (var sweep = 0; sweep < 4; sweep++)
                {
                    for (var k = 0; k < _count; k++)
                    {
                        for (var v = 0; v < Values; v++)
                        {
                            Try(k, v, step, costs, trial);
                        }
                    }
                }
            }
        }

        private void Try(int knot, int value, float step, float[] costs, float[] trial)
        {
            var first = Mathf.Max(0, (knot - 2) * _every);
            var last = Mathf.Min(costs.Length - 1, (knot + 2) * _every);
            var old = _knots[knot, value];
            var now = Rough(knot, value);
            for (var i = first; i <= last; i++)
            {
                now += costs[i] + Swivels(i);
            }

            Array.Copy(_line, _oldLine, _line.Length);
            Array.Copy(_out, _oldOut, _out.Length);

            foreach (var way in new[] { step, -step })
            {
                _knots[knot, value] = old + way;
                var sum = Rough(knot, value);
                for (var i = first; i <= last && sum < now; i++)
                {
                    sum += trial[i] = Cost(i, out _, out _, out _);
                    sum += Swivels(i);
                }

                if (sum < now)
                {
                    Array.Copy(trial, first, costs, first, last - first + 1);
                    return;
                }

                Array.Copy(_oldLine, _line, _line.Length);
                Array.Copy(_oldOut, _out, _out.Length);
            }

            _knots[knot, value] = old;
        }

        /// <summary>The elbows glide about the arm: a turn of many degrees from one frame to the next costs.</summary>
        private float Swivels(int i)
        {
            var sum = 0f;
            for (var side = 0; side < 2 && i > 0; side++)
            {
                int a = (i - 1) * 2 + side, b = i * 2 + side;
                var turned = Vector3.Angle(Quaternion.FromToRotation(_line[a], _line[b]) * _out[a], _out[b]);
                var fast = Mathf.Max(0f, turned - 8f) / _swivelEase;
                sum += fast * fast;
            }

            return sum;
        }

        /// <summary>Corrections that change quickly cost: the motion must stay the actor's.</summary>
        private float Rough(int knot, int value)
        {
            var sum = 0f;
            for (var k = Mathf.Max(1, knot - 1); k <= Mathf.Min(_count - 2, knot + 1); k++)
            {
                var bend = _knots[k - 1, value] - 2f * _knots[k, value] + _knots[k + 1, value];
                sum += bend * bend * 1.5f;
            }

            return sum;
        }

        private float Offset(int frame, int value)
        {
            var place = frame / (float)_every;
            var i = Mathf.Min((int)place, _count - 2);
            float K(int k) => _knots[Mathf.Clamp(k, 0, _count - 1), value];
            float a = K(i - 1), b = K(i), c = K(i + 1), d = K(i + 2), t = place - i;
            return (b + 0.5f * t * (c - a + t * (2f * a - 5f * b + 4f * c - d + t * (3f * (b - c) + d - a)))) * Scale[value];
        }

        private BodyMotion.Frame Moved(int i)
        {
            var f = _from[i];
            f.WeaponPosition += new Vector3(Offset(i, 0), Offset(i, 1), Offset(i, 2));
            var turn = new Vector3(Offset(i, 3), Offset(i, 4), Offset(i, 5));
            f.WeaponRotation = Quaternion.AngleAxis(turn.magnitude, turn) * f.WeaponRotation;
            f.RightElbow = Quaternion.AngleAxis(Offset(i, 6), f.WeaponPosition) * f.RightElbow;
            f.LeftElbow = Quaternion.AngleAxis(Offset(i, 7), f.WeaponPosition) * f.LeftElbow;
            return f;
        }

        private float Cost(int i, out float over, out string name, out float off)
        {
            var f = Moved(i);
            var axes = _top.rotation * _axes;
            var weapon = axes * f.WeaponRotation;
            var place = _top.position + axes * f.WeaponPosition;
            var cost = 0f;
            for (var v = 0; v < Values; v++)
            {
                var o = Offset(i, v) / Scale[v];
                cost += o * o * 0.06f;
            }

            over = float.MinValue;
            name = string.Empty;
            off = 0f;
            for (var side = 0; side < 2; side++)
            {
                var left = side == 1;
                var arm = left ? _left : _right;
                var contact = place + weapon * (left ? _entry.SupportHandPosition : _entry.GripPosition);
                var palm = weapon * Quaternion.Euler(left ? _entry.SupportHandEuler : _entry.GripEuler);
                arm.Write(_rest[side]);
                arm.Solve(contact, palm, axes * (left ? f.LeftElbow : f.RightElbow), 1f);
                var away = Vector3.Distance(arm.PalmPosition, contact);
                var by = JointRanges.Over(left, arm.Shoulder.position, _elbow(left).position, _hand(left).position, palm, out var joint);
                off = Mathf.Max(off, away);
                if (by > over)
                {
                    over = by;
                    name = (left ? "left " : "right ") + joint;
                }

                var line = arm.Shoulder.position - _hand(left).position;
                var turned = f.UpperChest * Quaternion.Inverse(axes); // as seen in the body's space: the chest turns under the arms
                _line[i * 2 + side] = turned * line;
                _out[i * 2 + side] = turned * Vector3.ProjectOnPlane(_elbow(left).position - arm.Shoulder.position, line);
                var straight = Mathf.Max(0f, _out[i * 2 + side].magnitude * -1f + 0.09f) / 0.03f; // an arm that is never quite straight
                cost += straight * straight;
                var strained = Mathf.Max(0f, by + 7f) / 3f; // a little to spare: the game blends into and out of it
                var stretched = away / 0.004f;
                cost += strained * strained + Mathf.Min(stretched * stretched, stretched * 4f);
            }

            return cost;
        }
    }
}
