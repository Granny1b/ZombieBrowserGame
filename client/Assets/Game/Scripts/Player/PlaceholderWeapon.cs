using Game.Weapons;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Player
{
    /// <summary>
    /// The committed stand-in for a weapon model (a clean clone has no paid art): a few boxes built in code, in the same
    /// space as the real models (barrel along +Z, origin at the grip), with a magazine and an action that move. Its hand
    /// points are the entries without a prefab name in <see cref="WeaponVisualDefinition"/>.
    /// </summary>
    public static class PlaceholderWeapon
    {
        public const string Magazine = "Magazine";
        public const string Action = "Action";

        public static GameObject Create(WeaponHold hold, Material material)
        {
            var root = new GameObject("PlaceholderWeapon");
            switch (hold)
            {
                case WeaponHold.Pistol:
                    Box(root, "Grip", new Vector3(0f, -0.04f, -0.01f), new Vector3(0.03f, 0.11f, 0.05f), material);
                    Box(root, Action, new Vector3(0f, 0.045f, 0.07f), new Vector3(0.032f, 0.04f, 0.2f), material);
                    Box(root, Magazine, new Vector3(0f, -0.06f, -0.01f), new Vector3(0.024f, 0.1f, 0.04f), material);
                    break;
                case WeaponHold.TwoHandedMelee:
                    Box(root, "Shaft", new Vector3(0f, 0f, 0.08f), new Vector3(0.035f, 0.04f, 0.95f), material);
                    Box(root, "Head", new Vector3(0f, -0.04f, 0.5f), new Vector3(0.04f, 0.26f, 0.1f), material);
                    break;
                default:
                    Box(root, "Grip", new Vector3(0f, -0.04f, -0.02f), new Vector3(0.035f, 0.1f, 0.05f), material);
                    Box(root, "Receiver", new Vector3(0f, 0.07f, 0.1f), new Vector3(0.045f, 0.09f, 0.34f), material);
                    Box(root, "Guard", new Vector3(0f, 0.08f, 0.4f), new Vector3(0.05f, 0.06f, 0.28f), material);
                    Box(root, "Barrel", new Vector3(0f, 0.095f, 0.6f), new Vector3(0.022f, 0.022f, 0.22f), material);
                    Box(root, Action, new Vector3(0.03f, 0.1f, 0.1f), new Vector3(0.03f, 0.015f, 0.03f), material);
                    if (hold == WeaponHold.Rifle)
                    {
                        Box(root, "Stock", new Vector3(0f, 0.05f, -0.2f), new Vector3(0.035f, 0.09f, 0.28f), material);
                        Box(root, Magazine, new Vector3(0f, -0.05f, 0.16f), new Vector3(0.03f, 0.17f, 0.06f), material);
                    }

                    break;
            }

            return root;
        }

        private static void Box(GameObject root, string name, Vector3 centre, Vector3 size, Material material)
        {
            var go = new GameObject(name);
            go.transform.SetParent(root.transform, false);
            go.transform.localPosition = centre;
            go.transform.localScale = size;
            go.AddComponent<MeshFilter>().sharedMesh = ShotFx.CubeMesh();
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.On;
        }
    }
}
