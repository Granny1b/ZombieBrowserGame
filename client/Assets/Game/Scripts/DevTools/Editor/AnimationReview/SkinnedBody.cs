using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace Game.DevTools.AnimationReview
{
    /// <summary>The skinned character and the weapon as triangles of one frame: hand parts, the body without its hands, the weapon.</summary>
    public sealed class SkinnedBody
    {
        private const int Palm = 0, Thumb = 1, Index = 2, Fingers = 3;

        private readonly SkinnedMeshRenderer _renderer;
        private readonly Mesh _baked = new Mesh();
        private readonly int[] _region; // per vertex: -1 body, 0-3 right hand, 4-7 left hand
        private readonly string[] _boneName;
        private readonly int[] _triangles;
        private readonly List<Vector3> _vertices = new List<Vector3>();
        private readonly MeshProbe _body = new MeshProbe();
        private readonly List<string> _bodyPart = new List<string>();
        private readonly MeshProbe _weapon = new MeshProbe();
        private readonly List<Vector3> _weaponPoints = new List<Vector3>();
        private readonly List<Vector3>[] _handPoints = new List<Vector3>[8];
        private readonly Dictionary<Mesh, (Vector3[] V, int[] T)> _meshes = new Dictionary<Mesh, (Vector3[], int[])>();
        private Vector3 _eye;

        /// <summary>From the lowest to the highest point of the model in its rest pose, metres.</summary>
        public float Height { get; }

        public SkinnedBody(SkinnedMeshRenderer renderer, Animator animator)
        {
            _renderer = renderer;
            var mesh = renderer.sharedMesh;
            var bones = renderer.bones;
            var region = new int[bones.Length];
            for (var i = 0; i < bones.Length; i++)
            {
                region[i] = Region(bones[i], animator);
            }

            var weights = mesh.boneWeights;
            _region = new int[weights.Length];
            _boneName = new string[weights.Length];
            for (var i = 0; i < weights.Length; i++)
            {
                _region[i] = region[weights[i].boneIndex0];
                _boneName[i] = bones[weights[i].boneIndex0].name;
            }

            for (var i = 0; i < _handPoints.Length; i++)
            {
                _handPoints[i] = new List<Vector3>();
            }

            Bake();
            _triangles = _baked.triangles; // the imported mesh itself is not readable
            float low = float.MaxValue, high = float.MinValue;
            foreach (var v in _vertices)
            {
                low = Mathf.Min(low, v.y);
                high = Mathf.Max(high, v.y);
            }

            Height = high - low;
        }

        private static int Region(Transform bone, Animator animator)
        {
            if (bone == null)
            {
                return -1;
            }

            for (var side = 0; side < 2; side++)
            {
                var left = side == 1;
                var hand = animator.GetBoneTransform(left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
                if (!bone.IsChildOf(hand))
                {
                    continue;
                }

                var thumb = animator.GetBoneTransform(left ? HumanBodyBones.LeftThumbProximal : HumanBodyBones.RightThumbProximal);
                var index = animator.GetBoneTransform(left ? HumanBodyBones.LeftIndexProximal : HumanBodyBones.RightIndexProximal);
                var part = thumb != null && bone.IsChildOf(thumb) ? Thumb
                    : index != null && bone.IsChildOf(index) ? Index
                    : bone == hand ? Palm : Fingers;
                return side * 4 + part;
            }

            return -1;
        }

        private void Bake()
        {
            _renderer.BakeMesh(_baked, true);
            _baked.GetVertices(_vertices);
            var to = _renderer.transform.localToWorldMatrix;
            for (var i = 0; i < _vertices.Count; i++)
            {
                _vertices[i] = to.MultiplyPoint3x4(_vertices[i]);
            }
        }

        /// <summary>Takes this frame's triangles. <paramref name="eye"/> is the gameplay camera.</summary>
        public void Read(GameObject weapon, Vector3 eye)
        {
            _eye = eye;
            Bake();
            _body.Clear();
            _bodyPart.Clear();
            foreach (var points in _handPoints)
            {
                points.Clear();
            }

            for (var i = 0; i < _triangles.Length; i += 3)
            {
                int ia = _triangles[i], ib = _triangles[i + 1], ic = _triangles[i + 2];
                Vector3 a = _vertices[ia], b = _vertices[ib], c = _vertices[ic];
                int ra = _region[ia], rb = _region[ib], rc = _region[ic];
                if (ra < 0 || rb < 0 || rc < 0)
                {
                    if (_body.Add(a, b, c))
                    {
                        _bodyPart.Add(_boneName[ra < 0 ? ia : rb < 0 ? ib : ic]);
                    }

                    continue;
                }

                // The hand part its corners agree on; points all over the triangle, so a flat finger side counts too.
                var r = ra == rb || ra == rc ? ra : rb;
                var points = _handPoints[r];
                points.Add(a);
                points.Add((a + b) * 0.5f);
                points.Add((b + c) * 0.5f);
                points.Add((a + c) * 0.5f);
                points.Add((a + b + c) / 3f);
            }

            _weapon.Clear();
            _weaponPoints.Clear();
            foreach (var filter in weapon.GetComponentsInChildren<MeshFilter>(false))
            {
                var mesh = filter.sharedMesh;
                if (mesh == null)
                {
                    continue;
                }

                if (!_meshes.TryGetValue(mesh, out var data))
                {
                    _meshes[mesh] = data = (mesh.vertices, mesh.triangles);
                }

                var m = filter.transform.localToWorldMatrix;
                for (var i = 0; i < data.T.Length; i += 3)
                {
                    var a = m.MultiplyPoint3x4(data.V[data.T[i]]);
                    var b = m.MultiplyPoint3x4(data.V[data.T[i + 1]]);
                    var c = m.MultiplyPoint3x4(data.V[data.T[i + 2]]);
                    _weapon.Add(a, b, c);
                    _weaponPoints.Add(a);
                    _weaponPoints.Add((a + b) * 0.5f);
                    _weaponPoints.Add((a + b + c) / 3f);
                }
            }
        }

        /// <summary>
        /// Metres from a hand part's skin to the weapon, negative = inside. Parts: palm, thumb, index, the other fingers.
        /// </summary>
        public float HandDistance(bool left, int part)
        {
            var points = _handPoints[(left ? 4 : 0) + part];
            var distances = new float[points.Count];
            Parallel.For(0, points.Count, i => distances[i] = _weapon.Distance(points[i]));
            var nearest = 1f;
            foreach (var d in distances)
            {
                nearest = Mathf.Min(nearest, d);
            }

            return nearest;
        }

        /// <summary>The deepest point of the weapon inside the body (hands excluded), metres, and the bone there.</summary>
        public float WeaponInBody(out string where)
        {
            var depth = _body.Deepest(_weaponPoints, out var point);
            where = depth > 0f ? _bodyPart[_body.Nearest(point)] : string.Empty;
            return depth;
        }

        /// <summary>The same, with the right upper arm and forearm apart from the rest of the body.</summary>
        public float WeaponInBody(out string where, out float inRightArm)
        {
            var depths = _body.Depths(_weaponPoints);
            var parts = new string[depths.Length];
            Parallel.For(0, depths.Length, i => parts[i] = depths[i] > 0f ? _bodyPart[_body.Nearest(_weaponPoints[i])] : null);
            where = string.Empty;
            inRightArm = 0f;
            var deepest = 0f;
            for (var i = 0; i < depths.Length; i++)
            {
                if (parts[i] == "Shoulder_R" || parts[i] == "Elbow_R")
                {
                    inRightArm = Mathf.Max(inRightArm, depths[i]);
                }
                else if (depths[i] > deepest)
                {
                    deepest = depths[i];
                    where = parts[i];
                }
            }

            return deepest;
        }

        /// <summary>The share of the weapon's points the gameplay camera sees past the body.</summary>
        public float VisibleShare()
        {
            const int step = 7;
            var count = _weaponPoints.Count / step;
            if (count == 0)
            {
                return 0f;
            }

            var seen = new bool[count];
            Parallel.For(0, count, i => seen[i] = !_body.Blocks(_eye, _weaponPoints[i * step]));
            var total = 0;
            foreach (var s in seen)
            {
                total += s ? 1 : 0;
            }

            return (float)total / count;
        }
    }
}
