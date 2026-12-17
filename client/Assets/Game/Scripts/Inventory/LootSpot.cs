using UnityEngine;

namespace Game.Inventory
{
    /// <summary>
    /// A place on the map where loot appears (ADR 007 I6). Only a marker: the server reads it at start, and client builds
    /// do not contain it (<c>LootSceneProcessor</c>).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class LootSpot : MonoBehaviour
    {
        [Tooltip("The loot table, e.g. loot.house")]
        public string TableId = "loot.house";

        [Range(1, 4), Tooltip("Zone tier: 1 = countryside, 4 = military base.")]
        public int Tier = 1;

        [Min(0), Tooltip("Slots of a crate. 0 = the loot lies on the ground around the marker.")]
        public int CrateSlots;

        [Min(0.1f), Tooltip("Ground loot is spread over this distance, metres.")]
        public float SpreadM = 1.2f;

        /// <summary>Editor: the Loot Editor draws the spots itself while it is open.</summary>
        public static bool HideGizmos { get; set; }

        private void OnDrawGizmos()
        {
            if (HideGizmos)
            {
                return;
            }

            Gizmos.color = CrateSlots > 0 ? new Color(0.9f, 0.6f, 0.2f) : new Color(0.3f, 0.8f, 0.4f);
            if (CrateSlots > 0)
            {
                Gizmos.DrawWireCube(transform.position + Vector3.up * 0.3f, new Vector3(1f, 0.6f, 0.6f));
            }
            else
            {
                Gizmos.DrawWireSphere(transform.position + Vector3.up * 0.1f, SpreadM);
            }
        }
    }
}
