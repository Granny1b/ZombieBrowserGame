using Game.Core;
using Game.Net;
using Game.Net.Combat;
using Game.Weapons;
using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// What a held weapon does when nobody shoots (ADR 046): folded in front of a wall (K5), looked over (K6), swaying with the
    /// steps (K3). Pictures only, and only with the Hunter's handling: without it none of this is ever seen.
    /// </summary>
    public sealed partial class PlayerWeaponView
    {
        // Metres along the look from the eye: a wall this near begins to fold the weapon, and this near it is all the way in.
        private const float FoldFrom = 1.71f, FoldFull = 1.02f;
        private const float BoltCrouched = 0.32f; // so much earlier: crouched the long one is held further out
        private const float WallSlack = 0.04f; // a wall has to come or go by more than this
        private const float ProbeReach = FoldFrom + BoltCrouched + 2f * WallSlack;
        private const float Floor = 0.5f; // the up of a surface one stands on: aiming down the pose itself stays off the ground
        private const float RaisedSeconds = 0.6f; // after a shot
        private const float FoldTime = 0.12f, RaiseTime = 0.035f; // seconds, smooth; the second one for a shot
        private const int OthersEvery = 4; // frames between two looks for the wall before another player

        private const float InspectIn = 0.1f, InspectOut = 0.36f, InspectOutByShot = 0.1f; // seconds
        private const float SwayTime = 0.04f; // seconds behind the steps: no jump when the body's clip changes
        private const float WalkSpeed = 1.2f; // m/s: from here on the steps are felt in full
        private const float RightFootLifts = 0.63f; // where in the cycle of the body's walking and running clips
        private const float ScopeFrom = 2f; // a camera zoomed in this far looks through one

        private float _wall = ProbeReach, _foldSpeed;
        private int _untilProbe;
        private float _inspected, _inspecting; // how far through it, and how much of it is shown
        private Vector2 _sway; // -1..1: to the side with each step, up and down twice as often

        /// <summary>0 = held as always, 1 = folded in front of a wall; smooth.</summary>
        public float Fold { get; private set; }

        /// <summary>
        /// Looking the weapon over: 0..1 through it, -1 = not. Whoever sets it may stop at any moment. It shows only while the
        /// weapon is at rest in the hands.
        /// </summary>
        public float Inspect { get; set; } = -1f;

        /// <summary>A shot has the weapon up for a moment: it is neither folded nor looked over.</summary>
        public bool Raised { get; private set; }

        /// <summary>The weapon is not where a shot leaves it, but on its way there.</summary>
        private bool PutAside => _model.Fired || Fold > 0.05f || _inspecting > 0.05f;

        /// <summary>After the pose model's frame: is the weapon at rest, and is a wall in front of it.</summary>
        private void AtRest(in WeaponViewInput input, bool moving, float dt)
        {
            var own = input.Own;
            var rests = _handling != null && _current != null && _current.Moves != null && !moving && _model.ShownPhase == WeaponPhase.Ready
                        && !input.Anim.Sprinting && !input.Anim.Vaulting && _detail < 2 && (own || _body.isVisible);
            var raised = Raised = _current != null && _model.SinceShot < Mathf.Max(RaisedSeconds, _current.Timings.ShotInterval); // a bolt is worked at the shoulder
            var folds = rests && !raised && !(own && CameraZoom.Factor >= ScopeFrom);
            if (!folds)
            {
                _wall = ProbeReach;
                _untilProbe = own ? 0 : _untilProbe;
            }
            else if (--_untilProbe <= 0)
            {
                _untilProbe = own ? 1 : OthersEvery;
                var seen = Wall(input);
                _wall = Mathf.Clamp(_wall, seen - WallSlack, seen + WallSlack);
            }

            var lead = _current != null && _current.Entry.Cycle == WeaponCycle.Bolt ? BoltCrouched * _crouch : 0f;
            var target = folds ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(FoldFrom + lead, FoldFull + lead, _wall)) : 0f;
            if (dt > 0f)
            {
                Fold = Mathf.Clamp01(Mathf.SmoothDamp(Fold, target, ref _foldSpeed, raised ? RaiseTime : FoldTime, float.PositiveInfinity, dt));
            }

            if (target <= 0f && Fold < 0.001f)
            {
                Fold = _foldSpeed = 0f;
            }

            // One that starts again before the last one is over waits for its end.
            var looks = rests && !raised && Inspect >= 0f && (_inspecting <= 0f || Inspect >= _inspected && Inspect - _inspected < 0.2f);
            _inspected = looks ? Mathf.Clamp01(Inspect) : _inspected;
            _inspecting = Mathf.MoveTowards(_inspecting, looks ? 1f : 0f, dt / (looks ? InspectIn : raised ? InspectOutByShot : InspectOut));
        }

        /// <summary>Metres along the look to the next wall, at most <see cref="ProbeReach"/>.</summary>
        private float Wall(in WeaponViewInput input)
        {
            var eye = transform.position + Vector3.up * HitboxLayout.Active.EyeHeight(input.Posture);
            var look = transform.rotation * Quaternion.Euler(-input.AimPitch, 0f, 0f) * Vector3.forward;
            return Physics.Raycast(eye, look, out var hit, ProbeReach, GameLayers.LevelMask, QueryTriggerInteraction.Ignore) && hit.normal.y < Floor
                ? hit.distance : ProbeReach;
        }

        private void Sway(float dt)
        {
            var walk = _driver != null ? Mathf.Clamp01(_driver.Move.magnitude / WalkSpeed) : 0f;
            if (walk <= 0f && _sway.sqrMagnitude < 1e-6f)
            {
                _sway = Vector2.zero;
                return;
            }

            var stride = 2f * Mathf.PI * Mathf.Repeat(_animator.GetCurrentAnimatorStateInfo(0).normalizedTime - RightFootLifts, 1f);
            _sway = Vector2.Lerp(new Vector2(Mathf.Sin(stride), Mathf.Cos(2f * stride)) * walk, _sway, Mathf.Exp(-dt / SwayTime));
        }
    }
}
