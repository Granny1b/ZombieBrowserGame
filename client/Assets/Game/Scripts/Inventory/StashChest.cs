using UnityEngine;

namespace Game.Inventory
{
    /// <summary>
    /// A chest in a safe zone that opens the stash (ADR 020 Z4): for every player the own one. Only a marker, read by the server
    /// at start; the chest itself holds nothing.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class StashChest : MonoBehaviour
    {
        [Min(0f), Tooltip("Where hands reach it, metres above this object: its lid. Lower down its own sides would be in the way.")]
        public float LidHeight = 0.8f;

        public Vector3 Place => transform.position + Vector3.up * LidHeight;

        private void OnDrawGizmos()
        {
            Gizmos.color = new Color(0.4f, 0.8f, 1f);
            Gizmos.DrawWireCube(transform.position + Vector3.up * (LidHeight / 2f), new Vector3(1.2f, LidHeight, 0.7f));
        }
    }
}
