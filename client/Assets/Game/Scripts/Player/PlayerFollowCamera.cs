using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// Third-person over-the-shoulder camera for the local player. Follows the smoothed graphics transform (so it
    /// does not jitter with the 30 Hz simulation) and takes yaw/pitch straight from the input sampler every frame
    /// (so turning feels immediate). Sits on the main camera; added by <see cref="Follow"/>.
    /// </summary>
    public sealed class PlayerFollowCamera : MonoBehaviour
    {
        [SerializeField] private Vector3 _pivotOffset = new Vector3(0f, 1.6f, 0f);
        [SerializeField] private Vector3 _cameraOffset = new Vector3(0.6f, 0.3f, -4f);
        [SerializeField] private float _collisionRadius = 0.2f;

        private Transform _target;
        private PlayerInputSampler _look;

        /// <summary>Makes the main camera follow <paramref name="target"/>, looking where <paramref name="look"/> points.</summary>
        public static void Follow(Transform target, PlayerInputSampler look)
        {
            var camera = Camera.main;
            if (camera == null)
            {
                Debug.LogWarning("[Player] No main camera to follow the local player with.");
                return;
            }

            var follow = camera.GetComponent<PlayerFollowCamera>();
            if (follow == null)
            {
                follow = camera.gameObject.AddComponent<PlayerFollowCamera>();
            }

            follow._target = target;
            follow._look = look;
        }

        private void LateUpdate()
        {
            if (_target == null || _look == null)
            {
                return;
            }

            var rotation = Quaternion.Euler(_look.Pitch, _look.Yaw, 0f);
            var pivot = _target.position + _pivotOffset;
            var desired = pivot + rotation * _cameraOffset;

            // Pull the camera in front of walls between the player and the camera.
            var toCamera = desired - pivot;
            if (Physics.SphereCast(pivot, _collisionRadius, toCamera.normalized, out var hit, toCamera.magnitude,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                desired = pivot + toCamera.normalized * Mathf.Max(hit.distance, 0.3f);
            }

            transform.SetPositionAndRotation(desired, rotation);
        }
    }
}
