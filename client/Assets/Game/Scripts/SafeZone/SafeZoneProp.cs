using Game.Core;
using UnityEngine;

namespace Game.SafeZone
{
    /// <summary>
    /// The look of something that stands on the map for good (the stash, the quest giver): the bought art of this PC when the
    /// local registry has it, else the simple shape below it. Only a look: the collider is on this object, on server and clients
    /// alike.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class SafeZoneProp : MonoBehaviour
    {
        public const string StashId = "prop.stash";
        public const string QuestGiverId = "npc.quest_giver";

        [Tooltip("In the asset registry, e.g. prop.stash")]
        public string AssetId = string.Empty;

        [Tooltip("The simple shape, hidden when there is something better")]
        public GameObject Placeholder;

        private void Start()
        {
            if (!GameInfo.IsDedicatedServer)
            {
                Show(AssetRegistry.Resolve(AssetId, null));
            }
        }

        /// <summary>Returns the look, or null when the simple shape stays.</summary>
        internal GameObject Show(AssetRegistry.Entry look)
        {
            if (look == null || look.Prefab == null)
            {
                return null;
            }

            var model = Instantiate(look.Prefab, transform);
            model.name = AssetId;
            model.transform.localPosition = look.Offset;
            model.transform.localRotation = Quaternion.Euler(look.Rotation);
            model.transform.localScale = Vector3.one * look.Scale;
            foreach (var body in model.GetComponentsInChildren<Rigidbody>(true))
            {
                Destroy(body);
            }

            foreach (var part in model.GetComponentsInChildren<Collider>(true))
            {
                part.enabled = false; // the server does not have this model: nobody may bump into it
                Destroy(part);
            }

            var animator = model.GetComponentInChildren<Animator>();
            if (animator != null)
            {
                animator.applyRootMotion = false;
                animator.runtimeAnimatorController = look.Controller != null ? look.Controller : animator.runtimeAnimatorController;
                animator.avatar = look.Avatar != null ? look.Avatar : animator.avatar;
            }

            if (Placeholder != null)
            {
                Placeholder.SetActive(false);
            }

            return model;
        }
    }
}
