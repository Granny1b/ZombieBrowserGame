using System.Collections.Generic;
using Game.Core;
using UnityEngine;

namespace Game.Zombies
{
    /// <summary>
    /// The armor on a registry prefab (ADR 015): the child <c>Armor_Helmet</c> under the head is worn or not, and drops when
    /// the server says it came off. The other plain renderers on the bones (vest, pouches) are only looks and stay on.
    /// While the body is drawn as a baked pose the bones keep moving under it, so the gear is held to the pose that is shown.
    /// </summary>
    public sealed class ZombieArmorLook
    {
        public const string HelmetName = "Armor_Helmet";

        /// <summary>The sound of a shot on a helmet; a machine without it hears the one of a shot on a wall.</summary>
        public const string ClangSound = "sfx.hit.helmet";

        private struct Piece
        {
            public Transform Transform;
            public Vector3 LocalPosition;
            public Quaternion LocalRotation;

            /// <summary>Where it was on the body when that pose was baked.</summary>
            public Vector3 HeldPosition;
            public Quaternion HeldRotation;
        }

        private readonly Transform _root;
        private readonly Transform _helmet;
        private readonly Piece[] _pieces;
        private readonly Renderer[] _small;
        private int _bake = -1;

        public ZombieArmorLook(Transform root)
        {
            _root = root;
            _helmet = Find(root, HelmetName);
            var pieces = new List<Piece>();
            Collect(root, pieces);
            _pieces = pieces.ToArray();
            var small = new List<Renderer>();
            foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                var isHelmet = _helmet != null && renderer.transform.IsChildOf(_helmet);
                if (!isHelmet && renderer.transform != root && renderer.bounds.size.magnitude < SmallPiece) small.Add(renderer);
            }

            _small = small.ToArray();
        }

        /// <summary>Pouches, straps and badges up to this size (the diagonal, metres) are not drawn far away.</summary>
        private const float SmallPiece = 0.45f;

        /// <summary>Each piece is a draw call of its own, and a horde of soldiers has hundreds.</summary>
        public void SetDetail(bool near)
        {
            foreach (var renderer in _small) renderer.forceRenderingOff = !near;
        }

        public bool HasHelmet => _helmet != null;

        /// <summary>It appears as it is now, without any effect.</summary>
        public void Show(bool helmet)
        {
            Release();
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

        /// <summary>Every frame, after the body has its place and perhaps a new baked pose.</summary>
        public void Follow(ModularZombie body)
        {
            if (!body.Frozen)
            {
                Release();
                return;
            }

            if (_pieces.Length == 0)
            {
                return;
            }

            var fresh = _bake != body.Bakes;
            if (fresh)
            {
                Release();
                _bake = body.Bakes;
            }

            var turn = _root.rotation;
            for (var i = 0; i < _pieces.Length; i++)
            {
                ref var piece = ref _pieces[i];
                if (fresh)
                {
                    piece.HeldPosition = _root.InverseTransformPoint(piece.Transform.position);
                    piece.HeldRotation = Quaternion.Inverse(turn) * piece.Transform.rotation;
                }
                else
                {
                    piece.Transform.SetPositionAndRotation(_root.TransformPoint(piece.HeldPosition), turn * piece.HeldRotation);
                }
            }
        }

        /// <summary>Back onto the bones.</summary>
        public void Release()
        {
            if (_bake < 0)
            {
                return;
            }

            _bake = -1;
            foreach (var piece in _pieces)
            {
                piece.Transform.localPosition = piece.LocalPosition;
                piece.Transform.localRotation = piece.LocalRotation;
            }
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

        /// <summary>The topmost objects without a skin that hold the plain renderers: the helmet and the body kit, not their parts.</summary>
        private static void Collect(Transform root, List<Piece> pieces)
        {
            var bones = new HashSet<Transform> { root };
            foreach (var skin in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                bones.UnionWith(skin.bones);
            }

            foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (renderer.transform == root) continue;
                var top = renderer.transform;
                while (!bones.Contains(top.parent))
                {
                    top = top.parent;
                }

                var known = false;
                foreach (var piece in pieces) known |= piece.Transform == top;
                if (!known)
                {
                    pieces.Add(new Piece { Transform = top, LocalPosition = top.localPosition, LocalRotation = top.localRotation });
                }
            }
        }
    }
}
