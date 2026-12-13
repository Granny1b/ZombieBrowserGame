using Game.Core;
using Game.Net;
using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// Third-person over-the-shoulder camera for the local player. Follows the smoothed graphics transform (so it
    /// does not jitter with the 30 Hz simulation) and takes yaw/pitch straight from the input sampler every frame
    /// (so turning feels immediate). Sits on the main camera (the grey-box generator adds it with its
    /// <see cref="ThirdPersonCameraDefinition"/>; <see cref="Follow"/> adds it with default values if missing).
    /// Collision only sees level geometry (<see cref="GameLayers.LevelMask"/>), never players, so the camera does not
    /// pop in when someone walks behind you. Disabled on the dedicated server, which boots the same scene.
    /// </summary>
    public sealed class PlayerFollowCamera : MonoBehaviour
    {
        [SerializeField] private ThirdPersonCameraDefinition _definition;

        private Transform _target;
        private PlayerInputSampler _look;

        /// <summary>The values in use: the definition's, or the Phase 1 defaults without one.</summary>
        public ThirdPersonCameraSettings Settings =>
            _definition != null ? _definition.Settings : ThirdPersonCameraSettings.Default;

        /// <summary>Makes the main camera follow <paramref name="target"/>, looking where <paramref name="look"/> points.</summary>
        public static void Follow(Transform target, PlayerInputSampler look)
        {
            var camera = Camera.main;
            if (camera == null)
            {
                Debug.LogWarning("[Player] No main camera to follow the local player with.");
                return;
            }

            if (!camera.TryGetComponent<PlayerFollowCamera>(out var follow))
            {
                follow = camera.gameObject.AddComponent<PlayerFollowCamera>();
                Debug.LogWarning("[Player] The main camera has no PlayerFollowCamera; using default camera values " +
                                 "(regenerate the scene with Tools > Setup > Create Grey-Box Scene).");
            }

            follow._target = target;
            follow._look = look;
        }

        private void Awake()
        {
            // The dedicated server boots the same scene (so the main camera exists there), but has no local player
            // and must not spend time on the camera: switch it off.
            if (GameInfo.IsDedicatedServer)
            {
                enabled = false;
            }
        }

        private void LateUpdate()
        {
            if (_target == null || _look == null)
            {
                return;
            }

            var settings = Settings;
            var rotation = Quaternion.Euler(_look.Pitch, _look.Yaw, 0f);
            var pivot = _target.position + settings.PivotOffset;
            var desired = pivot + rotation * settings.CameraOffset;

            // Pull the camera in front of level geometry between the player and the camera (players are ignored).
            var toCamera = desired - pivot;
            if (Physics.SphereCast(pivot, settings.CollisionRadius, toCamera.normalized, out var hit, toCamera.magnitude,
                    GameLayers.LevelMask, QueryTriggerInteraction.Ignore))
            {
                desired = pivot + toCamera.normalized * Mathf.Max(hit.distance, settings.MinDistance);
            }

            transform.SetPositionAndRotation(desired, rotation);
        }
    }
}
