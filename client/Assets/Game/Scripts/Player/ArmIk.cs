using Game.Weapons;
using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// One arm of a humanoid model, posed after the Animator wrote the frame (ADR 005 W18): an analytic two-bone reach for
    /// shoulder, elbow and hand, and a <see cref="HandShape"/> for the fingers. The arm is built up from the model's rest
    /// pose, not from the clip's arm, so the elbow always folds in its own hinge: it swings to where wrist and forearm are
    /// least strained (<see cref="Swivel"/>), and the forearm and upper arm take most of the hand's roll, so the wrist is not wrung. The
    /// hand's axes are measured from its finger bones, so any humanoid rig works without numbers. No allocation after the
    /// constructor.
    /// </summary>
    public sealed class ArmIk
    {
        /// <summary>Elbow places tried around the pole: -4..4 times this many degrees.</summary>
        private const float SwivelStep = 20f;

        /// <summary>Degrees that cost as much as each other: bending the wrist up or down, to a side, rolling the forearm, leaving the pole.</summary>
        private const float FlexEase = 45f, SideEase = 22f, RollEase = 60f, PoleEase = 42f;

        /// <summary>From here on (degrees) a joint is near its end, and the elbow gives way to spare it.</summary>
        private const float FlexEnd = 60f, RadialEnd = 17f, UlnarEnd = 21f, RollEnd = 69f, EndEase = 19f;

        /// <summary>A hand at work rests a little towards the little finger.</summary>
        private const float SideRest = 8f;

        /// <summary>Shares of the hand's roll the forearm and the upper arm take; the wrist keeps the rest.</summary>
        private const float ForearmRoll = 0.5f, UpperRoll = 0.15f;

        private struct Finger
        {
            public Transform Bone;
            public Quaternion Rest;
            public Vector3 Axis; // curl axis in the parent's space
            public Vector3 Across; // thumb base only: turns the thumb in front of the palm
            public int Group; // 0 thumb, 1 index, 2 the others
            public int Joint;
        }

        /// <summary>How far the shoulder lifts for a high hand and comes forward for a far one, degrees.</summary>
        private const float Raise = 26f, Protract = 16f;

        private readonly Transform _clavicle;
        private readonly Quaternion _clavicleRest = Quaternion.identity;
        private readonly Vector3 _torsoUp, _torsoForward; // in the clavicle's parent's space
        private readonly Transform _upper;
        private readonly Transform _lower;
        private readonly Transform _hand;
        private readonly float _upperLength;
        private readonly float _lowerLength;
        private readonly Quaternion _palm; // palm rotation in the hand bone's space
        private readonly float _palmLength;
        private readonly Finger[] _fingers;
        private readonly Vector3 _thumbSide; // in the palm's space
        private readonly Quaternion _upperBind; // the bone in the basis (along the bone, elbow hinge) of the rest pose
        private readonly Quaternion _lowerBind;
        private readonly float _restRoll;
        private readonly float _side; // -1 left, 1 right

        /// <summary>All three arm bones exist.</summary>
        public bool Valid { get; }

        /// <summary>The upper arm's joint.</summary>
        public Transform Shoulder => _upper;

        /// <summary>The joint's distance from the middle of the body, in the rest pose.</summary>
        public float ShoulderHalf { get; }

        /// <summary>How far the hand can be from the shoulder.</summary>
        public float Reach => (_upperLength + _lowerLength) * 0.995f;

        /// <summary>Reads the bones of <paramref name="animator"/> while the model still stands in its rest pose.</summary>
        public ArmIk(Animator animator, bool left)
        {
            _side = left ? -1f : 1f;
            _upper = animator.GetBoneTransform(left ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm);
            _lower = animator.GetBoneTransform(left ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm);
            _hand = animator.GetBoneTransform(left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
            Valid = _upper != null && _lower != null && _hand != null;
            if (!Valid)
            {
                _fingers = new Finger[0];
                return;
            }

            _clavicle = animator.GetBoneTransform(left ? HumanBodyBones.LeftShoulder : HumanBodyBones.RightShoulder);
            if (_clavicle != null)
            {
                var toParent = Quaternion.Inverse(_clavicle.parent.rotation);
                _clavicleRest = _clavicle.localRotation;
                _torsoUp = toParent * animator.transform.up;
                _torsoForward = toParent * animator.transform.forward;
            }

            ShoulderHalf = Mathf.Abs(animator.transform.InverseTransformPoint(_upper.position).x);
            _upperLength = Vector3.Distance(_upper.position, _lower.position);
            _lowerLength = Vector3.Distance(_lower.position, _hand.position);

            var index = animator.GetBoneTransform(left ? HumanBodyBones.LeftIndexProximal : HumanBodyBones.RightIndexProximal);
            var middle = animator.GetBoneTransform(left ? HumanBodyBones.LeftMiddleProximal : HumanBodyBones.RightMiddleProximal);
            var finger = middle != null ? middle : index;
            var along = finger != null ? finger.position - _hand.position
                : (_hand.position - _lower.position).normalized * (0.35f * _lowerLength); // a hand without finger bones
            var thumbSide = index != null && middle != null ? index.position - middle.position : animator.transform.forward;
            var right = left ? thumbSide : -thumbSide;
            if (middle != null && index != null)
            {
                along = (middle.position + index.position) * 0.5f - _hand.position;
            }

            var palm = Quaternion.LookRotation(along, Vector3.Cross(along, right));
            _palm = Quaternion.Inverse(_hand.rotation) * palm;
            _palmLength = Mathf.Max(0.04f, along.magnitude);
            _thumbSide = left ? Vector3.right : Vector3.left;
            _fingers = Fingers(animator, left, palm);

            // In the rest pose the arm is straight; the elbow would fold it forward.
            var upper = (_lower.position - _upper.position).normalized;
            var lower = (_hand.position - _lower.position).normalized;
            var hinge = Vector3.Cross(upper, animator.transform.forward).normalized;
            _upperBind = Quaternion.Inverse(Quaternion.LookRotation(upper, hinge)) * _upper.rotation;
            _lowerBind = Quaternion.Inverse(Quaternion.LookRotation(lower, hinge)) * _lower.rotation;
            _restRoll = Roll(lower, hinge, palm);
        }

        private Finger[] Fingers(Animator animator, bool left, Quaternion palm)
        {
            var first = (int)(left ? HumanBodyBones.LeftThumbProximal : HumanBodyBones.RightThumbProximal);
            var found = new Finger[15];
            var count = 0;
            for (var i = 0; i < 15; i++)
            {
                var bone = animator.GetBoneTransform((HumanBodyBones)(first + i));
                if (bone == null || bone.parent == null)
                {
                    continue;
                }

                // Fingers fold about the palm's right axis; the thumb folds over the palm and turns in front of it.
                var group = i < 3 ? 0 : i < 6 ? 1 : 2;
                var toParent = Quaternion.Inverse(bone.parent.rotation) * palm;
                found[count++] = new Finger
                {
                    Bone = bone, Rest = bone.localRotation, Group = group, Joint = i % 3,
                    Axis = (toParent * (group == 0 ? new Vector3(0.45f, 0.8f * _side, 0.2f * _side) : Vector3.right)).normalized,
                    Across = (toParent * new Vector3(0f, 0f, _side)).normalized,
                };
            }

            var result = new Finger[count];
            System.Array.Copy(found, result, count);
            return result;
        }

        /// <summary>An arm's joints, each in its parent's space: two of them mix without a joint ever leaving its range.</summary>
        public struct Joints
        {
            public Quaternion Clavicle, Upper, Lower, Hand;

            public static Joints Mix(in Joints a, in Joints b, float t) => new Joints
            {
                Clavicle = Quaternion.Slerp(a.Clavicle, b.Clavicle, t), Upper = Quaternion.Slerp(a.Upper, b.Upper, t),
                Lower = Quaternion.Slerp(a.Lower, b.Lower, t), Hand = Quaternion.Slerp(a.Hand, b.Hand, t),
            };
        }

        /// <summary>The arm as it is now.</summary>
        public Joints Read() => new Joints
        {
            Clavicle = _clavicle != null ? _clavicle.localRotation : Quaternion.identity,
            Upper = _upper.localRotation, Lower = _lower.localRotation, Hand = _hand.localRotation,
        };

        public void Write(in Joints joints)
        {
            if (_clavicle != null)
            {
                _clavicle.localRotation = joints.Clavicle;
            }

            _upper.localRotation = joints.Upper;
            _lower.localRotation = joints.Lower;
            _hand.localRotation = joints.Hand;
        }

        /// <summary>The palm's rotation now.</summary>
        public Quaternion PalmRotation => _hand.rotation * _palm;

        /// <summary>The point the palm touches now.</summary>
        public Vector3 PalmPosition => _hand.position + PalmRotation * PalmOffset;

        /// <summary>The wrist of a palm at <paramref name="contact"/> with <paramref name="palmRotation"/>, in their space.</summary>
        public Vector3 Wrist(Vector3 contact, Quaternion palmRotation) => contact - palmRotation * PalmOffset;

        private Vector3 PalmOffset => new Vector3(0f, -0.3f * _palmLength, 0.85f * _palmLength);

        /// <summary>
        /// Puts the palm at <paramref name="contact"/> with <paramref name="palmRotation"/> (forward along the fingers, up out
        /// of the back of the hand), the elbow towards <paramref name="pole"/> (a world direction) as far as the wrist allows.
        /// Out of reach: as far as the arm goes. <paramref name="weight"/> blends from the animated arm.
        /// </summary>
        public void Solve(Vector3 contact, Quaternion palmRotation, Vector3 pole, float weight)
        {
            if (!Valid || weight <= 0f)
            {
                return;
            }

            var wrist = contact - palmRotation * PalmOffset;
            Girdle(wrist, weight);
            var upperFrom = _upper.rotation;
            var lowerFrom = _lower.rotation;
            var handFrom = _hand.rotation;
            var shoulder = _upper.position;
            Plan(shoulder, contact, palmRotation, pole, out var elbow, out wrist);
            var reach = (wrist - shoulder).normalized;

            var upper = (elbow - shoulder).normalized;
            var lower = (wrist - elbow).normalized;
            var hinge = Vector3.Cross(Vector3.ProjectOnPlane(elbow - shoulder, reach), reach).normalized;
            var roll = Roll(lower, hinge, palmRotation) - _restRoll;
            _upper.rotation = Quaternion.AngleAxis(roll * UpperRoll, upper) * Quaternion.LookRotation(upper, hinge) * _upperBind;
            _lower.rotation = Quaternion.AngleAxis(roll * (UpperRoll + ForearmRoll), lower) * Quaternion.LookRotation(lower, hinge) * _lowerBind;
            if (Loose > 0f)
            {
                var straight = Quaternion.FromToRotation(palmRotation * Vector3.forward, lower) * palmRotation;
                palmRotation = Quaternion.Slerp(palmRotation, straight, Loose);
            }

            var hand = palmRotation * Quaternion.Inverse(_palm);
            if (weight >= 1f)
            {
                _hand.rotation = hand;
                return;
            }

            var upperTo = _upper.rotation;
            var lowerTo = _lower.rotation;
            _upper.rotation = Quaternion.Slerp(upperFrom, upperTo, weight);
            _lower.rotation = Quaternion.Slerp(lowerFrom, lowerTo, weight);
            _hand.rotation = Quaternion.Slerp(handFrom, hand, weight);
        }

        /// <summary>Where elbow and wrist go for a palm, from a shoulder at <paramref name="shoulder"/>. Moves nothing.</summary>
        public void Plan(Vector3 shoulder, Vector3 contact, Quaternion palmRotation, Vector3 pole, out Vector3 elbow, out Vector3 wrist)
        {
            wrist = contact - palmRotation * PalmOffset;
            pole = Swivel(shoulder, wrist, (wrist - shoulder).normalized, pole, palmRotation);
            Elbow(shoulder, wrist, pole, _upperLength, _lowerLength, out elbow, out wrist);
        }

        /// <summary>
        /// 0 = the hand is turned exactly as asked, 1 = it follows the forearm (a hand on its way that holds nothing). Set
        /// before <see cref="Solve"/>.
        /// </summary>
        public float Loose { get; set; }

        /// <summary>From the shoulder to the wrist now, world.</summary>
        public Vector3 Direction => (_hand.position - _upper.position).normalized;

        /// <summary>From the shoulder to the elbow now, world.</summary>
        public Vector3 ElbowDirection => (_lower.position - _upper.position).normalized;

        /// <summary>Swings the elbow about the line from shoulder to wrist towards <paramref name="to"/> (world); the hand stays as it is.</summary>
        public void Steer(Vector3 to, float weight)
        {
            var axis = Direction;
            var from = Vector3.ProjectOnPlane(_lower.position - _upper.position, axis);
            to = Vector3.ProjectOnPlane(to, axis);
            if (!Valid || weight <= 0f || from.sqrMagnitude < 1e-6f || to.sqrMagnitude < 1e-6f)
            {
                return;
            }

            var hand = _hand.rotation;
            _upper.rotation = Quaternion.AngleAxis(Vector3.SignedAngle(from, to, axis) * weight, axis) * _upper.rotation;
            _hand.rotation = hand;
        }

        /// <summary>Metres a recoiling weapon pushes this shoulder back, set before <see cref="Solve"/>.</summary>
        public float Pushed { get; set; }

        /// <summary>The shoulder goes with the arm: up with a raised hand, forward with a stretched one.</summary>
        private void Girdle(Vector3 wrist, float weight)
        {
            if (_clavicle == null)
            {
                return;
            }

            // From where the shoulder rests, not from where the body's clip has it: the same arm whatever the legs do.
            var chest = _clavicle.parent;
            var to = wrist - chest.TransformPoint(_clavicle.localPosition + _clavicleRest * Vector3.Scale(_clavicle.localScale, _upper.localPosition));
            var height = Vector3.Dot(to, _clavicle.parent.rotation * _torsoUp);
            var raise = Raise * Mathf.SmoothStep(0f, 1f, (height + 0.2f) / 0.35f);
            var forward = Protract * Mathf.SmoothStep(0f, 1f, (to.magnitude / (_upperLength + _lowerLength) - 0.72f) / 0.28f);
            forward -= Mathf.Asin(Mathf.Clamp(Pushed / 0.12f, 0f, 0.5f)) * Mathf.Rad2Deg;
            var turned = Quaternion.AngleAxis(raise * _side, _torsoForward) * Quaternion.AngleAxis(-forward * _side, _torsoUp) * _clavicleRest;
            _clavicle.localRotation = Quaternion.Slerp(_clavicle.localRotation, turned, weight);
        }

        /// <summary>
        /// The elbow's direction: turned from <paramref name="pole"/> about the shoulder-wrist line to where the wrist bends
        /// and the forearm rolls least. An average of nine places, weighed by their strain, so it glides and never jumps from
        /// one good place to another.
        /// </summary>
        private Vector3 Swivel(Vector3 shoulder, Vector3 wrist, Vector3 reach, Vector3 pole, Quaternion palmRotation)
        {
            pole = Vector3.ProjectOnPlane(pole, reach);
            if (pole.sqrMagnitude < 1e-6f)
            {
                return pole;
            }

            pole.Normalize();
            Elbow(shoulder, wrist, pole, _upperLength, _lowerLength, out var elbow, out var end);
            var out2 = Vector3.Dot(elbow - shoulder, pole);
            var middle = elbow - pole * out2;
            var side = Vector3.Cross(reach, pole);
            var toPalm = Quaternion.Inverse(palmRotation);
            var thumb = palmRotation * _thumbSide;
            float total = 0f, sum = 0f;
            for (var i = -4; i <= 4; i++)
            {
                var angle = i * SwivelStep;
                var direction = pole * Mathf.Cos(angle * Mathf.Deg2Rad) + side * Mathf.Sin(angle * Mathf.Deg2Rad);
                var lower = (end - middle - direction * out2) / _lowerLength;
                var inPalm = toPalm * lower;
                var flexed = Mathf.Atan2(inPalm.y, inPalm.z) * Mathf.Rad2Deg;
                var flex = flexed / FlexEase;
                var toThumb = Mathf.Atan2(inPalm.x * _side, inPalm.z) * Mathf.Rad2Deg;
                var aside = (toThumb + SideRest) / SideEase;
                var hinge = Vector3.Cross(direction, reach);
                var roll = Vector3.SignedAngle(Vector3.Cross(hinge, lower), Vector3.ProjectOnPlane(thumb, lower), lower);
                var strain = Past(Mathf.Abs(flexed), FlexEnd) + Past(toThumb, RadialEnd) + Past(-toThumb, UlnarEnd) + Past(Mathf.Abs(roll), RollEnd);
                roll /= RollEase;
                var weight = Mathf.Exp(-3.5f * (flex * flex + aside * aside + roll * roll + strain + angle * angle / (PoleEase * PoleEase)) + 3f);
                total += weight;
                sum += weight * angle;
            }

            var best = total > 1e-20f ? sum / total * Mathf.Deg2Rad : 0f;
            return pole * Mathf.Cos(best) + side * Mathf.Sin(best);
        }

        private static float Past(float angle, float end)
        {
            var past = Mathf.Max(0f, angle - end) / EndEase;
            return past * past;
        }

        /// <summary>The hand's roll about the forearm, degrees; 0 = the thumb points back over the upper arm (half way).</summary>
        private float Roll(Vector3 lower, Vector3 hinge, Quaternion palm)
        {
            var middle = Vector3.Cross(hinge, lower);
            var thumb = Vector3.ProjectOnPlane(palm * _thumbSide, lower);
            return Vector3.SignedAngle(middle, thumb, lower);
        }

        /// <summary>
        /// Two-bone reach: the elbow of an arm with the given lengths from <paramref name="shoulder"/> to
        /// <paramref name="target"/>, bent towards <paramref name="pole"/>; <paramref name="wrist"/> is the target pulled into
        /// reach. Pure.
        /// </summary>
        public static void Elbow(Vector3 shoulder, Vector3 target, Vector3 pole, float upper, float lower, out Vector3 elbow,
            out Vector3 wrist)
        {
            var to = target - shoulder;
            var distance = to.magnitude;
            var direction = distance > 1e-4f ? to / distance : Vector3.forward;
            distance = Mathf.Clamp(distance, Mathf.Abs(upper - lower) + 0.02f, (upper + lower) * 0.995f);
            wrist = shoulder + direction * distance;
            var along = (upper * upper - lower * lower + distance * distance) / (2f * distance);
            var out2 = upper * upper - along * along;
            var side = Vector3.ProjectOnPlane(pole, direction);
            side = side.sqrMagnitude > 1e-6f ? side.normalized
                : Vector3.Cross(direction, Mathf.Abs(direction.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            elbow = shoulder + direction * along + side * Mathf.Sqrt(Mathf.Max(0f, out2));
        }

        /// <summary>Bends the fingers to <paramref name="shape"/>, from the rest pose, over the animated pose by <paramref name="weight"/>.</summary>
        public void Shape(in HandShape shape, float weight)
        {
            if (weight <= 0f)
            {
                return;
            }

            foreach (var f in _fingers)
            {
                Quaternion pose;
                if (f.Group == 0)
                {
                    pose = Quaternion.AngleAxis(f.Joint == 0 ? shape.Thumb.y : f.Joint == 1 ? shape.Thumb.y : shape.Thumb.z, f.Axis);
                    if (f.Joint == 0)
                    {
                        pose = Quaternion.AngleAxis(shape.Thumb.x, f.Across) * Quaternion.AngleAxis(shape.Thumb.y * 0.5f, f.Axis);
                    }
                }
                else
                {
                    var bend = f.Group == 1 ? shape.Index : shape.Fingers;
                    pose = Quaternion.AngleAxis(f.Joint == 0 ? bend.x : f.Joint == 1 ? bend.y : bend.z, f.Axis);
                }

                pose *= f.Rest;
                f.Bone.localRotation = weight >= 1f ? pose : Quaternion.Slerp(f.Bone.localRotation, pose, weight);
            }
        }
    }
}
