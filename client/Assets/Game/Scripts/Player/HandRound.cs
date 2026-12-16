using Game.Weapons;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Player
{
    /// <summary>
    /// What the left hand carries from the pouch to a weapon that is loaded by hand: a shotgun shell, a rifle cartridge or the
    /// rounds of a revolver. Two small code-built prisms (body and base), so a clean clone shows them too.
    /// </summary>
    public sealed class HandRound
    {
        private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly Color Brass = new Color(0.78f, 0.58f, 0.24f), Copper = new Color(0.62f, 0.33f, 0.18f), Hull = new Color(0.62f, 0.1f, 0.08f);
        private static Mesh _prism;

        private readonly GameObject _root;

        public HandRound(Transform parent, in WeaponVisualDefinition.Entry entry, Material material, int layer)
        {
            _root = new GameObject("Round") { layer = layer };
            _root.transform.SetParent(parent, false);
            if (entry.Hold == WeaponHold.Stockless)
            {
                Part(material, Hull, Vector3.forward * 0.012f, 0.0105f, 0.05f);
                Part(material, Brass, Vector3.back * 0.022f, 0.0115f, 0.02f);
            }
            else if (entry.ReloadMotion == WeaponReloadMotion.SwingOut)
            {
                for (var i = 0; i < 5; i++)
                {
                    var turn = Quaternion.Euler(0f, 0f, 72f * i);
                    Part(material, i % 2 == 0 ? Brass : Copper, turn * new Vector3(0f, 0.011f, 0f), 0.0055f, 0.034f);
                }
            }
            else
            {
                Part(material, Brass, Vector3.back * 0.012f, 0.0075f, 0.052f);
                Part(material, Copper, Vector3.forward * 0.026f, 0.0045f, 0.026f);
            }

            _root.SetActive(false);
        }

        public void Show(bool shown)
        {
            if (_root.activeSelf != shown)
            {
                _root.SetActive(shown);
            }
        }

        public void Place(Vector3 position, Quaternion rotation) => _root.transform.SetPositionAndRotation(position, rotation);

        private void Part(Material material, Color color, Vector3 centre, float radius, float length)
        {
            var go = new GameObject("Part") { layer = _root.layer };
            go.transform.SetParent(_root.transform, false);
            go.transform.localPosition = centre;
            go.transform.localScale = new Vector3(radius, radius, length);
            go.AddComponent<MeshFilter>().sharedMesh = Prism();
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            var block = new MaterialPropertyBlock();
            block.SetColor(BaseColor, color);
            renderer.SetPropertyBlock(block);
        }

        /// <summary>A six-sided prism along z: radius 1, length 1.</summary>
        private static Mesh Prism()
        {
            if (_prism != null)
            {
                return _prism;
            }

            var points = new Vector3[6 * 12];
            for (var i = 0; i < 6; i++)
            {
                Vector3 a = Quaternion.Euler(0f, 0f, 60f * i) * Vector3.up, b = Quaternion.Euler(0f, 0f, 60f * (i + 1)) * Vector3.up;
                Vector3 near = Vector3.back * 0.5f, far = Vector3.forward * 0.5f;
                var corners = new[] { a + near, a + far, b + near, b + near, a + far, b + far, near, a + near, b + near, far, b + far, a + far };
                corners.CopyTo(points, i * 12);
            }

            var triangles = new int[points.Length];
            for (var i = 0; i < triangles.Length; i++)
            {
                triangles[i] = triangles.Length - 1 - i; // facing out
            }

            _prism = new Mesh { name = "Round", hideFlags = HideFlags.HideAndDontSave, vertices = points, triangles = triangles };
            _prism.RecalculateNormals();
            _prism.RecalculateBounds();
            return _prism;
        }
    }
}
