using System;
using Game.Weapons;
using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// How a character takes its weapons off the body and puts them back (ADR 028): the artist's paths, thirty keys a second.
    /// It is made from bought art, so it only lives in the git-ignored local registry override, under <see cref="IdOf"/>
    /// (<c>LocalWearSetup</c>, editor). Without one the weapons move as <see cref="WeaponPoseModel"/> says.
    /// </summary>
    public sealed class TransferSet : ScriptableObject
    {
        /// <summary>One moment. "Lead" is the hand that carries the weapon: the right one, for a long gun the left one.</summary>
        [Serializable]
        public struct Key
        {
            /// <summary>0 = on the body, 1 = in the hands, along the way of the weapon (not of time).</summary>
            public float progress;

            public float contactR, contactL, closeR, closeL, reachR, reachL;

            /// <summary>Degrees the back turns, leans and tips; how much the head looks for the weapon.</summary>
            public float yaw, lean, roll, look;

            /// <summary>Shares: at its place on the body, in the hold, turned like its place on the body.</summary>
            public float mount, ready, orient;

            public Vector3 offset, path, euler, poleR, poleL;

            /// <summary>Four moments with a share each.</summary>
            public static Key Mix(in Key a, in Key b, in Key c, in Key d, Vector4 s) => new Key
            {
                progress = Sum(a.progress, b.progress, c.progress, d.progress, s),
                contactR = Sum(a.contactR, b.contactR, c.contactR, d.contactR, s), contactL = Sum(a.contactL, b.contactL, c.contactL, d.contactL, s),
                closeR = Sum(a.closeR, b.closeR, c.closeR, d.closeR, s), closeL = Sum(a.closeL, b.closeL, c.closeL, d.closeL, s),
                reachR = Sum(a.reachR, b.reachR, c.reachR, d.reachR, s), reachL = Sum(a.reachL, b.reachL, c.reachL, d.reachL, s),
                yaw = Sum(a.yaw, b.yaw, c.yaw, d.yaw, s), lean = Sum(a.lean, b.lean, c.lean, d.lean, s), roll = Sum(a.roll, b.roll, c.roll, d.roll, s),
                look = Sum(a.look, b.look, c.look, d.look, s), mount = Sum(a.mount, b.mount, c.mount, d.mount, s),
                ready = Sum(a.ready, b.ready, c.ready, d.ready, s), orient = Sum(a.orient, b.orient, c.orient, d.orient, s),
                offset = Sum(a.offset, b.offset, c.offset, d.offset, s), path = Sum(a.path, b.path, c.path, d.path, s),
                euler = Sum(a.euler, b.euler, c.euler, d.euler, s), poleR = Sum(a.poleR, b.poleR, c.poleR, d.poleR, s),
                poleL = Sum(a.poleL, b.poleL, c.poleL, d.poleL, s),
            };

            private static float Sum(float a, float b, float c, float d, Vector4 s) => a * s.x + b * s.y + c * s.z + d * s.w;

            private static Vector3 Sum(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector4 s) => a * s.x + b * s.y + c * s.z + d * s.w;
        }

        /// <summary>
        /// What our look at the artist's path of a long gun adds, so that neither vest nor forearm is in its way. Angles are
        /// degrees about the player's axes, shifts metres.
        /// </summary>
        [Serializable]
        public struct LongGunWay
        {
            [Tooltip("Across the chest: pitch (muzzle down) and yaw (muzzle to the left), and between which shares of the way.")]
            public Vector3 Swing;

            public Vector3 SwingShift;
            public float SwingFrom, SwingTop, SwingTo;

            [Tooltip("Coming off the back, over by 0.6 of the way.")]
            public Vector3 Lift;

            public Vector3 LiftShift;
            public float LiftRoll;

            [Tooltip("How far the left hand is turned about the fore-end when it takes it, and more (or less) of it on the way.")]
            public float HandTurn, HandTurnMore;

            [Tooltip("In front of the chest the end of the stock stays this far ahead of the shoulders.")]
            public float StockAhead;

            [Tooltip("How much the left elbow goes to the side of the back of the hand, and a direction added to it.")]
            public float ElbowOut;

            public Vector3 Elbow;
        }

        [Serializable]
        public sealed class Moves
        {
            [Tooltip("The weapon's model asset id, e.g. weapon.ar_carbine.")]
            public string ModelId;

            public Key[] Draw = Array.Empty<Key>();
            public Key[] Holster = Array.Empty<Key>();

            [Tooltip("The end of the stock in the weapon's space: it stays in front of the ribs (long guns).")]
            public Vector3 Stock;

            [Tooltip("Crouched, a long gun is lifted this far on its way, metres.")]
            public float CrouchLift;

            [Tooltip("A long gun in the hands: the left hand sits further back than in the weapon's own numbers, where a stretched arm reaches it at every look angle. Not set = there.")]
            public bool HasSupport;

            public Vector3 SupportPosition, SupportEuler;
            public HandShape SupportShape;

            [Tooltip("Where this weapon is held for a reload, added to its reload pose, metres and degrees of roll.")]
            public Vector3 ServiceOffset;

            public float ServiceRoll;

            [Tooltip("From the action point to where the left hand pulls the charging handle, metres.")]
            public Vector3 LeverOffset;

            [Tooltip("The middle of the part the leading hand holds, in the weapon's space, and from there to its surface: once round, from +x over +y.")]
            public Vector3 GripMiddle;

            public float[] Girth = Array.Empty<float>();

            [Tooltip("The move starts and ends this share slower, and is faster in the middle. Its length is the server's.")]
            [Range(0f, 0.5f)] public float Ease;

            public LongGunWay Way;
        }

        public Moves[] Weapons = Array.Empty<Moves>();

        public static string IdOf(string characterId) => "moves." + characterId;

        /// <summary>The moves of a weapon model, or null.</summary>
        public Moves Find(string modelId)
        {
            foreach (var w in Weapons)
            {
                if (w.ModelId == modelId && w.Draw.Length > 1 && w.Holster.Length > 1)
                {
                    return w;
                }
            }

            return null;
        }

        /// <summary>
        /// The moment at <paramref name="t"/> (0..1) of a move, on a smooth curve (B-spline): straight lines between thirty keys
        /// a second would give the hands a jerk at each of them. <paramref name="ease"/>: the share of its speed it lacks at both ends.
        /// </summary>
        public static Key At(Key[] keys, float t, float ease = 0f)
        {
            var last = keys.Length - 1;
            t = Mathf.Clamp01(t);
            t -= ease * Mathf.Sin(2f * Mathf.PI * t) / (2f * Mathf.PI);
            var at = t * last;
            var i = Mathf.Min(last - 1, Mathf.FloorToInt(at));
            var x = at - i;
            var y = 1f - x;
            var s = new Vector4(y * y * y, 3f * x * x * x - 6f * x * x + 4f, 3f * y * y * y - 6f * y * y + 4f, x * x * x) / 6f;
            // Past the ends it goes on in a straight line: first and last key are met exactly.
            if (i == 0)
            {
                s.y += 2f * s.x;
                s.z -= s.x;
                s.x = 0f;
            }

            if (i == last - 1)
            {
                s.z += 2f * s.w;
                s.y -= s.w;
                s.w = 0f;
            }

            return Key.Mix(keys[Mathf.Max(0, i - 1)], keys[i], keys[i + 1], keys[Mathf.Min(last, i + 2)], s);
        }
    }
}
