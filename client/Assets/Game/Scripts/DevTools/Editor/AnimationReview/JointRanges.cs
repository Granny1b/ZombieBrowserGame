using Game.Player;
using UnityEngine;

namespace Game.DevTools.AnimationReview
{
    /// <summary>How far an arm is outside the human ranges of <see cref="AnimationLimits"/>.</summary>
    public static class JointRanges
    {
        /// <summary>Degrees over the nearest limit (negative = to spare); <paramref name="name"/> says which.</summary>
        public static float Over(bool left, Vector3 shoulder, Vector3 elbow, Vector3 wrist, Quaternion palm, out string name)
        {
            var upper = (elbow - shoulder).normalized;
            var fore = (wrist - elbow).normalized;
            var inPalm = Quaternion.Inverse(palm) * fore;
            var flexion = Mathf.Atan2(inPalm.y, inPalm.z) * Mathf.Rad2Deg; // towards the palm
            var radial = Mathf.Atan2(left ? -inPalm.x : inPalm.x, inPalm.z) * Mathf.Rad2Deg; // towards the thumb
            var bend = 180f - Vector3.Angle(upper, fore);
            var over = Mathf.Max(flexion - AnimationLimits.WristFlexion, -flexion - AnimationLimits.WristExtension);
            var (joint, value) = (flexion > 0f ? "wrist flexion" : "wrist extension", Mathf.Abs(flexion));
            void Worse(float by, string which, float degrees)
            {
                if (by > over)
                {
                    over = by;
                    (joint, value) = (which, degrees);
                }
            }

            Worse(Mathf.Max(radial - AnimationLimits.WristRadial, -radial - AnimationLimits.WristUlnar),
                radial > 0f ? "wrist radial" : "wrist ulnar", Mathf.Abs(radial));
            Worse(Mathf.Max(AnimationLimits.ElbowMin - bend, bend - AnimationLimits.ElbowMax), "elbow", bend);
            if (bend < 165f)
            {
                var thumb = Vector3.ProjectOnPlane(palm * (left ? Vector3.right : Vector3.left), fore);
                var middle = Vector3.ProjectOnPlane(-upper, fore); // the thumb points here half way between palm up and palm down
                var roll = Vector3.SignedAngle(middle, thumb, fore) * (left ? 1f : -1f);
                Worse(Mathf.Abs(roll) - AnimationLimits.ForearmRoll, roll > 0f ? "forearm supination" : "forearm pronation", Mathf.Abs(roll));
            }

            name = $"{joint} {value:0}";
            return over;
        }
    }
}
