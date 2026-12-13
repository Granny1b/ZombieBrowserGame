using Game.Core;
using UnityEngine;

namespace Game.Player
{
    /// <summary>
    /// The character's look, resolved by asset ID (roadmap section 6, ADR 003 D1). Sits on the player's graphics child.
    /// On a client it resolves <see cref="_assetId"/> through <see cref="AssetRegistry.Resolve(string, AssetRegistry)"/>:
    /// with a prefab (the git-ignored local override on the owner's PC maps <c>character.player</c> to a Synty
    /// character) it instantiates it under this transform (feet at the origin, facing +Z, the entry's offset, rotation
    /// and scale), hides the placeholder objects (the capsule's Body and Visor), strips colliders and rigid bodies from
    /// the instance, puts it on this object's layer, and sets up its Animator (the entry's controller and avatar,
    /// root motion off, <see cref="AnimatorCullingMode.CullUpdateTransforms"/>) for the <see cref="PlayerAnimationDriver"/>.
    /// Without a prefab (clean clones, CI, the committed registry) the placeholder stays and nothing is animated.
    /// Never on the dedicated server: no model, no Animator there; hitboxes are the analytic capsule layout either way.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CharacterVisual : MonoBehaviour
    {
        [Tooltip("The committed registry (Assets/Game/Content/AssetRegistry.asset). The local override is found at run time.")]
        [SerializeField] private AssetRegistry _registry;

        [Tooltip("Asset ID of this character's visual.")]
        [SerializeField] private string _assetId = AssetRegistry.PlayerCharacterId;

        [Tooltip("Placeholder objects hidden when the ID resolves to a prefab (the capsule's Body and Visor).")]
        [SerializeField] private GameObject[] _placeholder = new GameObject[0];

        [Tooltip("Receives the instance's Animator. Optional.")]
        [SerializeField] private PlayerAnimationDriver _driver;

        private bool _built;

        /// <summary>The instantiated model, or null while the placeholder is shown.</summary>
        public GameObject Instance { get; private set; }

        /// <summary>The instance's Animator, or null.</summary>
        public Animator Animator { get; private set; }

        public string AssetId => _assetId;

        private void Awake() => EnsureBuilt();

        /// <summary>
        /// Builds the visual once (idempotent). The netcode adapter calls it from its own Awake too, so the model's
        /// renderers exist before it collects them for hiding.
        /// </summary>
        public void EnsureBuilt()
        {
            if (_built)
            {
                return;
            }

            _built = true;
            if (GameInfo.IsDedicatedServer)
            {
                return;
            }

            var entry = AssetRegistry.Resolve(_assetId, _registry);
            if (entry == null || entry.Prefab == null)
            {
                return; // the placeholder stays
            }

            var instance = Instantiate(entry.Prefab, transform, false);
            instance.name = entry.Prefab.name;
            var t = instance.transform;
            t.localPosition = entry.Offset;
            t.localRotation = Quaternion.Euler(entry.Rotation);
            t.localScale = Vector3.one * (entry.Scale > 0f ? entry.Scale : 1f);

            // Visual only: nothing in it may collide, be hit or move the body.
            foreach (var body in instance.GetComponentsInChildren<Rigidbody>(true))
            {
                Destroy(body);
            }

            foreach (var collider in instance.GetComponentsInChildren<Collider>(true))
            {
                Destroy(collider);
            }

            SetLayer(t, gameObject.layer);

            var animator = instance.GetComponentInChildren<Animator>(true);
            if (animator == null && (entry.Controller != null || entry.Avatar != null))
            {
                animator = instance.AddComponent<Animator>();
            }

            if (animator != null)
            {
                if (entry.Avatar != null)
                {
                    animator.avatar = entry.Avatar;
                }

                if (entry.Controller != null)
                {
                    animator.runtimeAnimatorController = entry.Controller;
                }

                animator.applyRootMotion = false; // the simulation moves the player, never the clips
                animator.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
            }

            foreach (var placeholder in _placeholder)
            {
                if (placeholder != null)
                {
                    placeholder.SetActive(false);
                }
            }

            Instance = instance;
            Animator = animator;
            if (_driver == null)
            {
                _driver = GetComponent<PlayerAnimationDriver>();
            }

            if (_driver != null)
            {
                _driver.Animator = animator;
            }
        }

        private static void SetLayer(Transform t, int layer)
        {
            t.gameObject.layer = layer;
            for (var i = 0; i < t.childCount; i++)
            {
                SetLayer(t.GetChild(i), layer);
            }
        }
    }
}
