using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// One arm of a humanoid model, posed after the Animator wrote the frame (ADR 005 W18): an analytic two-bone reach for
    /// shoulder, elbow and hand, and finger curls on top of the model's rest pose. The hand's axes are measured from its
    /// finger bones, so any humanoid rig works without numbers. No allocation after the constructor.
    /// </summary>
    public sealed class ArmIk
    {
        private struct Finger
        {
            public Transform Bone;
            public Quaternion Rest;
            public Vector3 Axis; // curl axis in the parent's space
            public float Share;
            public bool Index;
            public bool Thumb;
        }

        private readonly Transform _upper;
        private readonly Transform _lower;
        private readonly Transform _hand;
        private readonly float _upperLength;
        private readonly float _lowerLength;
        private readonly Quaternion _palm; // palm rotation in the hand bone's space
        private readonly float _palmLength;
        private readonly Finger[] _fingers;

        /// <summary>All three arm bones exist.</summary>
        public bool Valid { get; }

        /// <summary>The upper arm's joint.</summary>
        public Transform Shoulder => _upper;

        /// <summary>How far the hand can be from the shoulder.</summary>
        public float Reach => (_upperLength + _lowerLength) * 0.995f;

        /// <summary>Reads the bones of <paramref name="animator"/> while the model still stands in its rest pose.</summary>
        public ArmIk(Animator animator, bool left)
        {
            _upper = animator.GetBoneTransform(left ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm);
            _lower = animator.GetBoneTransform(left ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm);
            _hand = animator.GetBoneTransform(left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
            Valid = _upper != null && _lower != null && _hand != null;
            if (!Valid)
            {
                _fingers = new Finger[0];
                return;
            }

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
            _fingers = Fingers(animator, left, palm);
        }

        private static Finger[] Fingers(Animator animator, bool left, Quaternion palm)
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

                var thumb = i < 3;
                // Fingers fold about the palm's right axis; the thumb folds across the palm.
                var axis = thumb ? palm * new Vector3(0.35f, left ? -0.8f : 0.8f, left ? -0.45f : 0.45f) : palm * Vector3.right;
                found[count++] = new Finger
                {
                    Bone = bone, Rest = bone.localRotation, Axis = (Quaternion.Inverse(bone.parent.rotation) * axis).normalized,
                    Share = thumb ? (i == 0 ? 0.3f : 0.5f) : i % 3 == 0 ? 0.85f : i % 3 == 1 ? 1f : 0.7f,
                    Index = i >= 3 && i < 6, Thumb = thumb,
                };
            }

            var result = new Finger[count];
            System.Array.Copy(found, result, count);
            return result;
        }

        /// <summary>The palm's rotation now.</summary>
        public Quaternion PalmRotation => _hand.rotation * _palm;

        /// <summary>The point the palm touches now.</summary>
        public Vector3 PalmPosition => _hand.position + PalmRotation * PalmOffset;

        private Vector3 PalmOffset => new Vector3(0f, -0.3f * _palmLength, 0.85f * _palmLength);

        /// <summary>
        /// Puts the palm at <paramref name="contact"/> with <paramref name="palmRotation"/> (forward along the fingers, up out
        /// of the back of the hand), the elbow towards <paramref name="pole"/> (a world direction). Out of reach: as far as
        /// the arm goes. <paramref name="weight"/> blends from the animated arm.
        /// </summary>
        public void Solve(Vector3 contact, Quaternion palmRotation, Vector3 pole, float weight)
        {
            if (!Valid || weight <= 0f)
            {
                return;
            }

            var upperFrom = _upper.rotation;
            var lowerFrom = _lower.rotation;
            var handFrom = _hand.rotation;
            var shoulder = _upper.position;
            var wrist = contact - palmRotation * PalmOffset;
            Elbow(shoulder, wrist, pole, _upperLength, _lowerLength, out var elbow, out wrist);

            _upper.rotation = Quaternion.FromToRotation(_lower.position - _upper.position, elbow - shoulder) * _upper.rotation;
            _lower.rotation = Quaternion.FromToRotation(_hand.position - _lower.position, wrist - _lower.position) * _lower.rotation;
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

        /// <summary>
        /// Closes the fingers by <paramref name="curl"/> degrees per joint (index finger and thumb on their own) from the
        /// rest pose, blended over the animated pose by <paramref name="weight"/>.
        /// </summary>
        public void Curl(float curl, float index, float thumb, float weight)
        {
            if (weight <= 0f)
            {
                return;
            }

            foreach (var f in _fingers)
            {
                var angle = (f.Thumb ? thumb : f.Index ? index : curl) * f.Share;
                var pose = Quaternion.AngleAxis(angle, f.Axis) * f.Rest;
                f.Bone.localRotation = weight >= 1f ? pose : Quaternion.Slerp(f.Bone.localRotation, pose, weight);
            }
        }
    }
}
