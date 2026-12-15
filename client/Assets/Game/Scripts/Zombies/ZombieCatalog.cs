using System;
using Game.Core;
using Game.Net;
using UnityEngine;

namespace Game.Zombies
{
    /// <summary>
    /// The zombie types in wire order (append, never reorder), loaded from <c>Resources</c> by server and clients, so no
    /// scene or prefab has to reference it. Only committed content is referenced here; licensed looks come through
    /// <see cref="ZombieDefinition.AssetId"/> and the local registry override.
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Zombie Catalog", fileName = "ZombieCatalog")]
    public sealed class ZombieCatalog : ScriptableObject
    {
        public const string ResourcePath = "ZombieCatalog";

        [SerializeField] private ZombieDefinition[] _definitions = Array.Empty<ZombieDefinition>();

        [Tooltip("The committed asset registry (blood effects, placeholders).")]
        [SerializeField] private AssetRegistry _assets;

        [Tooltip("The grey-box body's material, used when the registry has no prefab for a zombie.")]
        [SerializeField] private Material _placeholder;

        private static ZombieCatalog _active;

        public ZombieDefinition[] Definitions => _definitions;
        public AssetRegistry Assets => _assets;
        public Material Placeholder => _placeholder;

        public static ZombieCatalog Active => _active != null ? _active : _active = Resources.Load<ZombieCatalog>(ResourcePath);

        public ZombieDefinition Get(int index) =>
            index >= 0 && index < _definitions.Length ? _definitions[index] : null;

        public int IndexOf(string id) => Array.FindIndex(_definitions, d => d != null && d.Id == id);

        /// <summary>Makes the hit shapes of every type known to the shared hit maths (both sides call it once).</summary>
        public void RegisterHitShapes() => RegisterHitShapes(_definitions);

        public static void RegisterHitShapes(ZombieDefinition[] definitions)
        {
            for (var i = 0; i < definitions.Length && i < ZombieHitShapes.MaxDefinitions; i++)
            {
                if (definitions[i] == null)
                {
                    continue;
                }

                for (var stance = ZombieStance.Stand; stance <= ZombieStance.Crawl; stance++)
                {
                    HitBodies.Set(ZombieHitShapes.Body(i, stance),
                        ZombieHitShapes.Build(definitions[i].Settings.Capsules(stance)));
                }
            }
        }

        public uint ComputeHash()
        {
            var hash = StableHash.Begin();
            foreach (var definition in _definitions)
            {
                hash = StableHash.Add(hash, definition != null ? definition.ComputeHash() : 0u);
            }

            return hash;
        }

#if UNITY_EDITOR
        public void Configure(ZombieDefinition[] definitions, AssetRegistry assets, Material placeholder)
        {
            _definitions = definitions;
            _assets = assets;
            _placeholder = placeholder;
        }
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => _active = null;
    }
}
