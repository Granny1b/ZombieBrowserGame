using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// A sphere cast against level geometry: true and the distance the sphere centre travelled when it hit something
    /// within <paramref name="maxDistance"/>. The rig passes a <c>Physics.SphereCast</c> on <c>GameLayers.LevelMask</c>;
    /// tests pass a fake.
    /// </summary>
    public delegate bool CameraSphereCast(Vector3 origin, Vector3 direction, float radius, float maxDistance, out float hitDistance);

    /// <summary>What the rig gets each frame.</summary>
    public struct CameraRigInput
    {
        /// <summary>Smoothed graphics position (the feet), world space.</summary>
        public Vector3 Feet;

        /// <summary>Eye height above the feet the pivot should move to (the posture's; Stand for now), metres.</summary>
        public float EyeHeight;

        public float Yaw;
        public float Pitch;

        /// <summary>The shoulder side the player chose (Q). Client-only: never sent.</summary>
        public bool ShoulderLeft;

        /// <summary>Right mouse held. Camera-only in this round.</summary>
        public bool Aiming;

        /// <summary>Magnification of the weapon's scope; 1 or less = it has none, and aiming stays over the shoulder.</summary>
        public float ScopeZoom;
    }

    /// <summary>The rig's smoothed values between frames. <c>default</c> = not started (the first step snaps).</summary>
    public struct CameraRigState
    {
        public bool Started;
        public float EyeHeight, EyeHeightVelocity;
        public float Side, SideVelocity; // -1 left .. +1 right
        public float AimBlend; // 0 .. 1, linear in time (eased when applied)
        public float ScopeBlend; // 0 = not in the scope; above 0 the camera is at the eye, 1 = the picture is fully open
        public float Zoom; // follows the scope's magnification while in it

        /// <summary>
        /// Collision limit of the pivot's rise from <see cref="CameraRigMath.PivotCastStart"/> in metres (a ceiling right
        /// above the head; <see cref="CameraRigMath.Unlimited"/> = free).
        /// </summary>
        public float PivotLimit, PivotLimitVelocity;

        /// <summary>
        /// Collision limit of pivot -> shoulder in metres (<see cref="CameraRigMath.Unlimited"/> = nothing in the way).
        /// A length, not a share of the segment: the segment itself changes with the aim blend and the shoulder swap.
        /// </summary>
        public float ShoulderLimit, ShoulderLimitVelocity;

        /// <summary>Collision limit of shoulder -> camera in metres (<see cref="CameraRigMath.Unlimited"/> = free).</summary>
        public float CameraLimit, CameraLimitVelocity;
    }

    /// <summary>Where the camera goes this frame.</summary>
    public struct CameraRigPose
    {
        public Vector3 Pivot;
        public Vector3 Shoulder;
        public Vector3 Position;
        public Quaternion Rotation;
        public float FieldOfView;

        /// <summary>Multiplier for mouse look: tan(fov/2) / tan(baseFov/2), so the turn rate on screen stays the same.</summary>
        public float SensitivityScale;

        /// <summary>The camera is so close to the pivot that the local character would fill the screen.</summary>
        public bool HideCharacter;

        /// <summary>0 = over the shoulder; above 0 the player looks through the scope, and 1 = its picture is fully open.</summary>
        public float Scope;
    }

    /// <summary>
    /// Pure maths of <see cref="ThirdPersonCameraRig"/> (ADR 003, D3), so it can be unit-tested without a scene.
    /// pivot = feet + smoothed eye height, but never into a ceiling: a sphere cast rises from low inside the character
    /// (<see cref="PivotCastStart"/>, free because the character's capsule is) to the pivot, and the pivot stops below
    /// what it hits, so every later cast starts in free space (a sphere cast does not report colliders it starts in:
    /// crouched under a 1.3 m ceiling the 1.1 m eye's sphere would touch it, and the shoulder 0.3 m higher would be
    /// inside it); shoulder = pivot + yaw * (side * x, y, 0); camera = shoulder + look rotation *
    /// (0, 0, -distance). Aiming blends shoulder, distance and field of view (eased, <see cref="ThirdPersonCameraSettings.AimBlendTime"/>).
    /// Collision: one sphere cast pivot -> shoulder (a wall at the shoulder bends the rig in) and one shoulder -> camera.
    /// Each gives a limit in metres along its segment (the hit distance minus <see cref="CollisionSkin"/>, so the next
    /// cast never starts touching the wall it was stopped by); a shorter limit applies at once (never clip), a longer
    /// one eases back (<see cref="ThirdPersonCameraSettings.CollisionRecoveryTime"/>), and once nothing is in the way of
    /// the desired length the limit is dropped (<see cref="Unlimited"/>). The applied length is min(desired, limit): the
    /// aim zoom and the shoulder swap follow their own timing whatever the wall did, and a wall that still allows N
    /// metres keeps allowing them while the desired length changes. Last, a pivot -> camera cast pulls the camera in
    /// front of anything between the pivot and the result (a safety net that also beats
    /// <see cref="ThirdPersonCameraSettings.MinDistance"/>: never inside geometry).
    /// </summary>
    public static class CameraRigMath
    {
        /// <summary>Smoothstep easing of a 0..1 blend.</summary>
        public static float Ease(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        /// <summary>Moves the linear aim blend towards 1 (aiming) or 0 over <paramref name="blendTime"/> seconds.</summary>
        public static float StepAimBlend(float blend, bool aiming, float blendTime, float dt)
        {
            var target = aiming ? 1f : 0f;
            if (blendTime <= 0f)
            {
                return target;
            }

            return Mathf.MoveTowards(blend, target, dt / blendTime);
        }

        /// <summary>
        /// Shoulder offset (x to the right for side +1, y up) at the eased aim blend. Between the two sides it goes over the
        /// head, not through it.
        /// </summary>
        public static Vector2 ShoulderOffset(in ThirdPersonCameraSettings s, float side, float aimBlend)
        {
            var offset = Vector2.Lerp(s.ShoulderOffset, s.AimShoulderOffset, Ease(aimBlend));
            return new Vector2(offset.x * side, offset.y + SwapRise(s, side));
        }

        /// <summary>How much higher the camera is on its way to the other shoulder: early up, late down (the artist's arc).</summary>
        public static float SwapRise(in ThirdPersonCameraSettings s, float side)
        {
            var way = 1f - Mathf.Abs(side); // 1 = in the middle
            return s.SwapRise * Ease((way - 0.02f) / 0.7f) + s.CrouchSwapRise * Ease(way / 0.35f);
        }

        public static float Distance(in ThirdPersonCameraSettings s, float aimBlend) =>
            Mathf.Lerp(s.Distance, s.AimDistance, Ease(aimBlend));

        public static float FieldOfView(in ThirdPersonCameraSettings s, float aimBlend) =>
            Mathf.Lerp(s.FieldOfView, s.AimFieldOfView, Ease(aimBlend));

        /// <summary>The field of view that shows things <paramref name="zoom"/> times as large as <paramref name="baseFov"/> does.</summary>
        public static float ZoomedFieldOfView(float baseFov, float zoom) =>
            2f * Mathf.Rad2Deg * Mathf.Atan(Mathf.Tan(0.5f * baseFov * Mathf.Deg2Rad) / Mathf.Max(1f, zoom));

        private const float ZoomSeconds = 0.05f;

        /// <summary>
        /// Into the scope once the weapon is up (the aim blend is done), out of it at once: from the scope the camera is back at
        /// the aiming shoulder and leaves from there.
        /// </summary>
        private static void StepScope(ref CameraRigState state, in ThirdPersonCameraSettings s, in CameraRigInput input, float dt)
        {
            if (!input.Aiming || !(input.ScopeZoom > 1f) || state.AimBlend < 1f)
            {
                state.ScopeBlend = 0f;
                return;
            }

            var entering = state.ScopeBlend <= 0f;
            state.Zoom = entering ? input.ScopeZoom : Mathf.Lerp(input.ScopeZoom, state.Zoom, Mathf.Exp(-dt / ZoomSeconds));

            // Never 0 on the way in: the first frame at the eye already counts as looking through the scope.
            state.ScopeBlend = s.ScopeOpenTime > 0f ? Mathf.Clamp(state.ScopeBlend + dt / s.ScopeOpenTime, 0.01f, 1f) : 1f;
        }

        /// <summary>tan(fov/2) / tan(baseFov/2): mouse look scale that keeps the on-screen turn rate when zoomed.</summary>
        public static float SensitivityScale(float fov, float baseFov)
        {
            var baseTan = Mathf.Tan(0.5f * baseFov * Mathf.Deg2Rad);
            if (baseTan <= 0f)
            {
                return 1f;
            }

            return Mathf.Tan(0.5f * fov * Mathf.Deg2Rad) / baseTan;
        }

        /// <summary>Shoulder point: <paramref name="offset"/> rotated by yaw only (pitch does not swing the shoulder).</summary>
        public static Vector3 ShoulderPoint(Vector3 pivot, float yaw, Vector2 offset) =>
            pivot + Quaternion.Euler(0f, yaw, 0f) * new Vector3(offset.x, offset.y, 0f);

        /// <summary>No collision limit (the state value while nothing is in the way).</summary>
        public const float Unlimited = float.PositiveInfinity;

        /// <summary>
        /// Gap kept between a cast's hit and the point placed there, metres. Without it the shoulder sphere would start
        /// the shoulder -> camera cast exactly touching the wall, and a sphere cast does not report colliders it starts
        /// in contact with (PhysX tolerance decides), so the camera could end up behind that wall.
        /// </summary>
        public const float CollisionSkin = 0.05f;

        /// <summary>
        /// Where the pivot's ceiling cast starts: <paramref name="feet"/> + up x (radius + <see cref="CollisionSkin"/>),
        /// low inside the character's capsule (the controller keeps that free of level geometry, and the cast radius is
        /// below the capsule radius). A cast that starts touching the ground there is harmless: it rises away from it.
        /// </summary>
        public static Vector3 PivotCastStart(Vector3 feet, float radius) => feet + Vector3.up * (radius + CollisionSkin);

        /// <summary>Within this of the desired length, an easing limit counts as reached and is dropped (metres).</summary>
        public const float LimitReachedEpsilon = 1e-3f;

        /// <summary>
        /// The free length of the segment <paramref name="from"/> -> <paramref name="to"/>: the hit distance minus
        /// <see cref="CollisionSkin"/> (0 .. length), or the full length when nothing is hit. The cast reaches one skin
        /// past the end, so the result does not jump by the skin when the end moves across the hit (aim zoom).
        /// </summary>
        public static float FreeLength(CameraSphereCast cast, Vector3 from, Vector3 to, float radius)
        {
            var delta = to - from;
            var length = delta.magnitude;
            if (length < 1e-4f || cast == null)
            {
                return length;
            }

            return cast(from, delta / length, radius, length + CollisionSkin, out var hit)
                ? Mathf.Clamp(hit - CollisionSkin, 0f, length)
                : length;
        }

        /// <summary>
        /// One frame of a collision limit in metres. <paramref name="free"/> is this frame's free length
        /// (<see cref="FreeLength"/>; equal to <paramref name="desired"/> when nothing is hit). A hit shorter than the
        /// limit applies at once; a longer one is eased towards with SmoothDamp (<paramref name="recoveryTime"/>); with
        /// nothing in the way the limit eases out to the desired length and is then dropped (<see cref="Unlimited"/>),
        /// so it never holds back a later aim release or shoulder swap.
        /// </summary>
        public static float StepLimit(float limit, ref float velocity, float desired, float free, float recoveryTime, float dt)
        {
            if (free < desired)
            {
                // Something is in the way.
                if (free <= limit || recoveryTime <= 0f)
                {
                    velocity = 0f;
                    return free;
                }

                if (dt <= 0f)
                {
                    return limit;
                }

                return Mathf.Min(Mathf.SmoothDamp(limit, free, ref velocity, recoveryTime, Mathf.Infinity, dt), free);
            }

            // Nothing in the way of the desired length.
            if (limit >= desired - LimitReachedEpsilon || recoveryTime <= 0f)
            {
                velocity = 0f;
                return Unlimited;
            }

            if (dt <= 0f)
            {
                return limit;
            }

            var next = Mathf.SmoothDamp(limit, desired, ref velocity, recoveryTime, Mathf.Infinity, dt);
            if (next >= desired - LimitReachedEpsilon)
            {
                velocity = 0f;
                return Unlimited;
            }

            return next;
        }

        /// <summary>
        /// Distance behind the shoulder after collision: min(desired, limit), but never closer than
        /// <see cref="ThirdPersonCameraSettings.MinDistance"/> (nor farther than desired). The final pivot -> camera
        /// check in <see cref="Step"/> can still pull it closer.
        /// </summary>
        public static float CollidedDistance(float desired, float limit, float minDistance) =>
            Mathf.Min(desired, Mathf.Max(Mathf.Min(desired, limit), minDistance));

        /// <summary>One frame of the rig: advances <paramref name="state"/> and returns the camera pose.</summary>
        public static CameraRigPose Step(ref CameraRigState state, in ThirdPersonCameraSettings s, in CameraRigInput input,
            CameraSphereCast cast, float dt)
        {
            var targetSide = input.ShoulderLeft ? -1f : 1f;
            if (!state.Started)
            {
                // First frame: no blend from zero.
                state = new CameraRigState
                {
                    Started = true,
                    EyeHeight = input.EyeHeight,
                    Side = targetSide,
                    AimBlend = input.Aiming ? 1f : 0f,
                    PivotLimit = Unlimited,
                    ShoulderLimit = Unlimited,
                    CameraLimit = Unlimited,
                };
            }
            else
            {
                state.EyeHeight = Smooth(state.EyeHeight, input.EyeHeight, ref state.EyeHeightVelocity, s.EyeHeightSmoothTime, dt);
                state.Side = Smooth(state.Side, targetSide, ref state.SideVelocity, s.ShoulderSwapTime, dt);
                state.AimBlend = StepAimBlend(state.AimBlend, input.Aiming, s.AimBlendTime, dt);
            }

            StepScope(ref state, s, input, dt);

            var rotation = Quaternion.Euler(input.Pitch, input.Yaw, 0f);

            // Pivot: below any ceiling right above the head (instant down, eased back up like the other limits).
            var pivot = input.Feet + Vector3.up * state.EyeHeight;
            var pivotStart = PivotCastStart(input.Feet, s.CollisionRadius);
            var rise = pivot.y - pivotStart.y;
            if (rise > 1e-4f)
            {
                state.PivotLimit = StepLimit(state.PivotLimit, ref state.PivotLimitVelocity, rise,
                    FreeLength(cast, pivotStart, pivot, s.CollisionRadius), s.CollisionRecoveryTime, dt);
                if (state.PivotLimit < rise)
                {
                    pivot = pivotStart + Vector3.up * state.PivotLimit;
                }
            }
            else
            {
                state.PivotLimit = Unlimited;
                state.PivotLimitVelocity = 0f;
            }

            // Pivot -> shoulder: a wall right at the shoulder pulls the shoulder in instead of putting the camera in it.
            var desiredShoulder = ShoulderPoint(pivot, input.Yaw, ShoulderOffset(s, state.Side, state.AimBlend));
            var shoulderDelta = desiredShoulder - pivot;
            var shoulderLength = shoulderDelta.magnitude;
            state.ShoulderLimit = StepLimit(state.ShoulderLimit, ref state.ShoulderLimitVelocity, shoulderLength,
                FreeLength(cast, pivot, desiredShoulder, s.CollisionRadius), s.CollisionRecoveryTime, dt);
            var shoulder = shoulderLength > 1e-4f
                ? pivot + shoulderDelta * (Mathf.Min(shoulderLength, state.ShoulderLimit) / shoulderLength)
                : desiredShoulder;

            // Shoulder -> camera.
            var desiredDistance = Distance(s, state.AimBlend);
            var back = rotation * Vector3.back;
            state.CameraLimit = StepLimit(state.CameraLimit, ref state.CameraLimitVelocity, desiredDistance,
                FreeLength(cast, shoulder, shoulder + back * desiredDistance, s.CollisionRadius), s.CollisionRecoveryTime, dt);
            var distance = CollidedDistance(desiredDistance, state.CameraLimit, s.MinDistance);
            var position = shoulder + back * distance;

            // Safety net: nothing may be between the pivot and the camera (the min distance, or a cast that started in
            // contact, could otherwise leave the camera inside or behind a wall).
            var reach = position - pivot;
            var reachLength = reach.magnitude;
            if (cast != null && reachLength > 1e-4f
                && cast(pivot, reach / reachLength, s.CollisionRadius, reachLength, out var blocked))
            {
                position = pivot + reach * (Mathf.Max(0f, blocked - CollisionSkin) / reachLength);
            }

            var fov = FieldOfView(s, state.AimBlend);
            var scoped = state.ScopeBlend > 0f;
            if (scoped)
            {
                // At the eye, where the shots start. The shoulder and its limits above went on, for the way back.
                position = pivot;
                fov = ZoomedFieldOfView(s.FieldOfView, state.Zoom);
            }

            return new CameraRigPose
            {
                Pivot = pivot,
                Shoulder = shoulder,
                Position = position,
                Rotation = rotation,
                FieldOfView = fov,
                SensitivityScale = SensitivityScale(fov, s.FieldOfView),
                HideCharacter = scoped || (position - pivot).sqrMagnitude < s.HideCharacterDistance * s.HideCharacterDistance,
                Scope = state.ScopeBlend,
            };
        }

        private static float Smooth(float current, float target, ref float velocity, float smoothTime, float dt)
        {
            if (smoothTime <= 0f)
            {
                velocity = 0f;
                return target;
            }

            if (dt <= 0f)
            {
                return current;
            }

            return Mathf.SmoothDamp(current, target, ref velocity, smoothTime, Mathf.Infinity, dt);
        }
    }
}
