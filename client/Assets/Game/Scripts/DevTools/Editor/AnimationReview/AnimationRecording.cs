using Game.DevTools.Editor;
using System;
using System.Collections.Generic;
using Game.Player;
using Game.Weapons;
using UnityEngine;

namespace Game.DevTools.AnimationReview
{
    /// <summary>The numbers of one scenario (JSON). Lengths in mm on a 1.8 m character, angles in degrees, times in seconds.</summary>
    [Serializable]
    public sealed class AnimationResult
    {
        public string Weapon;
        public string Category;
        public string Animation;
        public int Frames;
        public float RightHandMm, RightHandDegrees, LeftHandMm, LeftHandDegrees;
        public float RightDriftMm, LeftDriftMm;
        public int RightContactFrames, LeftContactFrames;
        public float RightFingerPercent = 100f, LeftFingerPercent = 100f;
        public string RightFingerGaps, LeftFingerGaps;
        public float HandPenetrationMm;
        public string HandPenetrationAt;
        public float BodyPenetrationMm;
        public string BodyPenetrationAt;
        public float StockInArmMm; // only for a weapon whose stock may touch the arm (AnimationLimits.StockMayTouchArm)
        public string StockInArmAt;
        public float JointOkPercent = 100f;
        public string JointWorst;
        public int ElbowFlips;
        public string ElbowFlipAt;
        public float FootSlideMm;
        public string FootSlideAt;
        public float FootSlideMeanMm;
        public float LoopMm, LoopDegrees;
        public int Loops;
        public int Snaps;
        public string SnapWorst;
        public float GameplayVisiblePercent;
        public float FireBlendFrames; // out of a sprint by a shot: frames until the weapon is up
        public int Errors;
        public string[] Failed;
    }

    /// <summary>
    /// Samples one scenario at 60 Hz after the game posed the frame and turns the samples into an <see cref="AnimationResult"/>.
    /// The hands are measured twice: the palm against the hold point of the weapon's entry (attachment, drift), and the
    /// skinned hand against the weapon's surface (contact and penetration), which does not depend on the solver's own numbers.
    /// </summary>
    public sealed class AnimationRecording
    {
        private const int Chest = 2, Head = 3, LeftElbow = 5, LeftWrist = 6, RightElbow = 8, RightWrist = 9;

        private static readonly HumanBodyBones[] Bones =
        {
            HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.Head,
            HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand,
            HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand,
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot,
            HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot,
        };

        private static readonly string[] Parts = { "palm", "thumb", "index", "fingers" };

        private struct Sample
        {
            public float T;
            public Vector3[] P; // bones, in the player's space
            public Quaternion[] R;
            public Vector3 Weapon, LeftHand, RightHand;
            public Quaternion WeaponR, LeftR, RightR;
            public bool Violent; // recoil or a strike: fast on purpose
            public bool NewWeapon;
            public bool LeftFree; // the left arm is the body clip's: motion capture, its reversals are not snaps
            public float LeftArm; // how much of the left arm is ours, 0..1
            public Vector3 LeftClip; // the left palm where the body's clip alone put it
            public float InBody; // how deep the weapon is in the body, mm
            public string InBodyAt;
            public float Cycle; // normalized time of the body's clip
            public Vector3 LeftToe, RightToe; // world, the height over the ground
        }

        private sealed class Hand
        {
            public readonly bool Left;
            public readonly List<Vector3> InWeapon = new List<Vector3>();
            public float Error, Angle;
            public int Contact;
            public int FingerGood, FingerAll;
            public readonly float[] Least = { 999f, 999f, 999f, 999f };
            public readonly float[] Most = { -999f, -999f, -999f, -999f };

            public Hand(bool left) => Left = left;
        }

        private readonly AnimationReviewStage _stage;
        private readonly SkinnedBody _body;
        private readonly AnimationResult _result;
        private readonly List<Sample> _samples = new List<Sample>();
        private readonly Hand _left = new Hand(true);
        private readonly Hand _right = new Hand(false);
        private readonly Transform[] _bones;
        private readonly Transform _leftToe, _rightToe;
        private readonly Animator _animator;
        private readonly float _mm; // metres to mm on a 1.8 m character
        private int _joints, _jointsOk;
        private float _jointWorst;
        private Vector3 _leftSwivel, _rightSwivel, _leftReach, _rightReach;
        private float _visible;
        private int _visibleCount;
        private float _sinceShot = 10f;
        private int _weapon = -1;

        /// <summary>The left palm of this frame's clip, in the player's space. Read after the Animator, before the arms are posed.</summary>
        public Vector3 LeftClip { private get; set; }

        public AnimationRecording(AnimationReviewStage stage, SkinnedBody body, WeaponDefinition weapon, string animation)
        {
            _stage = stage;
            _body = body;
            _animator = stage.Visual.Animator;
            _mm = 1000f * 1.8f / body.Height;
            _bones = Array.ConvertAll(Bones, b => _animator.GetBoneTransform(b));
            _leftToe = _animator.GetBoneTransform(HumanBodyBones.LeftToes);
            _rightToe = _animator.GetBoneTransform(HumanBodyBones.RightToes);
            _result = new AnimationResult { Weapon = weapon.Id, Category = weapon.Class.ToString(), Animation = animation };
        }

        /// <summary>One frame. The weapon against the body is measured in each; <paramref name="deep"/> also the fingers and the view; without <paramref name="skin"/> none of these.</summary>
        public void Add(in ReviewMoment m, float t, float dt, bool deep, bool skin = true)
        {
            var view = _stage.View;
            var pose = view.PoseModel.Pose;
            var root = _stage.Root;
            var inverse = Quaternion.Inverse(root.rotation);
            _sinceShot = m.Shot ? 0f : _sinceShot + dt;
            var s = new Sample
            {
                T = t, P = new Vector3[_bones.Length], R = new Quaternion[_bones.Length],
                Weapon = root.InverseTransformPoint(view.Weapon.position), WeaponR = inverse * view.Weapon.rotation,
                LeftHand = root.InverseTransformPoint(view.LeftArm.PalmPosition), LeftR = inverse * view.LeftArm.PalmRotation,
                RightHand = root.InverseTransformPoint(view.RightArm.PalmPosition), RightR = inverse * view.RightArm.PalmRotation,
                Violent = m.Strike || _sinceShot < 0.05f || view.PoseModel.Fired, NewWeapon = _weapon >= 0 && _weapon != view.WeaponIndex, LeftFree = pose.LeftArm <= 0.05f, LeftArm = pose.LeftArm, LeftClip = LeftClip,
                Cycle = _animator.GetCurrentAnimatorStateInfo(0).normalizedTime,
                LeftToe = OverGround(_leftToe), RightToe = OverGround(_rightToe),
            };
            _weapon = view.WeaponIndex;
            for (var i = 0; i < _bones.Length; i++)
            {
                s.P[i] = root.InverseTransformPoint(_bones[i].position);
                s.R[i] = inverse * _bones[i].rotation;
            }

            _samples.Add(s);
            _result.FireBlendFrames += view.PoseModel.Fired ? 1 : 0;
            var entry = view.ShownEntry;
            var rightHolds = pose.RightGrip >= 1f && (pose.Right.To == HandAnchor.Hold || pose.Right.Blend <= 0f);
            var leftHolds = entry.HasSupportHand && pose.LeftArm >= 0.999f && pose.Settled >= 1f && pose.Left.From == HandAnchor.Hold &&
                            (pose.Left.To == HandAnchor.Hold || pose.Left.Blend <= 0f);
            rightHolds &= view.Holds(false, out var rightAt, out var rightTurn);
            leftHolds &= view.Holds(true, out var leftAt, out var leftTurn);
            if (rightHolds)
            {
                Attach(_right, view.RightArm, view.Weapon, rightAt, rightTurn);
            }

            if (leftHolds)
            {
                Attach(_left, view.LeftArm, view.Weapon, leftAt, leftTurn);
            }

            Joints(false, view.RightArm, t, ref _rightSwivel, ref _rightReach);
            if (pose.LeftArm > 0.5f)
            {
                Joints(true, view.LeftArm, t, ref _leftSwivel, ref _leftReach);
            }
            else
            {
                _leftSwivel = Vector3.zero; // the body's clip moves it
            }

            if (!skin)
            {
                return;
            }

            _body.Read(view.Weapon.gameObject, _stage.GameplayEye);
            float depth;
            string where;
            if (AnimationLimits.StockMayTouchArm(_result.Weapon))
            {
                depth = _body.WeaponInBody(out where, out var inArm) * _mm;
                if (inArm * _mm > _result.StockInArmMm)
                {
                    _result.StockInArmMm = inArm * _mm;
                    _result.StockInArmAt = $"{t:0.00} s";
                }
            }
            else
            {
                depth = _body.WeaponInBody(out where) * _mm;
            }

            s.InBody = depth;
            s.InBodyAt = where;
            _samples[_samples.Count - 1] = s;
            if (depth > _result.BodyPenetrationMm)
            {
                _result.BodyPenetrationMm = depth;
                _result.BodyPenetrationAt = $"{where} at {t:0.00} s";
            }

            if (!deep)
            {
                return;
            }

            for (var part = 0; part < Parts.Length; part++)
            {
                if (rightHolds)
                {
                    Finger(_right, part, _body.HandDistance(false, part) * _mm, t);
                }

                if (leftHolds)
                {
                    Finger(_left, part, _body.HandDistance(true, part) * _mm, t);
                }
            }

            _visible += _body.VisibleShare();
            _visibleCount++;
        }

        private Vector3 OverGround(Transform toe) =>
            toe == null ? default : toe.position - Vector3.up * _stage.GroundAt(toe.position);

        private void Attach(Hand hand, ArmIk arm, Transform weapon, Vector3 position, Quaternion rotation)
        {
            hand.Contact++;
            hand.Error = Mathf.Max(hand.Error, Vector3.Distance(arm.PalmPosition, weapon.TransformPoint(position)) * _mm);
            hand.Angle = Mathf.Max(hand.Angle, Quaternion.Angle(arm.PalmRotation, weapon.rotation * rotation));
            hand.InWeapon.Add(weapon.InverseTransformPoint(arm.PalmPosition) - position); // off where it is meant to be, which may slide
        }

        private void Finger(Hand hand, int part, float mm, float t)
        {
            hand.FingerAll++;
            if (mm <= AnimationLimits.FingerGapMm && mm >= -AnimationLimits.HandPenetrationMm)
            {
                hand.FingerGood++;
            }

            hand.Least[part] = Mathf.Min(hand.Least[part], mm);
            hand.Most[part] = Mathf.Max(hand.Most[part], mm);
            if (-mm > _result.HandPenetrationMm)
            {
                _result.HandPenetrationMm = -mm;
                _result.HandPenetrationAt = $"{(hand.Left ? "left" : "right")} {Parts[part]} at {t:0.00} s";
            }
        }

        /// <summary>Wrist bend, forearm roll and elbow angle against the human ranges, and the elbow's swivel.</summary>
        private void Joints(bool left, ArmIk arm, float t, ref Vector3 swivel, ref Vector3 reach)
        {
            var shoulder = arm.Shoulder.position;
            var elbow = _bones[left ? LeftElbow : RightElbow].position;
            var wrist = _bones[left ? LeftWrist : RightWrist].position;
            var over = JointRanges.Over(left, shoulder, elbow, wrist, arm.PalmRotation, out var name);
            _joints++;
            if (over <= 0f)
            {
                _jointsOk++;
            }

            if (_joints == 1 || over > _jointWorst)
            {
                _jointWorst = over;
                _result.JointWorst = $"{(left ? "left" : "right")} {name} at {t:0.00} s ({(over > 0f ? $"{over:0} over" : $"{-over:0} to spare")})";
            }

            var side = Vector3.ProjectOnPlane(elbow - shoulder, (wrist - shoulder).normalized);
            if (side.magnitude < 0.03f)
            {
                swivel = Vector3.zero;
                return;
            }

            side = _stage.Root.InverseTransformDirection(side.normalized);
            var line = _stage.Root.InverseTransformDirection((wrist - shoulder).normalized);
            swivel = Quaternion.FromToRotation(reach, line) * swivel; // about the shoulder-wrist line: the line's own turn is the arm's swing
            reach = line;
            if (swivel != Vector3.zero && Vector3.Angle(swivel, side) > AnimationLimits.ElbowFlipDegrees)
            {
                _result.ElbowFlips++;
                _result.ElbowFlipAt = $"{(left ? "left" : "right")} {Vector3.Angle(swivel, side):0} deg at {t:0.00} s";
            }

            swivel = side;
        }

        public AnimationResult Finish(ReviewScenario scenario, int errors)
        {
            var r = _result;
            r.Frames = _samples.Count;
            r.Errors = errors;
            r.RightHandMm = _right.Error;
            r.RightHandDegrees = _right.Angle;
            r.RightContactFrames = _right.Contact;
            r.LeftHandMm = _left.Error;
            r.LeftHandDegrees = _left.Angle;
            r.LeftContactFrames = _left.Contact;
            if (scenario.Name != "switch_weapon")
            {
                r.RightDriftMm = Drift(_right.InWeapon);
                r.LeftDriftMm = Drift(_left.InWeapon);
            }

            r.RightFingerPercent = _right.FingerAll == 0 ? 100f : 100f * _right.FingerGood / _right.FingerAll;
            r.LeftFingerPercent = _left.FingerAll == 0 ? 100f : 100f * _left.FingerGood / _left.FingerAll;
            r.RightFingerGaps = Gaps(_right);
            r.LeftFingerGaps = Gaps(_left);
            r.JointOkPercent = _joints == 0 ? 100f : 100f * _jointsOk / _joints;
            r.GameplayVisiblePercent = _visibleCount == 0 ? 0f : 100f * _visible / _visibleCount;
            Feet();
            Continuity(scenario.Loops);
            r.Failed = Failures(r).ToArray();
            return r;
        }

        /// <summary>Every sample: weapon, palms (rotation as degrees) and bones in the player's space, toes in the world.</summary>
        public void WriteTrace(string path)
        {
            var text = new System.Text.StringBuilder("t,cycle,weapon_x,weapon_y,weapon_z,weapon_rx,weapon_ry,weapon_rz");
            foreach (var name in new[] { "left_palm", "right_palm" })
            {
                text.Append($",{name}_x,{name}_y,{name}_z,{name}_rx,{name}_ry,{name}_rz");
            }

            text.Append(",left_toe_x,left_toe_y,left_toe_z,right_toe_x,right_toe_y,right_toe_z");
            foreach (var bone in Bones)
            {
                text.Append($",{bone}_x,{bone}_y,{bone}_z,{bone}_rx,{bone}_ry,{bone}_rz");
            }

            text.Append(",weapon_in_body_mm,where");

            void Add(Vector3 v) => text.Append(FormattableString.Invariant($",{v.x:0.#####},{v.y:0.#####},{v.z:0.#####}"));
            foreach (var s in _samples)
            {
                text.Append(FormattableString.Invariant($"\n{s.T:0.0000},{s.Cycle:0.####}"));
                Add(s.Weapon);
                Add(s.WeaponR.eulerAngles);
                Add(s.LeftHand);
                Add(s.LeftR.eulerAngles);
                Add(s.RightHand);
                Add(s.RightR.eulerAngles);
                Add(s.LeftToe);
                Add(s.RightToe);
                for (var i = 0; i < Bones.Length; i++)
                {
                    Add(s.P[i]);
                    Add(s.R[i].eulerAngles);
                }

                text.Append(FormattableString.Invariant($",{s.InBody:0.#},{s.InBodyAt}"));
            }

            System.IO.File.WriteAllText(path, text.ToString());
        }

        private static string Gaps(Hand hand)
        {
            if (hand.FingerAll == 0)
            {
                return "not holding";
            }

            var text = string.Empty;
            for (var i = 0; i < Parts.Length; i++)
            {
                text += $"{(i > 0 ? ", " : string.Empty)}{Parts[i]} {hand.Least[i]:0}..{hand.Most[i]:0}";
            }

            return text;
        }

        private float Drift(List<Vector3> points)
        {
            var mean = Vector3.zero;
            foreach (var p in points)
            {
                mean += p / points.Count;
            }

            var drift = 0f;
            foreach (var p in points)
            {
                drift = Mathf.Max(drift, Vector3.Distance(p, mean));
            }

            return drift * _mm;
        }

        /// <summary>How far a toe slides while it is down: within 12 mm of its lowest point for at least 4 frames.</summary>
        private void Feet()
        {
            if (_leftToe == null || _rightToe == null || _samples.Count == 0)
            {
                return;
            }

            var total = 0f;
            var phases = 0;
            foreach (var left in new[] { true, false })
            {
                var toes = _samples.ConvertAll(s => left ? s.LeftToe : s.RightToe);
                var floor = float.MaxValue;
                foreach (var toe in toes)
                {
                    floor = Mathf.Min(floor, toe.y);
                }

                var start = -1;
                for (var i = 0; i <= toes.Count; i++)
                {
                    var down = i < toes.Count && toes[i].y < floor + 0.012f;
                    if (down && start < 0)
                    {
                        start = i;
                    }
                    else if (!down && start >= 0)
                    {
                        if (i - start >= 4)
                        {
                            var slide = 0f;
                            for (var a = start; a < i; a++)
                            {
                                for (var b = a + 1; b < i; b++)
                                {
                                    slide = Mathf.Max(slide, Vector3.ProjectOnPlane(toes[a] - toes[b], Vector3.up).magnitude * _mm);
                                }
                            }

                            total += slide;
                            phases++;
                            if (slide > _result.FootSlideMm)
                            {
                                _result.FootSlideMm = slide;
                                _result.FootSlideAt = $"{(left ? "left" : "right")} {_samples[start].T:0.00}-{_samples[i - 1].T:0.00} s";
                            }
                        }

                        start = -1;
                    }
                }
            }

            _result.FootSlideMeanMm = phases == 0 ? 0f : total / phases;
        }

        /// <summary>Jumps off the path the frames before predict: where the body's clip starts again, and anywhere for hands and weapon.</summary>
        private void Continuity(bool loops)
        {
            var worst = 0f;
            for (var i = 2; i < _samples.Count; i++)
            {
                var a = _samples[i - 2];
                var b = _samples[i - 1];
                var c = _samples[i];
                if (loops && Mathf.Floor(c.Cycle) > Mathf.Floor(b.Cycle))
                {
                    _result.Loops++;
                    for (var k = 0; k < _bones.Length; k++)
                    {
                        _result.LoopMm = Mathf.Max(_result.LoopMm, (c.P[k] - 2f * b.P[k] + a.P[k]).magnitude * _mm);
                        _result.LoopDegrees = Mathf.Max(_result.LoopDegrees, Residual(a.R[k], b.R[k], c.R[k]));
                    }
                }

                if (a.Violent || b.Violent || c.Violent)
                {
                    continue;
                }

                if (!b.NewWeapon && !c.NewWeapon)
                {
                    Snap(ref worst, "weapon", a.Weapon, b.Weapon, c.Weapon, a.WeaponR, b.WeaponR, c.WeaponR, c.T);
                }

                Snap(ref worst, "right hand", a.RightHand, b.RightHand, c.RightHand, a.RightR, b.RightR, c.RightR, c.T);
                if (!a.LeftFree || !b.LeftFree || !c.LeftFree)
                {
                    // Half let go, half of the clip's own arm swing shows in the hand: that part is motion capture, not a snap.
                    var clip = (1f - b.LeftArm) * (c.LeftClip - 2f * b.LeftClip + a.LeftClip);
                    Snap(ref worst, "left hand", a.LeftHand, b.LeftHand, c.LeftHand - clip, a.LeftR, b.LeftR, c.LeftR, c.T);
                }

                Snap(ref worst, "head", a.P[Head], b.P[Head], c.P[Head], a.R[Head], b.R[Head], c.R[Head], c.T);
                Snap(ref worst, "chest", a.P[Chest], b.P[Chest], c.P[Chest], a.R[Chest], b.R[Chest], c.R[Chest], c.T);
            }
        }

        private void Snap(ref float worst, string what, Vector3 a, Vector3 b, Vector3 c, Quaternion ra, Quaternion rb, Quaternion rc, float t)
        {
            var mm = (c - 2f * b + a).magnitude * _mm;
            var degrees = Residual(ra, rb, rc);
            var share = Mathf.Max(mm / AnimationLimits.SnapMm, degrees / AnimationLimits.SnapDegrees);
            if (share > 1f)
            {
                _result.Snaps++;
            }

            if (share > worst)
            {
                worst = share;
                _result.SnapWorst = $"{what} {mm:0} mm {degrees:0.0} deg at {t:0.00} s";
            }
        }

        private static float Residual(Quaternion a, Quaternion b, Quaternion c) => Quaternion.Angle(b * Quaternion.Inverse(a) * b, c);

        private static List<string> Failures(AnimationResult r)
        {
            var failed = new List<string>();
            void Check(bool bad, string text)
            {
                if (bad)
                {
                    failed.Add(text);
                }
            }

            Check(r.RightHandMm > AnimationLimits.PrimaryHandMm, $"primary hand {r.RightHandMm:0.0} mm off");
            Check(r.LeftHandMm > AnimationLimits.SecondaryHandMm, $"secondary hand {r.LeftHandMm:0.0} mm off");
            Check(r.RightHandDegrees > AnimationLimits.HandDegrees, $"primary hand turned {r.RightHandDegrees:0.0} deg");
            Check(r.LeftHandDegrees > AnimationLimits.HandDegrees, $"secondary hand turned {r.LeftHandDegrees:0.0} deg");
            Check(r.RightDriftMm > AnimationLimits.DriftMm, $"primary hand drifts {r.RightDriftMm:0.0} mm");
            Check(r.LeftDriftMm > AnimationLimits.DriftMm, $"secondary hand drifts {r.LeftDriftMm:0.0} mm");
            Check(r.RightFingerPercent < AnimationLimits.FingerContactPercent, $"right fingers {r.RightFingerPercent:0}% ({r.RightFingerGaps})");
            Check(r.LeftFingerPercent < AnimationLimits.FingerContactPercent, $"left fingers {r.LeftFingerPercent:0}% ({r.LeftFingerGaps})");
            Check(r.HandPenetrationMm > AnimationLimits.HandPenetrationMm, $"hand in weapon {r.HandPenetrationMm:0} mm ({r.HandPenetrationAt})");
            Check(r.BodyPenetrationMm > AnimationLimits.BodyPenetrationMm, $"weapon in body {r.BodyPenetrationMm:0} mm ({r.BodyPenetrationAt})");
            Check(r.StockInArmMm > AnimationLimits.StockInArmMm, $"stock in arm {r.StockInArmMm:0} mm ({r.StockInArmAt})");
            Check(r.JointOkPercent < 100f, $"joints {r.JointOkPercent:0}% in range ({r.JointWorst})");
            Check(r.ElbowFlips > 0, $"elbow flips {r.ElbowFlips} ({r.ElbowFlipAt})");
            Check(r.FootSlideMm > AnimationLimits.FootSlideMm, $"foot slides {r.FootSlideMm:0} mm ({r.FootSlideAt})");
            Check(r.LoopMm > AnimationLimits.LoopMm || r.LoopDegrees > AnimationLimits.LoopDegrees, $"loop jumps {r.LoopMm:0.0} mm {r.LoopDegrees:0.0} deg");
            Check(r.Snaps > 0, $"snaps {r.Snaps} (worst {r.SnapWorst})");
            Check(r.Errors > 0, $"{r.Errors} errors in the log");
            return failed;
        }
    }
}
