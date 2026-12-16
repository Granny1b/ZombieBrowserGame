using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Core
{
    /// <summary>
    /// Maps asset IDs (<c>character.player</c>, later <c>weapon.ak47</c>, <c>zombie.walker_01</c>) to visuals
    /// (roadmap section 6). Two registries take part:
    /// <list type="bullet">
    /// <item>the <b>committed</b> registry (<c>Assets/Game/Content/AssetRegistry.asset</c>), referenced by whatever
    /// spawns the visual. It maps IDs to committed placeholders; an entry without a prefab means "keep the placeholder
    /// that is built into the prefab" (the player's capsule).</item>
    /// <item>the <b>local override</b>, a git-ignored asset at <c>Assets/AssetRegistry/Local/Resources/</c>
    /// (<see cref="LocalOverrideResourcePath"/>), created on the owner's PC by
    /// <c>Tools &gt; Setup &gt; Create Local Asset Registry</c>. It maps the same IDs to paid art (Synty). Nothing
    /// committed references it: it reaches client builds only because it sits in a <c>Resources</c> folder, and
    /// <c>BuildTools.BuildLinuxServer</c> moves that folder aside for server builds.</item>
    /// </list>
    /// <see cref="Resolve(string, AssetRegistry)"/> returns the override's entry when the override has the ID, else the
    /// committed entry, else null. Clean clones and CI have no override and get the placeholders.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Asset Registry", fileName = "AssetRegistry")]
    public sealed class AssetRegistry : ScriptableObject
    {
        /// <summary><c>Resources.Load</c> path of the local override (git-ignored, see the class summary).</summary>
        public const string LocalOverrideResourcePath = "AssetRegistryLocal";

        /// <summary>The player character's visual.</summary>
        public const string PlayerCharacterId = "character.player";

        /// <summary>One ID and its visual.</summary>
        [Serializable]
        public sealed class Entry
        {
            [Tooltip("Stable asset ID, e.g. character.player. Lower case, dot separated.")]
            public string Id;

            [Tooltip("The visual to instantiate. None = keep the placeholder built into the spawning prefab.")]
            public GameObject Prefab;

            [Tooltip("Optional: Animator Controller to put on the instance's Animator (characters).")]
            public RuntimeAnimatorController Controller;

            [Tooltip("Optional: Avatar for the instance's Animator (a Humanoid character model).")]
            public Avatar Avatar;

            [Tooltip("Optional: data instead of a prefab (a recorded body motion, motion.*).")]
            public ScriptableObject Data;

            [Tooltip("Local position of the instance under its parent, metres (feet at the parent's origin = 0).")]
            public Vector3 Offset;

            [Tooltip("Local rotation of the instance, degrees (the model should face +Z).")]
            public Vector3 Rotation;

            [Tooltip("Uniform local scale of the instance.")]
            public float Scale = 1f;
        }

        [SerializeField] private List<Entry> _entries = new List<Entry>();

        private static AssetRegistry _localOverride;
        private static bool _localOverrideLoaded;

        public IReadOnlyList<Entry> Entries => _entries;

        /// <summary>The entry with <paramref name="id"/> (ordinal comparison), or false.</summary>
        public bool TryGet(string id, out Entry entry)
        {
            if (!string.IsNullOrEmpty(id))
            {
                foreach (var e in _entries)
                {
                    if (e != null && string.Equals(e.Id, id, StringComparison.Ordinal))
                    {
                        entry = e;
                        return true;
                    }
                }
            }

            entry = null;
            return false;
        }

        /// <summary>Adds or replaces the entry with <paramref name="entry"/>'s ID (editor tools and tests).</summary>
        public void Set(Entry entry)
        {
            if (entry == null || string.IsNullOrEmpty(entry.Id))
            {
                throw new ArgumentException("An entry needs an ID.", nameof(entry));
            }

            for (var i = 0; i < _entries.Count; i++)
            {
                if (_entries[i] != null && string.Equals(_entries[i].Id, entry.Id, StringComparison.Ordinal))
                {
                    _entries[i] = entry;
                    return;
                }
            }

            _entries.Add(entry);
        }

        /// <summary>Problems a designer must fix: empty or duplicate IDs, a non-positive scale. Empty when valid.</summary>
        public List<string> Validate()
        {
            var problems = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < _entries.Count; i++)
            {
                var e = _entries[i];
                if (e == null || string.IsNullOrWhiteSpace(e.Id))
                {
                    problems.Add($"Entry {i} has no ID.");
                    continue;
                }

                if (!seen.Add(e.Id))
                {
                    problems.Add($"ID '{e.Id}' is listed more than once.");
                }

                if (!(e.Scale > 0f))
                {
                    problems.Add($"'{e.Id}': scale must be positive.");
                }
            }

            return problems;
        }

        /// <summary>
        /// The resolve rule, pure: the override's entry when it has <paramref name="id"/> (even one without a prefab,
        /// which deliberately keeps the placeholder), else the committed entry, else null.
        /// </summary>
        public static Entry Resolve(string id, AssetRegistry committed, AssetRegistry localOverride)
        {
            if (localOverride != null && localOverride.TryGet(id, out var overridden))
            {
                return overridden;
            }

            return committed != null && committed.TryGet(id, out var entry) ? entry : null;
        }

        /// <summary><see cref="Resolve(string, AssetRegistry, AssetRegistry)"/> with this process's <see cref="LocalOverride"/>.</summary>
        public static Entry Resolve(string id, AssetRegistry committed) => Resolve(id, committed, LocalOverride);

        /// <summary>
        /// The git-ignored local override, loaded once from <c>Resources</c>; null in clean clones, CI builds and the
        /// dedicated server build (which is built without it).
        /// </summary>
        public static AssetRegistry LocalOverride
        {
            get
            {
                if (!_localOverrideLoaded)
                {
                    _localOverride = Resources.Load<AssetRegistry>(LocalOverrideResourcePath);
                    _localOverrideLoaded = true;
                }

                return _localOverride;
            }
        }

        /// <summary>Forget the loaded override (tests, and editor tools after creating or deleting it).</summary>
        public static void ResetLocalOverrideCache()
        {
            _localOverride = null;
            _localOverrideLoaded = false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => ResetLocalOverrideCache();
    }
}
