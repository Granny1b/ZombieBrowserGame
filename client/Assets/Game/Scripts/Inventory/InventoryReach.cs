using Game.Net;
using UnityEngine;

namespace Game.Inventory
{
    /// <summary>How far a player can reach (ADR 007 I8): the same rule for the prompt and for the server.</summary>
    public static class InventoryReach
    {
        public const float Metres = 2.5f;

        /// <summary>A client offers a little less than the server allows: it may be a step ahead of the server.</summary>
        public const float ClientMetres = 2.2f;

        // An item lies on the floor or a table: the ray ends just above it, and what it lies on does not count.
        private const float AboveItem = 0.15f;
        private const float Slack = 0.2f;

        public static bool InReach(Vector3 feet, Vector3 eye, Vector3 item, float metres)
        {
            if ((item - feet).sqrMagnitude > metres * metres)
            {
                return false;
            }

            var to = item + Vector3.up * AboveItem - eye;
            var distance = to.magnitude;
            return distance <= Slack ||
                   !Physics.Raycast(eye, to / distance, distance - Slack, GameLayers.LevelMask, QueryTriggerInteraction.Ignore);
        }
    }
}
