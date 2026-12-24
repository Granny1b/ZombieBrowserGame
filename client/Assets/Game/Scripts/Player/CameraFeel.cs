using System;
using Game.Net.Combat;
using UnityEngine;

namespace Game.Player
{
    /// <summary>How hard the camera reacts (client-only feel, part of <see cref="ThirdPersonCameraSettings"/>).</summary>
    [Serializable]
    public struct CameraFeelSettings
    {
        [Tooltip("How fast the camera follows the recoil of the weapon, seconds. The crosshair then shows where the next " +
                 "shot goes, so keep it well under the time between two shots.")]
        public float RecoilFollowTime;

        [Tooltip("Field of view a shot of strength 1 opens, degrees. A weapon brings its own three numbers; these are for the rest: " +
                 "pain, a kill, and shots through a scope.")]
        public float ShotFov;

        [Tooltip("How far a shot of strength 1 pushes the camera back, metres.")]
        public float ShotPush;

        [Tooltip("Roll of a shot of strength 1, degrees.")]
        public float ShotRoll;

        [Tooltip("0..1: how much calmer a weapon's shot is when crouched.")]
        public float CrouchCalm;

        [Tooltip("Roll of a full hit taken from the side, degrees.")]
        public float HurtRoll;

        [Tooltip("How far the camera drops when the player is hit or lands hard, metres.")]
        public float Dip;

        public static CameraFeelSettings Default => new CameraFeelSettings
        {
            RecoilFollowTime = 0.018f,
            ShotFov = 2.2f,
            ShotPush = 0.07f,
            ShotRoll = 0.9f,
            CrouchCalm = 0.24f,
            HurtRoll = 5f,
            Dip = 0.14f,
        };
    }

    /// <summary>
    /// The camera's shake (pure maths). A shot only opens the field of view, rolls the picture about its middle and pushes
    /// the camera along its own look: none of these move what is under the crosshair, so the shake never costs aim. Pain and
    /// steps also lower the camera: the rig puts that into its pose, so the aim is taken from the lowered camera. The
    /// recoil itself is not here: it turns the look (<see cref="ThirdPersonCameraRig.SetRecoil"/>).
    /// </summary>
    public struct CameraFeel
    {
        private const float StepSeconds = 1f / 240f;
        private const float MaxSeconds = 0.1f;
        private const float MaxDip = 0.2f; // the server allows 0.8 m between camera and eye, the shoulder included

        /// <summary>A spring at rest at 0.</summary>
        private struct Spring
        {
            public float Value;
            public float Speed;

            public void Step(float stiffness, float damping, float dt)
            {
                Speed += (-stiffness * Value - damping * Speed) * dt;
                Value += Speed * dt;
            }
        }

        private Spring _fov;
        private Spring _push;
        private Spring _roll;
        private Spring _dip;
        private bool _rollLeft;

        /// <summary>Added to the field of view, degrees.</summary>
        public float Fov => _fov.Value;

        /// <summary>The camera moves back along its look by this, metres.</summary>
        public float Push => _push.Value;

        /// <summary>Degrees about the look.</summary>
        public float Roll => _roll.Value;

        /// <summary>Added to the camera's height, metres (negative = down).</summary>
        public float Dip => Mathf.Max(_dip.Value, -MaxDip);

        /// <summary>
        /// The strength of a weapon's shot from its recoil: small guns tick, big ones slam. <paramref name="kickDegrees"/> is
        /// the upward kick of one shot.
        /// </summary>
        public static float ShotStrength(float kickDegrees) => Mathf.Clamp(0.4f + 0.28f * Mathf.Max(0f, kickDegrees), 0.4f, 1.6f);

        /// <summary>The same from the weapon's own recoil: 0.6 for a light pistol, 1.6 for a sniper rifle.</summary>
        public static float ShotStrength(in WeaponSettings weapon) =>
            ShotStrength(weapon.RecoilPattern != null && weapon.RecoilPattern.Length > 0 ? weapon.RecoilPattern[0].PitchMillideg * 0.001f : 1f);

        public void Shot(in CameraFeelSettings s, float strength)
        {
            // Offsets at once, so the first frame after the shot already shows it; limited for automatic fire.
            _fov.Value = Mathf.Max(_fov.Value, Mathf.Min(_fov.Value + s.ShotFov * strength, s.ShotFov * 2f));
            _push.Value = Mathf.Max(_push.Value, Mathf.Min(_push.Value + s.ShotPush * strength, s.ShotPush * 2f));
            _rollLeft = !_rollLeft;
            _roll.Speed += (_rollLeft ? 1f : -1f) * s.ShotRoll * strength * 40f;
        }

        /// <param name="side">Where it came from: -1 left, +1 right, 0 ahead or behind.</param>
        /// <param name="strength">0..1, the share of a heavy hit.</param>
        public void Hurt(in CameraFeelSettings s, float side, float strength)
        {
            strength = Mathf.Clamp01(strength);
            var direction = Mathf.Abs(side) < 0.2f ? 1f : Mathf.Sign(side);
            // Limited: a whole horde, or a browser tab that comes back, hits many times in one frame.
            _roll.Speed = Mathf.Clamp(_roll.Speed + direction * s.HurtRoll * (0.4f + 0.6f * strength) * 40f, -s.HurtRoll * 40f, s.HurtRoll * 40f);
            _dip.Speed = Mathf.Max(_dip.Speed - s.Dip * (0.5f + 0.5f * strength) * 30f, -s.Dip * 30f);
            _fov.Value = Mathf.Max(_fov.Value - s.ShotFov * (0.6f + strength), -s.ShotFov * 2f);
        }

        /// <param name="speed">Downward speed at the landing, m/s.</param>
        public void Land(in CameraFeelSettings s, float speed) =>
            _dip.Speed = Mathf.Max(_dip.Speed - s.Dip * Mathf.Clamp01((speed - 1.5f) / 8f) * 30f, -s.Dip * 30f);

        /// <summary>A heavy step (sprinting), 0..1.</summary>
        public void Footfall(in CameraFeelSettings s, float strength) => _dip.Speed -= s.Dip * 0.07f * strength * 30f;

        public void Step(float dt)
        {
            var left = Mathf.Min(dt, MaxSeconds);
            while (left > 0f)
            {
                var step = Mathf.Min(left, StepSeconds);
                _fov.Step(900f, 55f, step); // back in about 0.1 s, no bounce
                _push.Step(700f, 46f, step);
                _roll.Step(1200f, 24f, step); // swings about twice
                _dip.Step(260f, 24f, step);
                left -= StepSeconds;
            }

            if (dt > 0.5f)
            {
                this = default; // a hidden tab came back: nothing to shake about
            }
        }
    }
}
