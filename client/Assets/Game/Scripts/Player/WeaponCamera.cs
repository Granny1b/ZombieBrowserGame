using Game.Weapons;
using UnityEngine;

namespace Game.Player
{
    /// <summary>What the camera has to know about the weapon in the hands, every frame.</summary>
    public struct WeaponCameraInput
    {
        /// <summary>False: nothing in the hands, the definition's own aim values count.</summary>
        public bool HasFeel;

        public WeaponFeel Feel;
        public bool Crouched;
        public bool Reloading;

        /// <summary>0..1, how far the weapon is folded in front of a wall; already smooth.</summary>
        public float Fold;

        /// <summary>It has a scope: the way into it stays the definition's.</summary>
        public bool Scoped;
    }

    /// <summary><c>default</c> = not started (the first step snaps).</summary>
    public struct WeaponCameraState
    {
        internal bool Started;
        internal string ModelId;
        internal float Crouch, Reload, Change; // 0..1, linear in time (eased when applied)
        internal AimPicture From, Shown;
    }

    /// <summary>Where the camera stands while aiming with one weapon.</summary>
    internal struct AimPicture
    {
        public float Distance, FieldOfView;
        public Vector2 Shoulder;

        public static AimPicture Lerp(in AimPicture a, in AimPicture b, float t) => new AimPicture
        {
            Distance = Mathf.Lerp(a.Distance, b.Distance, t),
            FieldOfView = Mathf.Lerp(a.FieldOfView, b.FieldOfView, t),
            Shoulder = Vector2.Lerp(a.Shoulder, b.Shoulder, t),
        };
    }

    /// <summary>
    /// The camera's own picture of each weapon (ADR 046, K2; pure maths): a copy of the settings for this moment, which
    /// <see cref="CameraRigMath.Step"/> then uses. Every value is blended between corners, so the largest shoulder offset
    /// is at one of them (<see cref="ThirdPersonCameraDefinition.LargestShoulderOffset"/>).
    /// </summary>
    public static class WeaponCamera
    {
        public static ThirdPersonCameraSettings Step(ref WeaponCameraState state, in ThirdPersonCameraSettings s, in WeaponCameraInput input, float dt)
        {
            var target = PictureOf(s, input.HasFeel, input.Feel);
            var modelId = input.HasFeel ? input.Feel.ModelId : null;
            if (!state.Started)
            {
                state = new WeaponCameraState
                {
                    Started = true, ModelId = modelId, Change = 1f, Shown = target,
                    Crouch = input.Crouched ? 1f : 0f, Reload = input.Reloading ? 1f : 0f,
                };
            }
            else
            {
                if (state.ModelId != modelId)
                {
                    (state.ModelId, state.From, state.Change) = (modelId, state.Shown, 0f);
                }

                state.Change = CameraRigMath.StepAimBlend(state.Change, true, s.WeaponBlendTime, dt);
                state.Crouch = CameraRigMath.StepAimBlend(state.Crouch, input.Crouched, s.WeaponBlendTime, dt);
                state.Reload = CameraRigMath.StepAimBlend(state.Reload, input.Reloading, s.WeaponBlendTime, dt);
                state.Shown = AimPicture.Lerp(state.From, target, CameraRigMath.Ease(state.Change));
            }

            return Apply(s, state.Shown, input, CameraRigMath.Ease(state.Crouch), CameraRigMath.Ease(state.Reload));
        }

        /// <summary>The settings with one weapon at rest, standing (0) to crouched (1).</summary>
        public static ThirdPersonCameraSettings With(in ThirdPersonCameraSettings s, in WeaponCameraInput input, float crouch) =>
            Apply(s, PictureOf(s, input.HasFeel, input.Feel), input, crouch, input.Reloading ? 1f : 0f);

        private static AimPicture PictureOf(in ThirdPersonCameraSettings s, bool hasFeel, in WeaponFeel feel) => hasFeel
            ? new AimPicture { Distance = feel.AimDistance, FieldOfView = feel.AimFieldOfView, Shoulder = feel.AimShoulder }
            : new AimPicture { Distance = s.AimDistance, FieldOfView = s.AimFieldOfView, Shoulder = s.AimShoulderOffset };

        private static ThirdPersonCameraSettings Apply(ThirdPersonCameraSettings s, in AimPicture aim, in WeaponCameraInput input, float crouch, float reload)
        {
            s.AimDistance = aim.Distance + s.CrouchBack * crouch + s.ReloadBack * reload + s.WallBack * Mathf.Clamp01(input.Fold);
            s.AimFieldOfView = aim.FieldOfView + s.ReloadFieldOfView * reload;
            s.AimShoulderOffset = aim.Shoulder + new Vector2(0f, s.CrouchUp * crouch);
            s.CrouchSwapRise *= crouch;
            if (input.HasFeel)
            {
                var strength = 1f - s.Feel.CrouchCalm * crouch;
                s.Feel.ShotFov = input.Feel.ShotFov * strength;
                s.Feel.ShotPush = input.Feel.ShotPush * strength;
                s.Feel.ShotRoll = input.Feel.ShotRoll * strength;
                if (!input.Scoped)
                {
                    s.AimBlendTime = input.Feel.AimSeconds;
                }
            }

            return s;
        }
    }
}
