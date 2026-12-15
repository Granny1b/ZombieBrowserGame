using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Weapons
{
    /// <summary>
    /// How a weapon model sits in the hands (ADR 005 W13, W18): grip, support hand, muzzle, ADS offset and FOV, and the
    /// names of the moving children. Client-only presentation, committed and <b>not</b> hashed (a visual tweak never
    /// changes the content hash). One entry per model asset id <b>and</b> resolved prefab, because a placeholder gun and a
    /// local Synty mesh need different offsets: <see cref="PrefabName"/> empty = the placeholder; otherwise the name of the
    /// local override's prefab (a name only, never a GUID or path of a paid asset). Used from round 3 (hand IK).
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Weapons/Weapon Visual", fileName = "visual.weapon.new")]
    public sealed class WeaponVisualDefinition : ScriptableObject
    {
        /// <summary>One model and prefab.</summary>
        [Serializable]
        public struct Entry
        {
            [Tooltip("The weapon's model asset id (WeaponDefinition.ModelId).")]
            public string ModelId;

            [Tooltip("Name of the resolved prefab; empty = the committed placeholder.")]
            public string PrefabName;

            [Tooltip("Grip point in the right hand's space, metres.")]
            public Vector3 GripPosition;

            public Vector3 GripEuler;

            [Tooltip("Support-hand target in the weapon's space, metres (none for one-handed weapons).")]
            public bool HasSupportHand;

            public Vector3 SupportHandPosition;
            public Vector3 SupportHandEuler;

            [Tooltip("Muzzle point in the weapon's space, metres (tracers and flashes start here).")]
            public Vector3 MuzzlePosition;

            [Tooltip("Sight line offset while aiming, metres.")]
            public Vector3 AdsOffset;

            [Tooltip("Camera field of view while aiming down sights, degrees.")]
            public float AdsFov;

            [Tooltip("Children animated procedurally (empty = none).")]
            public string SlideChild;

            public string BoltChild;
            public string MagazineChild;
        }

        public Entry[] Entries = Array.Empty<Entry>();

        /// <summary>The entry of <paramref name="modelId"/> for <paramref name="prefabName"/>, else its placeholder entry.</summary>
        public bool TryFind(string modelId, string prefabName, out Entry entry)
        {
            var found = false;
            entry = default;
            foreach (var e in Entries ?? Array.Empty<Entry>())
            {
                if (e.ModelId != modelId)
                {
                    continue;
                }

                if ((e.PrefabName ?? string.Empty) == (prefabName ?? string.Empty))
                {
                    entry = e;
                    return true;
                }

                if (string.IsNullOrEmpty(e.PrefabName) && !found)
                {
                    entry = e;
                    found = true;
                }
            }

            return found;
        }

        public List<string> Validate()
        {
            var problems = new List<string>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in Entries ?? Array.Empty<Entry>())
            {
                if (string.IsNullOrEmpty(e.ModelId))
                {
                    problems.Add("An entry has no model id.");
                    continue;
                }

                if (!keys.Add(e.ModelId + "|" + e.PrefabName))
                {
                    problems.Add($"{e.ModelId} / '{e.PrefabName}': listed twice.");
                }

                if (e.AdsFov < 0f || e.AdsFov > 120f)
                {
                    problems.Add($"{e.ModelId}: ADS FOV {e.AdsFov} must be 0..120 degrees (0 = the camera's aim FOV).");
                }

                if (e.PrefabName != null && (e.PrefabName.Contains("/") || e.PrefabName.Contains("\\")))
                {
                    problems.Add($"{e.ModelId}: prefab name '{e.PrefabName}' must be a name, not a path.");
                }
            }

            return problems;
        }
    }
}
