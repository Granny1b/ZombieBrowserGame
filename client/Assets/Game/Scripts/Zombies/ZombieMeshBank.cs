using System;
using UnityEngine;

namespace Game.Zombies
{
    /// <summary>
    /// The lighter meshes of one zombie type (ADR 026), next to its prefab in the registry entry's <c>Data</c>. Built from
    /// bought art into the git-ignored local registry; without one, or where a mesh is missing, the original is drawn.
    /// </summary>
    public sealed class ZombieMeshBank : ScriptableObject
    {
        /// <summary>Levels 1 to 3; level 0 is the prefab's own mesh.</summary>
        public const int Levels = 3;

        /// <summary>The parts in <see cref="ZombiePart"/> order, then the whole body.</summary>
        public const int Slots = ZombieAnatomy.Count + 1;

        /// <summary>How many bones move a vertex at a level. The meshes hold no more than that.</summary>
        public static int BonesPerVertex(int level) => level < 2 ? 2 : 1;

        [Serializable]
        public struct Gear
        {
            [Tooltip("The mesh in the prefab that the others stand in for.")]
            public Mesh Original;
            public Mesh[] Lighter;
        }

        [SerializeField] private Mesh[] _bodies = Array.Empty<Mesh>();
        [SerializeField] private Gear[] _gear = Array.Empty<Gear>();

        [Tooltip("Vertices of the original of each style and part: how a body knows that these meshes are its own.")]
        [SerializeField] private int[] _originals = Array.Empty<int>();

        /// <summary>
        /// Whether these are the lighter meshes of that body: the prefab behind a zombie type can be switched while the entry
        /// keeps the bank of the old one. <paramref name="originals"/>: its own meshes, by <see cref="Index"/> of level 1.
        /// </summary>
        public bool Fits(Mesh[] originals)
        {
            if (originals.Length != _originals.Length) return false;
            for (var i = 0; i < originals.Length; i++)
            {
                if ((originals[i] != null ? originals[i].vertexCount : 0) != _originals[i]) return false;
            }

            return true;
        }

        /// <summary>Null when the original stays.</summary>
        public Mesh Body(int level, int style, int slot)
        {
            var at = Index(level, style, slot);
            return level > 0 && level <= Levels && at < _bodies.Length ? _bodies[at] : null;
        }

        public Mesh GearFor(Mesh original, int level)
        {
            if (level > 0 && original != null)
            {
                foreach (var gear in _gear)
                {
                    if (gear.Original == original && level <= gear.Lighter.Length && gear.Lighter[level - 1] != null) return gear.Lighter[level - 1];
                }
            }

            return original;
        }

        public static int Index(int level, int style, int slot) => ((level - 1) * ZombieAnatomy.Styles + style) * Slots + slot;

#if UNITY_EDITOR
        public void Configure(Mesh[] originals, Mesh[] bodies, Gear[] gear)
        {
            _originals = Array.ConvertAll(originals, mesh => mesh != null ? mesh.vertexCount : 0);
            _bodies = bodies;
            _gear = gear;
        }
#endif
    }
}
