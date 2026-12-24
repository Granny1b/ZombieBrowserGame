using Game.Weapons;
using UnityEngine;

namespace Game.Player
{
    /// <summary>What <see cref="WeaponHandling"/> needs to know of a frame.</summary>
    public struct HandlingInput
    {
        /// <summary>0 = at the ready, 1 = aimed.</summary>
        public float Aim;

        public float Crouch;

        /// <summary>The look, degrees, positive up.</summary>
        public float Pitch;

        /// <summary>0..1 through a breath.</summary>
        public float Breath;

        /// <summary>Seconds since the last shot, and between two at the fastest rate.</summary>
        public float SinceShot, ShotInterval;

        public ReloadPart Reload;

        /// <summary>0..1 through that part of the reload.</summary>
        public float Progress;

        public bool MagazineEmpty;

        /// <summary>0 = in the hold, 1 = carried in a sprint: the left hand goes to where the carry has it.</summary>
        public float Carry;

        /// <summary>0 = held, 1 = folded in front of a wall.</summary>
        public float Fold;

        /// <summary>0..1 through looking the weapon over, and how much of it is shown: it may be left at any moment.</summary>
        public float Inspect, InspectWeight;

        /// <summary>-1..1: how the steps move the weapon, to the right and up.</summary>
        public Vector2 Sway;

        /// <summary>0..1: an axe carried low in a sprint, in this pose and not the pose model's.</summary>
        public float Run;
    }

    public enum ReloadPart : byte
    {
        None = 0,
        Tactical = 1,
        Empty = 2,
        ShellStart = 3,
        ShellRound = 4,
        ShellEnd = 5,
    }

    /// <summary>
    /// A weapon held, aimed, fired and reloaded by the Hunter (ADR 028), after the artist's reference (HUNTER_PITCH): from the
    /// back to the fingers one pose, at any look angle, standing and crouched. Every time in it is a share of what the server
    /// gives, so nothing here decides anything. In LateUpdate on a fresh pose of the Animator: <see cref="Turn"/>,
    /// <see cref="Place"/>, then <see cref="Arms"/>. No allocation after the constructor. How hard a weapon kicks, sways and is
    /// folded is its <see cref="WeaponFeel"/> (ADR 046, after HUNTER_HANDLING); without one it kicks by its entry's numbers.
    /// </summary>
    public sealed class WeaponHandling
    {
        private readonly Transform[] _back; // spine, chest, upper chest, neck, head
        private readonly Quaternion _chestRest;
        private readonly ArmIk _right, _left;

        // The frame, set by Turn.
        private WeaponVisualDefinition.Entry _e;
        private WeaponVisualDefinition.HoldProfile _hold;
        private WeaponVisualDefinition.HoldPose _reload;
        private TransferSet.Moves _moves;
        private bool _pistol, _revolver, _axe, _pump, _bolt, _long;
        private float _low, _aim, _breath, _r, _t, _wanted, _angle, _up, _down, _kick, _settle, _work, _handle, _open, _rack, _pitch, _seat, _yaw;
        private float _carry, _turnSeconds = 1f;
        private const float Chambers = 7f;
        private ReloadPart _part;

        // The feel: what a shot does to the chest and its swing back, and what a wall, a look at the weapon and the steps do.
        private WeaponFeel _feel;
        private bool _feels;
        private float _calm, _rise, _push, _impact, _swing, _fold, _check, _flip, _air;
        private Vector2 _sway;
        private float _run;

        // The next shot before the last kick is over: each of the three goes on from what was shown.
        private Vector3 _kicked, _kickedFrom;
        private float _lastSince = 100f;

        // Set by Place, for the arms.
        private Vector3 _toRight, _toLeft;
        private float _looseLeft;
        private Quaternion _palmRight, _palmLeft;
        private HandShape _shapeRight, _shapeLeft;

        /// <summary>The share of a look up or down the arms leave out at the hip.</summary>
        private const float ArmsStay = 0.22f;

        public WeaponHandling(Animator animator, ArmIk right, ArmIk left, Transform[] back)
        {
            _right = right;
            _left = left;
            _back = back;
            _chestRest = Quaternion.Inverse(animator.transform.rotation) * back[2].rotation;
        }

        /// <summary>The part of a reload posed now.</summary>
        public ReloadPart Part => _part;

        /// <summary>Whether a hand is at its place on the weapon, not at the bolt, the magazine or the pouch.</summary>
        public bool HoldsRight { get; private set; }

        public bool HoldsLeft { get; private set; }

        /// <summary>Where the left hand is turned to, in the weapon's space.</summary>
        public Quaternion LeftTurn => _palmLeft;

        /// <summary>Degrees the back is turned to the right for this hold now.</summary>
        public float Yaw => _yaw;

        /// <summary>Where the left hand goes, in the weapon's space.</summary>
        public Vector3 LeftPalm => _toLeft;

        /// <summary>The back, neck and head, by <paramref name="weight"/> over what they do now.</summary>
        public void Turn(in WeaponVisualDefinition.Entry entry, WeaponVisualDefinition.HoldProfile hold, TransferSet.Moves moves,
            in HandlingInput input, float weight, Quaternion body, in WeaponFeel feel = default)
        {
            _e = entry;
            _hold = hold;
            _moves = moves;
            _reload = entry.OwnPoses ? entry.OwnReload : hold.Reload;
            _pistol = entry.Hold == WeaponHold.Pistol;
            _revolver = _pistol && entry.ReloadMotion == WeaponReloadMotion.SwingOut;
            _axe = entry.Hold == WeaponHold.TwoHandedMelee;
            _pump = entry.Cycle == WeaponCycle.Lever;
            _bolt = entry.Cycle == WeaponCycle.Bolt;
            _long = !_pistol && !_axe;
            _part = input.Reload;
            _t = Mathf.Clamp01(input.Progress);
            _low = Mathf.Clamp01(input.Crouch);
            _carry = Mathf.Clamp01(input.Carry);
            var empty = _part == ReloadPart.Empty;
            var whole = empty || _part == ReloadPart.Tactical;
            _r = _part == ReloadPart.ShellStart ? Rise(0f, 0.83f, _t) : _part == ReloadPart.ShellRound ? 1f
                : _part == ReloadPart.ShellEnd ? 1f - Rise(0.21f, 1f, _t)
                : whole ? Span(0f, _pistol ? 0.174f : 0.14f, _pistol ? 0.806f : 0.825f, 1f, _t) : 0f;
            _feel = feel;
            _feels = feel.SettleSeconds > 0f;
            _fold = _feels ? Mathf.Clamp01(input.Fold) * (1f - _r) : 0f;
            var looks = _feels ? Mathf.Clamp01(input.InspectWeight) * (1f - _r) * (1f - _fold) : 0f;
            _check = looks * Span(0f, 0.27f, 0.735f, 1f, input.Inspect);
            _flip = looks * Bump(0.23f, 0.51f, 0.82f, input.Inspect);
            var held = 1f - Mathf.Max(_fold, _check); // the rest neither aims nor follows the look
            _aim = Mathf.Clamp01(input.Aim) * (1f - _r) * held;
            _breath = Mathf.Sin(2f * Mathf.PI * input.Breath) * _aim * (1f - _r);
            _wanted = Mathf.Clamp(input.Pitch, -70f, 60f);
            // From the hip the arms do not follow all the way: the stock would go into the upper arm, a pistol into the belly.
            _angle = _wanted * (_axe ? 0.6f : 1f - ArmsStay * (1f - _aim)) * (1f - _r) * held;
            _run = _feels ? Mathf.Clamp01(input.Run) * (1f - _r) : 0f;
            _aim *= 1f - _run;
            _angle = Mathf.Lerp(_angle, -26f, _run);
            _down = Rise(0f, 70f, -_angle);
            _up = Rise(0f, 60f, _angle);
            _calm = _feels ? 1f - _low * feel.CrouchBrace : 1f;
            Shot(input, whole, empty, held);
            var free = _feels ? held * (1f - _work) * (1f - Rise(0f, 0.4f, input.Carry)) : 0f; // a hand on its way has enough to do
            _sway = input.Sway * (free * (1f - 0.5f * _low));
            _air = Mathf.Sin(2f * Mathf.PI * input.Breath) * free;

            var transfer = empty ? 0.535f : 0.682f;
            _seat = _part == ReloadPart.ShellRound ? Bump(0.32f, 0.465f, 0.61f, _t)
                : whole ? Bump(transfer - 0.028f, transfer + 0.008f, transfer + 0.062f, _t) : 0f;
            var hip = 1f - _aim;
            _pitch = _kick * _rise * (1f + 0.13f * hip) - _settle * (_pistol ? 1.7f : 0.57f);
            _yaw = Mathf.Lerp(Mathf.Lerp(_hold.Ready.TorsoYaw, _hold.Aim.TorsoYaw, _aim), _reload.TorsoYaw, _r) + _kick * 1.1f;
            if (weight <= 0f)
            {
                return;
            }

            var lean = (_axe ? 2f : 3f) * _aim + _breath * 0.36f - _kick * 2.7f + 1.6f * _r;
            var roll = (_long ? 2f : -1f) * _aim + 1.3f * _r;
            var inverse = Quaternion.Inverse(body);
            var gaze = _back[4].rotation;
            var recoil = _impact - 0.18f * _swing;
            if (_feels)
            {
                _back[0].rotation = Quaternion.AngleAxis(-19f * _fold * _low * weight, body * Vector3.right) * _back[0].rotation;
                _back[1].rotation = body * Quaternion.Euler((new Vector3((_axe ? 1f : -1f) * _feel.ChestPitch, _feel.ChestTwist, 0f) * recoil
                    + new Vector3(0.43f * _sway.y, 0.79f * _sway.x, 2.7f * _check - 0.66f * _sway.x)) * weight) * inverse * _back[1].rotation;
                _back[3].rotation = Quaternion.AngleAxis(3f * _check * weight, body * Vector3.right) * _back[3].rotation;
                gaze = body * Quaternion.Euler((new Vector3(12f, -8f, -4f) * _check + new Vector3(4f * _fold + 0.52f * _impact, 0f, 0f)) * weight) * inverse * gaze;
            }

            var up = Vector3.Slerp(Vector3.up, _back[2].rotation * Quaternion.Inverse(_chestRest) * Vector3.up, _low * 0.85f);
            var motion = body * Quaternion.Euler(-_angle * (0.24f - 0.115f * _low + 0.106f * _up * _low), 0f, 0f) * inverse
                * Quaternion.AngleAxis(_yaw, up) * body * Quaternion.Euler(lean * (1f - 0.65f * _low) - 16f * _low, 0f, roll) * inverse;
            for (var i = 0; i < 3; i++)
            {
                _back[i].rotation = Quaternion.Slerp(Quaternion.identity, motion, (i == 0 ? 0.33f : i == 1 ? 0.38f : 0.29f) * weight) * _back[i].rotation;
            }

            _back[3].rotation = Quaternion.Slerp(Quaternion.identity, Quaternion.Inverse(motion), 0.48f * weight) * _back[3].rotation;

            // Crouched he looks over the collar: the neck comes forward as the chin lifts.
            _back[3].rotation = body * Quaternion.Euler((_axe ? 30f : 27f) * _low * Rise(0f, 51f, _wanted) * (1f - _r) * weight, 0f, 0f) * inverse * _back[3].rotation;
            var eyes = body * Quaternion.Euler(10f * _r - 1.6f * _kick - 12f * _low * _aim - _wanted * (0.63f - 0.06f * _low) * (1f - _r),
                _yaw * (0.2f - 0.19f * _aim) - 6f * _r, (_long ? 12f : 0f) * _aim + 3f * _r) * inverse * gaze;
            _back[4].rotation = Quaternion.Slerp(_back[4].rotation, eyes, weight);
        }

        /// <summary>The kick, the slide, and the bolt or handle the right hand works.</summary>
        private void Shot(in HandlingInput input, bool whole, bool empty, float held)
        {
            var since = input.SinceShot;
            if (since < _lastSince)
            {
                _kickedFrom = _kicked;
            }

            _lastSince = since;
            _turnSeconds = Mathf.Max(0.05f, input.ShotInterval);
            var decay = _revolver ? 0.286f : _pistol ? 0.146f : _pump ? 0.39f : _bolt ? 0.445f : input.ShotInterval;
            _kicked = new Vector3(_axe ? 0f : Bump(0f, _long && !_pump && !_bolt ? 0.031f : 0.048f, decay, since), 0f, 0f);
            if (_feels)
            {
                var settle = _feel.SettleSeconds;
                _kicked.y = Bump(0f, 0.041f, settle, since);
                _kicked.z = Bump(settle * 0.38f, settle * 0.82f, settle * 1.35f, since);
            }

            _kicked = Vector3.Max(_kicked, _kickedFrom * (1f - Rise(0f, 0.05f, since))); // never more than one whole kick
            _kick = _kicked.x;
            _impact = _kicked.y * _calm * held;
            _swing = _kicked.z * _calm * held;
            _rise = _feels ? _feel.KickPitch * _calm : _e.KickPitch;
            _push = _feels ? _feel.KickBack * _calm * (_bolt ? 1f - 0.65f * _aim : _long ? 1f - 0.3f * _aim : 1f) // the stock stays out of a vest
                : _e.KickBack * (_bolt ? 0.35f : 1f - 0.3f * (1f - _aim));
            _settle = _axe ? 0f : Bump(decay * 0.46f, decay * 0.78f, decay, since);
            var cycle = _pump || _bolt ? Mathf.Clamp01((since - 0.12f) / Mathf.Clamp(input.ShotInterval - 0.25f, 0.25f, 0.8f)) : 0f;
            _work = Span(0f, 0.24f, 0.78f, 1f, cycle);
            _handle = Span(0.2f, 0.475f, 0.53f, 0.78f, cycle);
            if (_bolt && whole)
            {
                _work = Span(0.012f, 0.067f, 0.14f, 0.208f, _t) + Span(0.795f, 0.866f, 0.948f, 0.995f, _t);
                _handle = Span(0.065f, 0.133f, 0.871f, 0.945f, _t);
            }
            else if (_part == ReloadPart.ShellEnd)
            {
                _work = Span(0.02f, 0.23f, 0.66f, 0.87f, _t);
                _handle = Span(0.2f, 0.37f, 0.46f, 0.68f, _t);
            }

            _open = _revolver && whole ? Span(0.055f, 0.18f, 0.705f, 0.814f, _t) : 0f;
            _rack = empty ? _pistol ? 1f - Rise(0.766f, 0.808f, _t) : Span(0.674f, 0.75f, 0.79f, 0.836f, _t)
                : _pistol && input.MagazineEmpty ? 1f : Bump(0f, 0.031f, Mathf.Min(0.095f, decay), since);
        }

        /// <summary>
        /// Where the weapon is, world, after the back turned; and what its parts do, in <paramref name="pose"/>.
        /// <paramref name="boltRest"/> is where the handle turns, in the weapon's space.
        /// </summary>
        public void Place(Vector3 feet, Quaternion body, Vector3 boltRest, ref WeaponPose pose, out Vector3 position, out Quaternion rotation)
        {
            var inverse = Quaternion.Inverse(body);
            var shoulder = inverse * (_right.Shoulder.position - feet);
            var other = inverse * (_left.Shoulder.position - feet);
            var middle = (shoulder + other) * 0.5f;
            var ready = shoulder + _hold.Ready.Position + _e.HoldOffset;
            var sight = shoulder + _hold.Aim.Position + _e.AdsOffset;
            Vector3 readyTurn = _hold.Ready.Euler, sightTurn = _hold.Aim.Euler;
            if (_feels)
            {
                Feel(ref ready, ref readyTurn, ref sight, ref sightTurn);
            }

            var service = shoulder + _reload.Position + _moves.ServiceOffset + new Vector3(0f, -_low * 0.034f, _low * 0.054f);
            var brow = inverse * (_back[4].TransformPoint(new Vector3(0f, 0.11f, 0.014f)) - feet);
            if (_axe)
            {
                ready += new Vector3(0.05f, -0.024f, 0.03f);
                sight = shoulder + new Vector3(0.092f, 0.008f, 0.425f);
                sight.x = Mathf.Max(sight.x, brow.x + 0.213f);
                sight.z += 0.057f;
            }
            else if (_pistol)
            {
                ready.z += _low * 0.039f;
                sight += new Vector3(0.022f, 0.015f - 0.029f * _low, 0.015f + 0.018f * _low);
                service += new Vector3(-0.06f, -0.027f, 0.032f);
            }
            else
            {
                ready += new Vector3(0.027f, -0.008f - 0.122f * _low, 0.116f + 0.039f * _low);
                sight += new Vector3(0.075f, 0.007f - 0.055f * _low, (_bolt ? 0.094f : _pump ? 0.016f : 0.054f) + _low * 0.012f);
                sight.x = Mathf.Max(sight.x, brow.x + (_pump ? 0.151f : 0.185f)); // the stock beside the hat, not in it
                sight.y = Mathf.Min(sight.y, brow.y - (_pump ? 0.151f : 0.177f));
                sight += new Vector3(0.01f * _impact, 0f, 0.024f); // a kick has the stock out of the vest, not in it
                service += new Vector3(0.085f, -0.047f, 0.09f);
            }

            var p = Vector3.Lerp(Vector3.Lerp(ready, sight, _aim), service, _r);
            var angles = Vector3.Lerp(Vector3.Lerp(readyTurn, sightTurn, _aim), _reload.Euler, _r);
            var hip = 1f - _aim;
            var fireWork = _r > 0f ? 0f : _work; // a bolt worked between two shots tips the gun
            p += new Vector3(_kick * (_revolver ? 0.013f : 0.004f), 0.005f * _breath + _seat * 0.016f + (_bolt ? 0.04f : 0.012f) * _kick - 0.03f * fireWork,
                -_kick * _push + 0.012f * fireWork);
            angles += new Vector3(-_pitch + _breath * 0.19f + _seat * 1.7f + 6f * fireWork, _kick * (_revolver ? 2.16f : 0.49f),
                _kick * (_revolver ? 4.6f : 1.034f) + _r * _moves.ServiceRoll);
            p += new Vector3(0.016f * fireWork, 0.026f * _kick, -0.01f * _kick + (_long ? 0.03f : 0f) * fireWork) * hip;
            angles.z += _kick * (_pistol ? 2.9f : 1.55f) * hip;

            // The fore-end goes round the shoulder, and at steep angles away from the chest.
            var centre = shoulder + new Vector3(0f, _long ? -0.015f : 0f, _long ? 0.132f : 0.056f);
            var orbit = (_axe ? 0.54f : _long ? 0.85f : 0.94f) * Mathf.Lerp(0.72f, 1f, _aim);
            p = centre + Quaternion.Euler(-_angle * orbit, 0f, 0f) * (p - centre);
            if (_long)
            {
                // Looking down the gun comes lower and closer than in the artist's pose: further out the right forearm would
                // have to roll past what it can. From the hip up it goes higher, so the stock clears the upper arm.
                p += new Vector3(0f, 0.12f, -0.08f) * (_up * hip);
                p += new Vector3(0.044f * _up + (_bolt ? 0.05f : 0.045f) * _down, 0.053f * _up + Mathf.Lerp(_bolt ? -0.07f : -0.1f, 0.157f, _low) * _down,
                    0.094f * _up + Mathf.Lerp(_bolt ? 0.04f : -0.07f, 0.145f, _low) * _down + (_bolt ? 0.084f : 0f) * _low * _down);
                p.x = Mathf.Lerp(p.x, Mathf.Max(p.x, brow.x + 0.218f + 0.043f * _up * _low), Mathf.Max(_up, _down));
            }
            else if (_pistol)
            {
                p += new Vector3(0.028f * _up, Mathf.Lerp(-0.055f - 0.025f * _aim, 0.074f, _low) * _down, 0.066f * _up + Mathf.Lerp(-0.035f - 0.035f * _aim, 0.141f, _low) * _down + (_revolver ? 0f : 0.066f) * Rise(20f, 60f, _angle));
            }
            else
            {
                p += new Vector3(0.072f * _up + 0.044f * _down, 0.09f * _down, 0.105f * _up + 0.1f * _down);
            }

            var turn = Quaternion.Euler(-_angle, 0f, 0f) * Quaternion.Euler(angles);
            if (!_axe)
            {
                // Aiming down, the muzzle stays off the ground.
                var margin = 0.097f - (p + turn * _e.MuzzlePosition).y;
                p.y += 0.5f * (margin + Mathf.Sqrt(margin * margin + 0.0016f)) * Mathf.Sqrt(_down);
            }

            Hands(turn, p, middle, boltRest, ref pose, out var gripRight, out var gripLeft);
            for (var i = 0; i < 4; i++)
            {
                if (_e.HasSupportHand)
                {
                    p = Within(_left, p, gripLeft, _palmLeft, other);
                }

                p = Within(_right, p, gripRight, _palmRight, shoulder);
            }

            _toRight = gripRight;
            _toLeft = gripLeft;
            position = feet + body * p;
            rotation = body * turn;
            _toRight = Quaternion.Inverse(turn) * _toRight; // on the weapon: it may still be moved
            _toLeft = Quaternion.Inverse(turn) * _toLeft;
            _palmRight = Quaternion.Inverse(turn) * _palmRight;
            _palmLeft = Quaternion.Inverse(turn) * _palmLeft;
        }

        /// <summary>What shots, steps and breath, a wall and a look at the weapon add to the two holds.</summary>
        private void Feel(ref Vector3 ready, ref Vector3 readyTurn, ref Vector3 sight, ref Vector3 sightTurn)
        {
            var drift = new Vector3(_sway.x * 0.009f + _air * 0.0025f, 0.007f * _sway.y + 0.002f * _air, -0.005f * _sway.y);
            sight += drift * 0.54f + new Vector3(0.004f * _impact, 0.003f * _swing, -0.006f * _impact);
            sightTurn += new Vector3(0.14f * _swing - 0.15f * _sway.y, 0.13f * _sway.x + 0.14f * _impact,
                _feel.ChestTwist * 0.42f * (_impact - 0.18f * _swing) - 0.27f * _sway.x);
            ready += drift + Vector3.back * (0.009f * _impact);
            readyTurn += new Vector3(-0.75f * _sway.y - 0.38f * _air, 0.8f * _sway.x, 0.75f * _air + _feel.ChestTwist * _impact);
            // Folded and looked over near the artist's places, but lower and turned so that our wrists still reach the grips.
            var bent = _fold * _low;
            if (_axe)
            {
                ready += new Vector3(0.021f + 0.021f * _sway.x, -0.034f + 0.019f * _sway.y, -0.04f) * _run;
                readyTurn += new Vector3(3f * _sway.x, 8f, 4f * _sway.x - 12f) * _run;
                ready += new Vector3(0.057f, 0.006f, -0.029f) * _fold + new Vector3(0.038f, -0.02f, -0.151f) * bent + new Vector3(0.001f, 0.116f - 0.021f * _low, 0.04f) * _check;
                readyTurn += new Vector3(38f, 8f, -11f) * _fold + new Vector3(-5f, 24f, 2f) * bent + new Vector3(14f, 16f, 26f) * _check + new Vector3(9f, 1f, -47f) * _flip;
            }
            else if (_pistol)
            {
                ready += new Vector3(0.069f, -0.083f, -0.016f) * _fold + new Vector3(0.002f, -0.01f, -0.057f) * bent + new Vector3(-0.004f, 0.113f - 0.057f * _low, -0.013f + 0.08f * _low) * _check;
                readyTurn += new Vector3(_feel.WallPitch - 23f, -10f, -3f) * _fold + new Vector3(3f, -2f, 0f) * bent + new Vector3(-15f, -11f, 36f) * _check + new Vector3(6f, -15f, -65f) * _flip;
            }
            else
            {
                ready += new Vector3(-0.005f, -0.172f, -0.042f) * _fold + new Vector3(-0.027f, 0.055f, -0.164f) * bent + new Vector3(0.001f, 0.084f + 0.03f * _low, 0.067f + 0.03f * _low) * _check;
                ready.y += 0.004f * _low; // room for the steps between the stock and the forearm
                // The long one less far down: standing the left elbow would turn over, crouched it would be in the ground.
                readyTurn += (_bolt ? new Vector3(_feel.WallPitch - 21f, -16f, 17f) : new Vector3(_feel.WallPitch, -16f, 35f)) * _fold
                    + (_bolt ? new Vector3(1f, 6f, 16f) : new Vector3(10f, 6f, -2f)) * bent
                    + new Vector3(-4f, -16f, 31.5f) * _check + new Vector3(14f, -12.5f, -37.5f) * _flip;
            }
        }

        /// <summary>Where the hands go, from the weapon's origin, and what they carry.</summary>
        private void Hands(Quaternion turn, Vector3 p, Vector3 middle, Vector3 boltRest, ref WeaponPose pose, out Vector3 right, out Vector3 left)
        {
            right = turn * _e.GripPosition;
            _palmRight = turn * Quaternion.Euler(_e.GripEuler);
            if (_pump || _bolt)
            {
                var action = _pump ? boltRest + Quaternion.Euler(_handle * _e.ActionTravel, 0f, 0f) * (_e.ActionPosition - boltRest)
                    : _e.ActionPosition + Vector3.back * (_e.ActionTravel * _handle);
                right = Vector3.Lerp(right, turn * action, _work) + Vector3.right * ((_pump ? 0.026f : 0.043f) * Mathf.Sin(Mathf.PI * _work));
                _palmRight = Quaternion.Slerp(_palmRight, _pump ? turn * Quaternion.Euler(_e.ActionTravel * 0.33f * _handle, 0f, 0f) * Quaternion.Euler(_e.GripEuler)
                    : turn * Quaternion.Euler(-10f, -25f, -60f), _work);
            }

            var back = _long && _moves.HasSupport ? 1f - Rise(0f, 0.5f, _carry) : 0f; // half way into the carry of a sprint the pose model takes over, at its own place
            left = turn * Vector3.Lerp(_e.SupportHandPosition, _moves.SupportPosition, back);
            _palmLeft = turn * Quaternion.Slerp(Quaternion.Euler(_e.SupportHandEuler), Quaternion.Euler(_moves.SupportEuler), back);
            var empty = _part == ReloadPart.Empty;
            float off = 0f, pouch = 0f, action2 = 0f, pull = 0f;
            bool carrying = false, hidden = false, round = false;
            if (_part != ReloadPart.None)
            {
                Service(empty, ref off, ref pouch, ref action2, ref pull, ref carrying, ref hidden, ref round);
            }

            var magazine = _e.MagazinePosition + new Vector3(-0.05f, -0.012f, 0f) * _open;
            if (_bolt)
            {
                magazine += new Vector3(-0.008f, 0.012f, 0f);
            }
            else if (_revolver)
            {
                magazine += Vector3.back * (0.082f * (1f - Span(0.563f, 0.65f, 0.7f, 0.791f, _t)));
            }
            else if (_pump)
            {
                magazine += Vector3.down * 0.035f;
            }
            else
            {
                magazine += new Vector3(-0.021f, -(_pistol ? 0.14f : 0.175f), -0.022f) * pull;
            }

            var lever = _e.ActionPosition + Vector3.back * (_rack * _e.SlideTravel) + _moves.LeverOffset;
            var feed = Vector3.Lerp(turn * magazine, turn * lever, action2);
            var pocket = middle + new Vector3(-0.237f, -0.397f + 0.12f * _low, 0.175f + 0.132f * _low);
            var feedTurn = turn * Quaternion.Slerp(Quaternion.Euler(_e.MagazineHandEuler), Quaternion.Euler(_e.ActionHandEuler), action2);
            var arc = Mathf.Sin(Mathf.PI * pouch);
            var reach = Vector3.Lerp(feed, pocket - p, pouch) + new Vector3(-0.086f, -0.026f, 0.061f) * arc;
            feedTurn = Quaternion.Slerp(feedTurn, Quaternion.Euler(-14f, 28f, 115f), pouch);
            left = Vector3.Lerp(left, reach, off) + new Vector3(-0.074f, -0.052f, 0.043f) * Mathf.Sin(Mathf.PI * off);
            _palmLeft = Quaternion.Slerp(_palmLeft, feedTurn, off);

            _shapeRight = HandShape.Lerp(_e.GripShape, HandShape.Pinch, _work);
            if (!_axe)
            {
                _shapeRight.Index += new Vector3(1f, 2f, 1f) * _kick; // on the trigger, not through it
            }

            _shapeLeft = HandShape.Lerp(HandShape.Lerp(_e.SupportShape, _moves.SupportShape, back), HandShape.Lerp(HandShape.Relaxed, HandShape.Pinch, Mathf.Max(0f, 1f - arc * 0.4f)), off);

            _looseLeft = Mathf.Max(Mathf.Max(3.2f * off * (1f - off), Rise(0.02f, 0.55f, pouch) * off), 0.7f * (_part == ReloadPart.ShellRound ? 1f : pull));
            HoldsLeft = off <= 0f;
            HoldsRight = _work <= 0f;
            pose.Slide = _rack;
            pose.Action = _handle;
            pose.MagazineOut = _open;
            pose.Spin = _revolver ? 360f * (_part == ReloadPart.None ? Rise(0f, 0.42f, _lastSince / _turnSeconds) / Chambers : _open * 0.17f) : 0f;
            pose.MagazineInHand = carrying;
            pose.MagazineHidden = hidden;
            pose.RoundInHand = round;
        }

        /// <summary>
        /// The left hand's shares through a reload: off the weapon, at the pouch instead of at the magazine, at the slide, and
        /// how far it pulls the magazine out.
        /// </summary>
        private void Service(bool empty, ref float off, ref float pouch, ref float action, ref float pull, ref bool carrying, ref bool hidden, ref bool round)
        {
            var t = _t;
            if (_part >= ReloadPart.ShellStart)
            {
                off = _part == ReloadPart.ShellStart ? Rise(0f, 0.96f, t) : _part == ReloadPart.ShellEnd ? 1f - Rise(0.015f, 0.635f, t) : 1f;
                pouch = _part == ReloadPart.ShellRound ? 1f - Span(0f, 0.45f, 0.485f, 0.997f, t) : 1f;
                round = _part == ReloadPart.ShellStart ? t > 0.935f : _part == ReloadPart.ShellRound && (t < 0.468f || t > 0.954f);
            }
            else if (_bolt)
            {
                off = Span(0.14f, 0.255f, 0.776f, 0.89f, t);
                pouch = t > 0.765f ? 0f : 1f - Span(0.276f, 0.415f, 0.463f, 0.602f, t) - Rise(0.609f, 0.735f, t);
                round = t > 0.258f && t < 0.433f || t > 0.581f && t < 0.752f;
            }
            else if (_revolver)
            {
                off = Span(0.025f, 0.18f, 0.766f, 0.916f, t);
                pouch = Span(0.185f, 0.358f, 0.441f, 0.648f, t);
                round = t > 0.414f && t < 0.666f;
            }
            else
            {
                float remove = empty ? 0.176f : 0.218f, drop = empty ? 0.299f : 0.393f, fetch = empty ? 0.364f : 0.485f, seat = empty ? 0.535f : 0.682f;
                off = Span(0.036f, remove - 0.024f, empty ? 0.829f : 0.746f, empty ? 0.97f : 0.925f, t);
                pouch = Span(remove + 0.03f, drop, fetch, seat - 0.055f, t);
                action = empty ? Rise(0.573f, 0.686f, t) : 0f;
                pull = Span(remove, remove + 0.078f, seat - 0.09f, seat, t);
                carrying = t > remove && t < seat;
                hidden = t > drop - 0.014f && t < fetch + 0.01f;
            }
        }

        /// <summary>Both arms to the weapon where it is now.</summary>
        public void Arms(Transform weapon, Quaternion body)
        {
            Arm(_right, true, weapon, _toRight, _palmRight, _shapeRight, body);
            if (_e.HasSupportHand)
            {
                Arm(_left, false, weapon, _toLeft, _palmLeft, _shapeLeft, body);
            }
        }

        private void Arm(ArmIk arm, bool right, Transform weapon, Vector3 to, Quaternion palm, in HandShape shape, Quaternion body)
        {
            arm.Pushed = 0f;
            arm.Loose = right ? 0.4f * _work : _looseLeft; // on its way it holds nothing, or only a magazine
            var (contact, turn) = (weapon.position + weapon.rotation * to, weapon.rotation * palm);
            var side = right ? 1f : -1f;
            var axis = Quaternion.Inverse(body) * (arm.Wrist(contact, turn) - arm.Shoulder.position).normalized;
            var easy = _pistol && right ? new Vector3(1.67f, -0.1f, -0.68f)
                : right != _long ? Vector3.Cross(new Vector3(1f, 0.75f * side, -0.06f * side), axis) + Vector3.ProjectOnPlane(new Vector3(0.59f * side, 0f, 0f), axis)
                : right ? new Vector3(1f, -0.82f, -0.21f) : new Vector3(-1f, -1f, -0.13f);
            var working = Quaternion.Euler(-_angle * 0.53f, 0f, 0f) * new Vector3(right ? 1.19f : -1.09f, -0.91f, -0.58f);
            var pole = Vector3.Lerp(easy, working, Rise(0f, 0.82f, Mathf.Max(_r, _aim)));
            if (right && _long)
            {
                pole += new Vector3(-2.5f, -3f, 0f) * (_carry * (1f - _carry)); // the stock swings past it on the way into the carry
            }

            // The artist's elbow, as far as a wrist and a forearm can turn.
            arm.Solve(contact, turn, body * pole, 1f);
            arm.Shape(shape, 1f);
        }

        private static Vector3 Within(ArmIk arm, Vector3 p, Vector3 grip, Quaternion palm, Vector3 shoulder)
        {
            var to = arm.Wrist(p + grip, palm) - shoulder;
            return p - to.normalized * Mathf.Max(0f, to.magnitude - arm.Reach + 0.004f);
        }

        private static float Rise(float from, float to, float t)
        {
            t = to > from ? Mathf.Clamp01((t - from) / (to - from)) : t >= to ? 1f : 0f;
            return t * t * (3f - 2f * t);
        }

        private static float Bump(float from, float top, float to, float t) => Rise(from, top, t) * (1f - Rise(top, to, t));

        private static float Span(float from, float full, float until, float to, float t) => Rise(from, full, t) * (1f - Rise(until, to, t));
    }
}
