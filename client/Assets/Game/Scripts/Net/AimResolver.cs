using UnityEngine;

namespace Game.Net
{
    /// <summary>Look directions: yaw (degrees around +Y, 0 = +Z) and pitch (degrees, positive down, the camera's convention).</summary>
    public static class AimMath
    {
        /// <summary>The unit direction of a look at <paramref name="yaw"/>/<paramref name="pitch"/> (the camera's forward).</summary>
        public static Vector3 Forward(float yaw, float pitch) => Quaternion.Euler(pitch, yaw, 0f) * Vector3.forward;

        /// <summary>Yaw and pitch of <paramref name="direction"/> (normalised or not; zero gives 0/0).</summary>
        public static void YawPitch(Vector3 direction, out float yaw, out float pitch)
        {
            var d = direction.normalized;
            yaw = d.sqrMagnitude > 0f ? Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg : 0f;
            pitch = -Mathf.Asin(Mathf.Clamp(d.y, -1f, 1f)) * Mathf.Rad2Deg;
        }

        /// <summary>
        /// The direction an honest shot leaves in before spread (ADR 005 W5, enforced recoil): the look
        /// <paramref name="yaw"/>/<paramref name="pitch"/> turned by the recoil offset of the shot's spray index
        /// (<see cref="Combat.RecoilModel.Offset"/>, millidegrees, pitch positive up). The one function the owner's aim
        /// (<see cref="AimResolver"/> callers) and the server's direction check (<see cref="ShooterSnapshot.ShotLook"/>) use.
        /// </summary>
        public static Vector3 ShotLook(float yaw, float pitch, int recoilPitchMillideg, int recoilYawMillideg)
        {
            Combat.RecoilModel.ApplyToLook(yaw, pitch, recoilPitchMillideg, recoilYawMillideg, out var shotYaw,
                out var shotPitch);
            return Forward(shotYaw, shotPitch);
        }

        /// <summary>
        /// <paramref name="direction"/> turned by an offset in millidegrees (pitch positive up, yaw positive right): the
        /// server's spread offsets of each pellet (ADR 005 W6). An offset of 0/0 returns the direction unchanged.
        /// </summary>
        public static Vector3 Turn(Vector3 direction, int pitchMillideg, int yawMillideg)
        {
            if (pitchMillideg == 0 && yawMillideg == 0)
            {
                return direction;
            }

            YawPitch(direction, out var yaw, out var pitch);
            return ShotLook(yaw, pitch, pitchMillideg, yawMillideg);
        }
    }

    /// <summary>
    /// Ray test against static level geometry only (never players or zombies): the client's aim and blocked check and the
    /// server's shot occlusion. An interface so the pure code is testable with fake geometry.
    /// </summary>
    public interface ILevelRaycaster
    {
        /// <param name="direction">Normalised.</param>
        /// <returns>True and the distance of the first level surface along the ray within <paramref name="maxDistance"/>.</returns>
        bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out float distance);
    }

    /// <summary>
    /// <see cref="ILevelRaycaster"/> with Unity physics: <see cref="GameLayers.LevelMask"/>, triggers ignored. Static
    /// geometry needs no rewind, so the server tests it as it is now.
    /// </summary>
    public sealed class PhysicsLevelRaycaster : ILevelRaycaster
    {
        public static readonly PhysicsLevelRaycaster Instance = new PhysicsLevelRaycaster();

        public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out float distance)
        {
            if (Physics.Raycast(origin, direction, out var hit, maxDistance, GameLayers.LevelMask,
                    QueryTriggerInteraction.Ignore))
            {
                distance = hit.distance;
                return true;
            }

            distance = maxDistance;
            return false;
        }
    }

    /// <summary>The hitboxes a client can aim at: the other players where it draws them (never the shooter itself).</summary>
    public interface IAimTargets
    {
        /// <param name="direction">Normalised.</param>
        bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out HitboxHit hit);

        /// <summary>Whether a drawn zombie stands within <paramref name="metres"/>; asked in every frame, so it must be cheap.</summary>
        bool ZombieWithin(Vector3 place, float metres);
    }

    /// <summary>What the camera ray found at its aim point.</summary>
    public enum AimSurface : byte
    {
        /// <summary>Nothing within range: the aim point is the camera ray's max-range point.</summary>
        None = 0,
        Level = 1,
        Player = 2,
    }

    /// <summary>Result of <see cref="AimResolver.Resolve"/>.</summary>
    public struct AimResolution
    {
        /// <summary>Where the shot starts: the shooter's eye (ADR 003, D5).</summary>
        public Vector3 Eye;

        /// <summary>The aim point P: what the screen centre shows.</summary>
        public Vector3 Point;

        /// <summary>normalize(P - eye): the shot direction.</summary>
        public Vector3 Direction;

        public AimSurface Surface;

        /// <summary>The player under the crosshair (<see cref="AimSurface.Player"/>), else -1.</summary>
        public int TargetId;

        /// <summary>
        /// The first level surface along the shot (eye along <see cref="Direction"/>), or the max range: the shot never
        /// reaches anything behind it (the server clamps at the same surface). Claims use it as their range.
        /// </summary>
        public float ShotRange;

        /// <summary>
        /// The eye cannot see the aim point: level geometry is in the way more than the margin before it (corner peeking
        /// with the shoulder camera). The shot then stops at <see cref="BlockPoint"/>.
        /// </summary>
        public bool Blocked;

        public Vector3 BlockPoint;
    }

    /// <summary>
    /// Camera-vs-eye aim resolution (ADR 003, D5; step S10), pure: the camera picks the aim point, the eye shoots at it.
    /// The camera ray starts at the point on it closest to the eye (t0 = max(0, dot(eye - camera, forward))), so level
    /// geometry and players between the camera and the shooter (a wall behind the player, the shooter's own capsule)
    /// never become the aim point; it is raycast against the level and the drawn hitboxes of the other players to give
    /// P, or its max-range point. The shot direction is normalize(P - eye), and an eye -> P level raycast decides
    /// whether the eye can see P ("blocked": the client tints its crosshair and marks the blocking point).
    /// </summary>
    public static class AimResolver
    {
        /// <summary>
        /// The camera position moved so that the rig's pivot sits on the predicted eye: <paramref name="cameraPosition"/> +
        /// (<paramref name="eye"/> - <paramref name="pivot"/>). The rig hangs off a pivot that lags the eye the shot uses
        /// (it follows the smoothed graphics and eases the eye height after a posture change: 0.5 m on a crouch), so the
        /// raw camera ray can pass more than the shoulder offset from the eye; re-based, it passes at most the shoulder
        /// offset from it (or less, where collision pulled the camera in), which is what the server's
        /// <see cref="ShotRules.ParallaxRadius"/> allows (review round 4). The direction stays the camera's.
        /// </summary>
        public static Vector3 RebaseCamera(Vector3 cameraPosition, Vector3 pivot, Vector3 eye) => cameraPosition + (eye - pivot);

        /// <summary>Bodies up to this far ahead of the eye can be hit beside the crosshair, metres.</summary>
        public const float PointBlankReach = 1.25f;

        private const float PointBlankNear = 3f; // from the eye to the feet of one that can be in reach
        private const float PointBlankStep = 0.08f; // narrower than a zombie's neck
        private const float PointBlankBeyond = 0.2f; // past the eye's line, half a body
        private const int PointBlankRows = 3;
        private const float PointBlankDepth = 0.2f; // how far into a body the shot aims when the line starts inside it

        private static bool PointBlank(Vector3 start, Vector3 forward, Vector3 eye, ILevelRaycaster level, IAimTargets targets,
            out Vector3 point, out int body)
        {
            point = default;
            body = -1;

            // From the crosshair's line sideways to the eye's and a little past it, first at the crosshair's height (the
            // height on the body stays the player's), then lower down to the eye's: the camera also looks over a head.
            var side = Vector3.Cross(Vector3.up, forward);
            if (side.sqrMagnitude < 1e-6f)
            {
                return false; // straight up or down
            }

            side.Normalize();
            var across = Vector3.Dot(eye - start, side);
            var down = eye - start - side * across;
            across += across < 0f ? -PointBlankBeyond : PointBlankBeyond;
            var steps = Mathf.Min(16, Mathf.CeilToInt(Mathf.Abs(across) / PointBlankStep));
            for (var k = 0; k < PointBlankRows * (steps + 1); k++)
            {
                var row = k / (steps + 1);
                var from = start + down * (row / (PointBlankRows - 1f)) + side * (across * (k % (steps + 1)) / steps);
                if (!targets.Raycast(from, forward, PointBlankReach, out var hit) || !CrowdIds.IsCrowd(hit.EntityId) ||
                    (level != null && level.Raycast(from, forward, hit.Distance, out _)))
                {
                    continue;
                }

                // The shot starts at the eye: only a body that line reaches (it may stand behind another one).
                var aim = from + forward * Mathf.Max(hit.Distance, PointBlankDepth);
                var way = aim - eye;
                var length = way.magnitude;
                if (length > 1e-3f && targets.Raycast(eye, way / length, length + PointBlankDepth, out var reached) &&
                    CrowdIds.IsCrowd(reached.EntityId))
                {
                    point = aim;
                    body = reached.EntityId;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Resolves the aim for a camera at <paramref name="cameraPosition"/> looking along <paramref name="cameraForward"/>
        /// and a shooter whose eye is at <paramref name="eye"/>.
        /// </summary>
        /// <param name="maxRange">Range of the camera ray from its start, and of the eye's shot.</param>
        /// <param name="blockedMargin">The eye's ray counts as blocked only if it hits level geometry more than this
        /// before P (P on a wall is reached by the eye's ray at about the same distance).</param>
        /// <param name="targets">The drawn other players; null = level only.</param>
        /// <remarks>
        /// Point blank the crosshair cannot show what the shooter stands in front of: the camera looks past the shoulder, so a
        /// body an arm's length ahead of the eye is left of the crosshair. When the crosshair has no body on it, the nearest
        /// body within <see cref="PointBlankReach"/> between the crosshair's line and the eye's, at the crosshair's height when
        /// it can, is what the shot goes for. It turns the shot no further than the shoulder offset does, which the server allows.
        /// Zombies only: between players the crosshair alone decides, and a friend beside the shooter is never aimed at.
        /// </remarks>
        public static AimResolution Resolve(Vector3 cameraPosition, Vector3 cameraForward, Vector3 eye, float maxRange,
            float blockedMargin, ILevelRaycaster level, IAimTargets targets)
        {
            var forward = cameraForward.sqrMagnitude > 1e-12f ? cameraForward.normalized : Vector3.forward;
            var t0 = Mathf.Max(0f, Vector3.Dot(eye - cameraPosition, forward));
            var start = cameraPosition + forward * t0;

            var result = new AimResolution { Eye = eye, TargetId = -1 };
            var distance = maxRange;
            if (level != null && level.Raycast(start, forward, maxRange, out var levelDistance) && levelDistance < distance)
            {
                distance = levelDistance;
                result.Surface = AimSurface.Level;
            }

            if (targets != null && targets.Raycast(start, forward, distance, out var hit) && hit.IsHit && hit.Distance <= distance)
            {
                distance = hit.Distance;
                result.Surface = AimSurface.Player;
                result.TargetId = hit.EntityId;
            }

            result.Point = start + forward * distance;
            if (result.Surface != AimSurface.Player && targets != null && targets.ZombieWithin(eye, PointBlankNear) &&
                PointBlank(start, forward, eye, level, targets, out var point, out var body))
            {
                result.Point = point;
                result.Surface = AimSurface.Player;
                result.TargetId = body;
            }

            var toPoint = result.Point - eye;
            var pointDistance = toPoint.magnitude;
            result.Direction = pointDistance > 1e-4f ? toPoint / pointDistance : forward;

            // The shot itself: from the eye, clamped at the first level surface (as the server does).
            result.ShotRange = maxRange;
            if (level != null && level.Raycast(eye, result.Direction, maxRange, out var shotLevel))
            {
                result.ShotRange = shotLevel;
            }

            if (result.ShotRange < pointDistance - blockedMargin)
            {
                result.Blocked = true;
                result.BlockPoint = eye + result.Direction * result.ShotRange;
            }

            return result;
        }
    }
}
