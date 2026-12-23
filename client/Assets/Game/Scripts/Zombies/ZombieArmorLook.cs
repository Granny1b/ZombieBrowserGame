using System.Collections.Generic;
using Game.Core;
using UnityEngine;

namespace Game.Zombies
{
    /// <summary>
    /// The armor on a registry prefab (ADR 015): the child <c>Armor_Helmet</c> under the head is worn or not, and drops when
    /// the server says it came off. The other plain renderers on the bones (vest, pouches) are only looks and stay on.
    /// All of it hangs on the bones, which stand still while the body is drawn as a baked pose (ADR 026).
    /// </summary>
    public sealed class ZombieArmorLook
    {
        public const string HelmetName = "Armor_Helmet";

        /// <summary>The sound of a shot on a helmet; a machine without it hears the one of a shot on a wall.</summary>
        public const string ClangSound = "sfx.hit.helmet";

        private readonly Transform _root;
        private readonly Transform _helmet;
        private readonly Renderer[] _small;
        private readonly MeshFilter[] _filters;
        private readonly Mesh[] _originals;

        public ZombieArmorLook(Transform root)
        {
            _root = root;
            _helmet = Find(root, HelmetName);
            var small = new List<Renderer>();
            foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                var isHelmet = _helmet != null && renderer.transform.IsChildOf(_helmet);
                if (!isHelmet && renderer.transform != root && renderer.bounds.size.magnitude < SmallPiece) small.Add(renderer);
            }

            _small = small.ToArray();
            _filters = root.GetComponentsInChildren<MeshFilter>(true);
            _originals = System.Array.ConvertAll(_filters, f => f.sharedMesh);
        }

        /// <summary>Pouches, straps and badges up to this size (the diagonal, metres) are not drawn far away.</summary>
        private const float SmallPiece = 0.45f;

        /// <summary>Each piece is a draw call of its own, and a horde of soldiers has hundreds.</summary>
        public void SetDetail(bool near)
        {
            foreach (var renderer in _small) renderer.forceRenderingOff = !near;
        }

        /// <summary>The meshes of a detail level, 0 = the original. Never whether a piece is worn.</summary>
        public void SetMeshes(ZombieMeshBank bank, int level)
        {
            if (!bank) return;
            for (var i = 0; i < _filters.Length; i++) _filters[i].sharedMesh = bank.GearFor(_originals[i], level);
        }

        public bool HasHelmet => _helmet != null;

        /// <summary>It appears as it is now, without any effect.</summary>
        public void Show(bool helmet)
        {
            if (_helmet != null) _helmet.gameObject.SetActive(helmet);
        }

        /// <summary>The helmet came off just now: it flies off the head along <paramref name="direction"/>.</summary>
        /// <param name="debris">False when nobody is near enough to see it fall.</param>
        public void Drop(Vector3 direction, float seconds, bool debris)
        {
            if (_helmet == null || !_helmet.gameObject.activeSelf)
            {
                return;
            }

            if (debris && seconds > 0f && Application.isPlaying)
            {
                DetachedZombiePart.Throw(_helmet, _root.position.y, direction * 1.6f + Vector3.up * 2.4f,
                    Vector3.Cross(Vector3.up, direction) * 420f + Vector3.up * 160f, seconds);
            }

            _helmet.gameObject.SetActive(false);
        }

        public static void Clang(Vector3 at, float gain)
        {
            if (GameAudio.Has(ClangSound)) GameAudio.Play(ClangSound, at, gain);
            else GameAudio.Play("sfx.impact.world", at, gain, 1.5f);
        }

        private static Transform Find(Transform from, string name)
        {
            foreach (var child in from.GetComponentsInChildren<Transform>(true))
            {
                if (child.name == name) return child;
            }

            return null;
        }
    }
}
