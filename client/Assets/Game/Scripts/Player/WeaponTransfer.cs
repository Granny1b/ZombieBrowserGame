using Game.Weapons;
using UnityEngine;
using Key = Game.Player.TransferSet.Key;

namespace Game.Player
{
    /// <summary>
    /// A weapon on its way between the body and the hands (ADR 028), after the artist's reference (HUNTER_SWITCH): the back
    /// turns to it, the weapon follows its path, one hand leads and the other joins. The path ends in the hold the pose model
    /// gives, so drawing runs into standing, aiming or sprinting without a seam. In LateUpdate, after the Animator. No
    /// allocation after the constructor.
    /// </summary>
    public sealed class WeaponTransfer
    {
        /// <summary>What the pose model would do with the weapon now, and with what.</summary>
        public struct Hold
        {
            public WeaponVisualDefinition.Entry Entry;
            public Vector3 Position; // world
            public Quaternion Rotation;
            public float Crouch;

            /// <summary>1 = in this hold the left hand is as far back on a long gun as the way ends (<see cref="WeaponHandling"/>).</summary>
            public float SupportBack;
        }

        private const float PistolTilt = 25f, AxeTurn = 240f; // degrees
        private const float AxeSlide = 0.1f; // metres up the handle, where the hand takes it on the back
        private const float ReachArc = 0.12f; // metres the leading hand swings out on its way to the weapon
        private const float OffTheSurface = 0.012f, OpenWhileTurning = 0.8f; // a hand that turns on the weapon is not clenched

        private readonly Transform[] _back; // spine, chest, upper chest, neck, head
        private readonly Quaternion _chestRest;
        private readonly ArmIk _right, _left;
        private Vector3 _toRight, _toLeft; // where the palms go, body space
        private Quaternion _palmRight, _palmLeft;
        private Vector3 _gripRight, _gripLeft; // the same on the weapon, in its space
        private Quaternion _gripRightTurn, _gripLeftTurn;
        private bool _holdsRight, _holdsLeft;
        private HandShape _shapeLeft;
        private TransferSet.LongGunWay _way;

        private WeaponTransfer(Animator animator, ArmIk right, ArmIk left, Transform[] back)
        {
            _right = right;
            _left = left;
            _back = back;
            _chestRest = Quaternion.Inverse(animator.transform.rotation) * back[2].rotation;
        }

        /// <summary>For a character in its rest pose; null when its back has not all the joints.</summary>
        public static WeaponTransfer Create(Animator animator, ArmIk right, ArmIk left)
        {
            var back = new[]
            {
                animator.GetBoneTransform(HumanBodyBones.Spine), animator.GetBoneTransform(HumanBodyBones.Chest),
                animator.GetBoneTransform(HumanBodyBones.UpperChest), animator.GetBoneTransform(HumanBodyBones.Neck),
                animator.GetBoneTransform(HumanBodyBones.Head),
            };
            return System.Array.IndexOf(back, null) >= 0 ? null : new WeaponTransfer(animator, right, left, back);
        }

        /// <summary>The same back and arms, for what the hands do with the weapon.</summary>
        public WeaponHandling Handling(Animator animator) => new WeaponHandling(animator, _right, _left, _back);

        /// <summary>Whether a hand is on the weapon now, and where in the weapon's space: it turns and slides into the fitted grip.</summary>
        public bool Holds(bool left, out Vector3 position, out Quaternion rotation)
        {
            (position, rotation) = left ? (_gripLeft, _gripLeftTurn) : (_gripRight, _gripRightTurn);
            return left ? _holdsLeft : _holdsRight;
        }

        /// <summary>
        /// The back turns to the weapon. <paramref name="turned"/> is what the hold's own stance turns it already
        /// (degrees), <paramref name="ready"/> the share of that stance.
        /// </summary>
        public void Turn(in Key k, float crouch, Quaternion body, float turned, float ready)
        {
            var up = Vector3.Slerp(Vector3.up, _back[2].rotation * Quaternion.Inverse(_chestRest) * Vector3.up, crouch * 0.85f);
            var turn = Quaternion.AngleAxis(k.yaw - turned, up);
            var lean = k.lean * (1f - 0.65f * crouch) - crouch * 16f * Rise(0.05f, 0.82f, k.progress) * (1f - ready);
            var all = turn * (body * Quaternion.Euler(lean, 0f, k.roll) * Quaternion.Inverse(body));
            var head = _back[4].rotation;
            for (var i = 0; i < 3; i++)
            {
                _back[i].rotation = Quaternion.Slerp(Quaternion.identity, all, i == 0 ? 0.33f : i == 1 ? 0.38f : 0.29f) * _back[i].rotation;
            }

            _back[3].rotation = Quaternion.Slerp(Quaternion.identity, Quaternion.Inverse(all), 0.48f) * _back[3].rotation;
            _back[4].rotation = body * Quaternion.Euler(k.look * 4f, (k.yaw - turned) * 0.2f, 0f) * Quaternion.Inverse(body) * head; // the eyes stay ahead
        }

        /// <summary>Where the weapon is now, and where the hands go on it.</summary>
        public void Place(in Key k, in Hold hold, TransferSet.Moves moves, Transform mount, Vector3 feet, Quaternion body,
            out Vector3 position, out Quaternion rotation)
        {
            var e = hold.Entry;
            var way = _way = moves.Way;
            var crouch = hold.Crouch;
            var inverse = Quaternion.Inverse(body);
            var right = inverse * (_right.Shoulder.position - feet);
            var left = inverse * (_left.Shoulder.position - feet);
            var middle = (right + left) * 0.5f;
            var mountTurn = inverse * mount.rotation;
            var pass = middle + k.path;
            var stow = inverse * (mount.position - feet) + mountTurn * k.offset;
            var pistol = e.Hold == WeaponHold.Pistol;
            var axe = e.Hold == WeaponHold.TwoHandedMelee;
            var loose = 1f - k.ready; // everything that keeps it clear of the body ends in the hold
            if (pistol && crouch > 0f)
            {
                stow += new Vector3(0.164f, 0.058f, 0.13f) * (Rise(0f, 0.35f, k.progress) * crouch);
                pass += new Vector3(0.035f, 0f, -0.076f) * crouch;
            }

            var p = Vector3.Lerp(Vector3.Lerp(pass, stow, k.mount), inverse * (hold.Position - feet), k.ready);
            var turn = Quaternion.Slerp(Quaternion.Slerp(Quaternion.Euler(k.euler), mountTurn, k.orient), inverse * hold.Rotation, k.ready);
            if (pistol)
            {
                // Out of the holster the barrel comes up before the hand does: else the wrist has to bend further than it can.
                turn *= Quaternion.AngleAxis(-PistolTilt * Rise(0.1f, 0.22f, k.progress) * (1f - Rise(0.42f, 0.66f, k.progress)), Vector3.right);
            }

            else if (!axe)
            {
                // Off the back its rear hangs beside the forearm, not through it; then it crosses the chest with the muzzle low
                // to the left, and comes up to the shoulder from there.
                var early = Bump(0.02f, 0.25f, 0.6f, k.progress);
                var swing = Bump(way.SwingFrom, way.SwingTop, way.SwingTo, k.progress);
                turn = Quaternion.Euler(way.Swing * swing + way.Lift * early) * turn * Quaternion.Euler(0f, 0f, way.LiftRoll * early);
                p += way.SwingShift * swing + way.LiftShift * early;
            }

            var (onRight, onRightTurn) = (e.GripPosition, Quaternion.Euler(e.GripEuler));
            var (onLeft, onLeftTurn) = (e.SupportHandPosition, Quaternion.Euler(e.SupportHandEuler));
            _shapeLeft = e.SupportShape;
            var settled = 0f;
            if (axe)
            {
                // Behind the shoulder the hand takes the handle from the other side, a little higher.
                Around(ref onRight, ref onRightTurn, moves, AxeTurn * (1f - Rise(0f, 0.85f, k.progress)));
                onRight += Vector3.forward * (AxeSlide * (1f - Rise(0.2f, 0.42f, k.progress)));
            }
            else if (!pistol)
            {
                // The place on the fore-end moves to where the hand ends up in the hold.
                if (moves.HasSupport)
                {
                    settled = Rise(0.36f, 0.71f, k.progress) * hold.SupportBack;
                    onLeft = Vector3.Lerp(onLeft, moves.SupportPosition, settled);
                    onLeftTurn = Quaternion.Slerp(onLeftTurn, Quaternion.Euler(moves.SupportEuler), settled);
                    _shapeLeft = HandShape.Lerp(e.SupportShape, moves.SupportShape, settled);
                }

                // From the side, and under the fore-end as the barrel comes round.
                Around(ref onLeft, ref onLeftTurn, moves, way.HandTurn * (1f - Rise(0.5f, 0.85f, k.progress)) + way.HandTurnMore * Bump(0.08f, 0.4f, 0.85f, k.progress));
            }

            _palmRight = turn * onRightTurn;
            _palmLeft = turn * onLeftTurn;
            var gripRight = turn * onRight;
            var gripLeft = turn * onLeft;
            if (pistol && crouch > 0f)
            {
                // Deep down the thigh lies flat: the wrist goes round the raised knee and stays below the shoulder.
                var phase = Bump(0f, 0.35f, 0.715f, k.progress) * crouch;
                var wrist = _right.Wrist(p + gripRight, _palmRight) - right;
                p.x += Mathf.Max(0f, 0.122f - wrist.x) * phase;
                p.y -= Mathf.Max(0f, wrist.y + 0.214f) * phase;
                p.z += Mathf.Max(0f, -0.183f - wrist.z) * phase;
            }
            else if (axe)
            {
                p.x += 0.164f * Bump(0f, 0.213f, 0.6f, k.progress);
                p += new Vector3(0.074f, -0.024f, 0.043f) * (Rise(0.53f, 0.93f, k.progress) * loose);
            }
            else if (!pistol)
            {
                p.x -= 0.21f * Bump(0f, 0.234f, 0.59f, k.progress);

                // The left hand slides towards the receiver while the stock clears the ribs.
                var across = Bump(0.29f, 0.695f, 0.98f, k.progress);
                var room = Rise(0.36f, 0.71f, k.progress) * loose;
                gripLeft -= turn * Vector3.forward * (across * 0.163f * (1f - 0.8f * settled)); // where it settles is already further back
                p.y += Bump(0.13f, 0.46f, 0.68f, k.progress) * moves.CrouchLift * crouch;
                // In front of the chest the stock stays clear of it, a vest included; at the sides it may go back.
                var stock = p + turn * moves.Stock - middle;
                var front = (1f - Rise(0.08f, 0.26f, Mathf.Abs(stock.x))) * Rise(0.2f, 0.45f, k.progress) * Rise(0f, 0.3f, loose);
                p.z += Over(way.StockAhead - stock.z, 0.08f) * front;
                p.y -= 0.142f * across;
                p += new Vector3(0.027f, -0.008f, 0.097f) * room;
            }

            var held = Rise(0.02f, 0.27f, k.progress);
            for (var i = 0; i < 3; i++)
            {
                p = Within(_left, p, gripLeft, _palmLeft, left, e.HasSupportHand ? Rise(0.51f, 0.98f, k.contactL) * held : 0f);
                p = Within(_right, p, gripRight, _palmRight, right, Rise(0.51f, 0.98f, k.contactR) * held);
            }

            _toRight = p + gripRight;
            _toLeft = p + gripLeft;
            var unturn = Quaternion.Inverse(turn);
            (_gripRight, _gripRightTurn) = (unturn * gripRight, onRightTurn);
            (_gripLeft, _gripLeftTurn) = (unturn * gripLeft, onLeftTurn);
            _holdsRight = k.contactR >= 0.999f && k.reachR >= 0.999f && k.closeR >= 0.999f;
            _holdsLeft = e.HasSupportHand && k.contactL >= 0.999f && k.reachL >= 0.999f && k.closeL >= 0.999f;
            position = feet + body * p;
            rotation = body * turn;
        }

        /// <summary>Both arms to where <see cref="Place"/> wants the hands; each belongs to the body's clip as far as it does not reach yet.</summary>
        public void Arms(in Key k, in WeaponVisualDefinition.Entry e, Vector3 feet, Quaternion body)
        {
            var rightLeads = e.Hold == WeaponHold.Pistol || e.Hold == WeaponHold.TwoHandedMelee;
            var pistol = e.Hold == WeaponHold.Pistol;
            Arm(_right, 1f, rightLeads, pistol, k.progress, k.reachR, k.closeR, k.poleR, _toRight, _palmRight, Quaternion.Euler(e.GripEuler), e.GripShape, feet, body);
            if (e.HasSupportHand)
            {
                Arm(_left, -1f, !rightLeads, pistol, k.progress, k.reachL, k.closeL, k.poleL, _toLeft, _palmLeft, Quaternion.Euler(e.SupportHandEuler), _shapeLeft, feet, body);
            }
        }

        /// <summary>For the axe on the back: the upper arm hangs, the forearm goes back to it.</summary>
        private static Vector3 Behind(float progress)
        {
            var hangs = Vector3.Lerp(new Vector3(0.15f, -0.8f, 0.55f), new Vector3(-0.5f, -0.8f, 0f), Rise(0.05f, 0.4f, progress));
            return Vector3.Slerp(hangs, new Vector3(0.3f, -0.7f, -0.65f), Rise(0.42f, 0.65f, progress));
        }

        private void Arm(ArmIk arm, float side, bool leads, bool pistol, float progress, float reach, float close, Vector3 pole, Vector3 to,
            Quaternion palm, Quaternion waitPalm, in HandShape shape, Vector3 feet, Quaternion body)
        {
            if (reach <= 0f)
            {
                return;
            }

            var joinsPistol = pistol && side < 0f;
            if (!leads)
            {
                // The other hand waits in front of the chest until the weapon comes by.
                var middle = Quaternion.Inverse(body) * ((_right.Shoulder.position + _left.Shoulder.position) * 0.5f - feet);
                var wait = middle + new Vector3(0.135f * side, -0.255f, 0.293f) + (joinsPistol ? new Vector3(-0.04f, 0.04f, 0.098f) : Vector3.zero);
                var enter = Rise(0.28f, 1f, reach);
                to = Vector3.Lerp(wait, to, enter) + (joinsPistol ? new Vector3(-0.03f, 0.025f, 0.105f) * Bump(0.22f, 0.7f, 1f, reach) : Vector3.zero);
                palm = Quaternion.Slerp(waitPalm, palm, enter);
            }

            var clip = arm.Read();
            arm.Pushed = 0f;
            arm.Loose = 0f;
            if (leads && !pistol && reach < 1f)
            {
                // Straight there, a little outside: a mix of arm poses would swing it round behind the back.
                var back = Quaternion.Inverse(body);
                to = Vector3.Lerp(back * (arm.PalmPosition - feet), to, reach) + new Vector3(ReachArc * side * reach * (1f - reach) * 4f, 0f, 0f);
                palm = Quaternion.Slerp(back * arm.PalmRotation, palm, reach);
            }

            var axis = (feet + body * arm.Wrist(to, palm) - arm.Shoulder.position).normalized;
            axis = Quaternion.Inverse(body) * axis;
            var guide = joinsPistol ? Vector3.Lerp(pole, new Vector3(-1.25f, -0.58f, 0.44f), Bump(0.06f, 0.74f, 1f, reach))
                : pistol ? new Vector3(1.67f, -0.1f, -0.68f)
                : side > 0f && leads ? Behind(progress)
                : !leads ? pole
                : Vector3.Cross(new Vector3(1f, -0.75f, 0.06f), axis) + Vector3.ProjectOnPlane(new Vector3(-0.59f, 0f, 0f), axis);
            if (leads && side < 0f)
            {
                // The elbow on the side of the back of the hand: else the forearm lies in the weapon.
                guide = guide.normalized + palm * Vector3.up * (_way.ElbowOut * (1f - Rise(0.5f, 0.85f, progress))) + _way.Elbow;
            }

            arm.Solve(feet + body * to, body * palm, body * guide, 1f); // the artist's elbow, as far as a wrist and a forearm can turn
            if (reach < 1f)
            {
                arm.Write(ArmIk.Joints.Mix(clip, arm.Read(), leads && !pistol ? Rise(0f, 0.5f, reach) : reach));
            }

            if (leads && !pistol)
            {
                close *= Mathf.Lerp(OpenWhileTurning, 1f, Rise(0.5f, 0.9f, progress)); // turning on the weapon, not clenched
            }

            arm.Shape(HandShape.Lerp(HandShape.Relaxed, shape, close), reach);
        }

        /// <summary>The leading hand turned about the part it holds, the palm still against it.</summary>
        private static void Around(ref Vector3 position, ref Quaternion rotation, TransferSet.Moves moves, float degrees)
        {
            if (moves.Girth.Length == 0)
            {
                return;
            }

            var from = position - moves.GripMiddle;
            var angle = Mathf.Atan2(from.y, from.x) * Mathf.Rad2Deg;
            var away = Mathf.Sqrt(from.x * from.x + from.y * from.y) + Girth(moves.Girth, angle + degrees) - Girth(moves.Girth, angle);
            var to = (angle + degrees) * Mathf.Deg2Rad;
            away += OffTheSurface * Mathf.Min(1f, Mathf.Abs(degrees) / 60f);
            position = new Vector3(moves.GripMiddle.x + Mathf.Cos(to) * away, moves.GripMiddle.y + Mathf.Sin(to) * away, position.z);
            rotation = Quaternion.AngleAxis(degrees, Vector3.forward) * rotation;
        }

        private static float Girth(float[] girth, float degrees)
        {
            var at = Mathf.Repeat(degrees / 360f, 1f) * girth.Length;
            var i = Mathf.FloorToInt(at) % girth.Length;
            return Mathf.Lerp(girth[i], girth[(i + 1) % girth.Length], Mathf.SmoothStep(0f, 1f, at - Mathf.Floor(at)));
        }

        /// <summary>max(0, x), rounded over <paramref name="soft"/> to both sides.</summary>
        private static float Over(float x, float soft) => x <= -soft ? 0f : x >= soft ? x : (x + soft) * (x + soft) / (4f * soft);

        /// <summary>The weapon comes closer when a hand on it would be out of reach.</summary>
        private static Vector3 Within(ArmIk arm, Vector3 p, Vector3 grip, Quaternion palm, Vector3 shoulder, float weight)
        {
            var to = arm.Wrist(p + grip, palm) - shoulder;
            return p - to.normalized * (Over(to.magnitude - arm.Reach + 0.004f, 0.03f) * weight);
        }

        private static float Rise(float from, float to, float t)
        {
            t = to > from ? Mathf.Clamp01((t - from) / (to - from)) : t >= to ? 1f : 0f;
            return t * t * (3f - 2f * t);
        }

        private static float Bump(float from, float top, float to, float t) => Rise(from, top, t) * (1f - Rise(top, to, t));
    }
}
