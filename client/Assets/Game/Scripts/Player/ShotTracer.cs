using Game.Core;
using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// Client-only debug tracer of the local player's shots (ADR 003, D5: "fire from muzzle" is visual only): a short line
    /// from a visual muzzle point to where the shot ends (the hit, the blocking wall or the range). Never used for hits;
    /// the shot itself starts at the eye. Sits on the player's graphics child (the grey-box generator adds it with the
    /// committed tracer material); does nothing on the dedicated server.
    /// </summary>
    public sealed class ShotTracer : MonoBehaviour
    {
        [Tooltip("Material of the line (a committed placeholder material). Without one no tracer is drawn.")]
        [SerializeField] private Material _material;

        private LineRenderer _line;
        private float _hideAt;

        /// <summary>
        /// The visual muzzle: the right hand of a humanoid model when there is one, else <paramref name="eye"/> plus
        /// <paramref name="fallbackOffset"/> (x to the shoulder side, y up, z forward along <paramref name="yaw"/>).
        /// </summary>
        public static Vector3 MuzzlePoint(Animator animator, Vector3 eye, float yaw, bool shoulderLeft,
            Vector3 fallbackOffset)
        {
            if (animator != null && animator.isHuman)
            {
                var hand = animator.GetBoneTransform(HumanBodyBones.RightHand);
                if (hand != null)
                {
                    return hand.position;
                }
            }

            var offset = fallbackOffset;
            if (shoulderLeft)
            {
                offset.x = -offset.x;
            }

            return eye + Quaternion.Euler(0f, yaw, 0f) * offset;
        }

        /// <summary>Shows a line from <paramref name="from"/> to <paramref name="to"/> for <paramref name="seconds"/>.</summary>
        public void Show(Vector3 from, Vector3 to, float seconds, float width)
        {
            if (seconds <= 0f || _material == null || GameInfo.IsDedicatedServer)
            {
                return;
            }

            if (_line == null)
            {
                var go = new GameObject("ShotTracerLine");
                go.transform.SetParent(transform, false);
                go.layer = gameObject.layer;
                _line = go.AddComponent<LineRenderer>();
                _line.sharedMaterial = _material;
                _line.useWorldSpace = true;
                _line.positionCount = 2;
                _line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                _line.receiveShadows = false;
            }

            _line.startWidth = width;
            _line.endWidth = width * 0.5f;
            _line.SetPosition(0, from);
            _line.SetPosition(1, to);
            _line.enabled = true;
            _hideAt = Time.time + seconds;
        }

        private void Update()
        {
            if (_line != null && _line.enabled && Time.time >= _hideAt)
            {
                _line.enabled = false;
            }
        }
    }
}
