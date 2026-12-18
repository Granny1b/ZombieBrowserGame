using System.Collections.Generic;
using UnityEngine;

namespace Game.SafeZone
{
    /// <summary>Somebody to ask about missions (ADR 020 Z7). Its place is where its feet are. Only clients use it.</summary>
    [DisallowMultipleComponent]
    public sealed class QuestGiver : MonoBehaviour
    {
        [Tooltip("What players read")]
        public string Name = string.Empty;

        private static readonly List<QuestGiver> Here = new List<QuestGiver>();

        /// <summary>Those of the loaded map.</summary>
        public static IReadOnlyList<QuestGiver> All => Here;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Here.Clear();

        private void OnEnable() => Here.Add(this);

        private void OnDisable() => Here.Remove(this);

        private void OnDrawGizmos()
        {
            Gizmos.color = new Color(0.4f, 0.8f, 1f);
            Gizmos.DrawWireSphere(transform.position + Vector3.up * 2.2f, 0.25f);
        }
    }
}
