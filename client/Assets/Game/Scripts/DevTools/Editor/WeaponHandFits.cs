using System.Collections.Generic;
using Game.Weapons;
using UnityEngine;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Written by Tools > Animation > Fit Hands (HandFitter); do not edit by hand. Per model id and prefab name: the right and
    /// the left hand in the weapon's space (palm position, palm degrees) and its fingers.
    /// </summary>
    public static class WeaponHandFits
    {
        public readonly struct Fit
        {
            public readonly Vector3 Position;
            public readonly Vector3 Euler;
            public readonly HandShape Shape;

            public Fit(Vector3 position, Vector3 euler, HandShape shape)
            {
                Position = position;
                Euler = euler;
                Shape = shape;
            }
        }

        private static Vector3 V(float x, float y, float z) => new Vector3(x, y, z);

        private static Fit F(Vector3 position, Vector3 euler, Vector3 thumb, Vector3 index, Vector3 fingers) =>
            new Fit(position, euler, new HandShape(thumb, index, fingers));

        public static readonly Dictionary<string, (Fit Right, Fit Left)> All = new Dictionary<string, (Fit Right, Fit Left)>
        {
            ["weapon.ar_battle|"] = (F(V(0.0311f, -0.0338f, -0.0156f), V(-3f, -3f, -111f), V(0f, 0f, 60f), V(0f, 31f, 0f), V(52f, 36f, 0f)),
                F(V(0.0126f, 0.0338f, 0.359f), V(0f, 29f, 159f), V(0f, 0f, 60f), V(0f, 0f, 0f), V(18f, 83f, 2f))),
            ["weapon.ar_battle|SM_Wep_AssaultRifle_01"] = (F(V(0.022f, -0.0346f, -0.026f), V(-1f, 0f, -113f), V(0f, 0f, 60f), V(0f, 36f, 1f), V(36f, 35f, 2f)),
                F(V(0.0074f, 0.0199f, 0.3834f), V(-1f, 43f, 155f), V(0f, 0f, 60f), V(0f, 0f, 65f), V(56f, 46f, 3f))),
            ["weapon.ar_carbine|"] = (F(V(0.0311f, -0.0338f, -0.0156f), V(-3f, -3f, -111f), V(0f, 0f, 60f), V(0f, 31f, 0f), V(52f, 36f, 0f)),
                F(V(0.0126f, 0.0338f, 0.359f), V(0f, 29f, 159f), V(0f, 0f, 60f), V(0f, 0f, 0f), V(18f, 83f, 2f))),
            ["weapon.ar_carbine|SM_Wep_AssaultRifle_03"] = (F(V(0.025f, -0.0381f, -0.0267f), V(11f, 0f, -110f), V(0f, 0f, 60f), V(9f, 46f, 1f), V(49f, 18f, 31f)),
                F(V(-0.0051f, 0.0782f, 0.3128f), V(9f, 39f, 161f), V(0f, 0f, 60f), V(0f, 0f, 2f), V(0f, 71f, 2f))),
            ["weapon.melee_fireaxe|"] = (F(V(0.0125f, 0.0114f, 0.0607f), V(54f, -30f, -125f), V(20f, 0f, 60f), V(0f, 7f, 6f), V(0f, 94f, 1f)),
                F(V(0.0059f, -0.0271f, -0.2678f), V(6f, 92f, -167f), V(0f, 0f, 60f), V(0f, 100f, 29f), V(65f, 20f, 55f))),
            ["weapon.melee_fireaxe|SM_Wep_FireAxe_01"] = (F(V(0.0271f, 0.0161f, 0.0676f), V(55f, -33f, -133f), V(0f, 0f, 60f), V(8f, 6f, 27f), V(18f, 11f, 65f)),
                F(V(0.0125f, -0.0262f, -0.2723f), V(5f, 97f, -167f), V(0f, 0f, 60f), V(42f, 65f, 0f), V(62f, 16f, 43f))),
            ["weapon.pistol_heavy|"] = (F(V(0.0252f, -0.0492f, -0.0198f), V(1f, 0f, -110f), V(0f, 0f, 60f), V(19f, 42f, 62f), V(37f, 42f, 55f)),
                F(V(-0.0318f, -0.0367f, 0.0061f), V(-1f, 14f, 111f), V(0f, 0f, 60f), V(2f, 11f, 2f), V(69f, 7f, 43f))),
            ["weapon.pistol_heavy|SM_Wep_Revolver_01"] = (F(V(0.0183f, -0.0325f, -0.0271f), V(4f, -6f, -102f), V(0f, 0f, 60f), V(0f, 12f, 1f), V(5f, 67f, 1f)),
                F(V(-0.031f, -0.0393f, -0.0066f), V(1f, 19f, 108f), V(0f, 0f, 60f), V(0f, 0f, 0f), V(51f, 7f, 8f))),
            ["weapon.pistol_light|"] = (F(V(0.0252f, -0.0492f, -0.0198f), V(1f, 0f, -110f), V(0f, 0f, 60f), V(19f, 42f, 62f), V(37f, 42f, 55f)),
                F(V(-0.0318f, -0.0367f, 0.0061f), V(-1f, 14f, 111f), V(0f, 0f, 60f), V(2f, 11f, 2f), V(69f, 7f, 43f))),
            ["weapon.pistol_light|SM_Wep_Pistol_01"] = (F(V(0.0181f, -0.0392f, -0.0155f), V(1f, -3f, -103f), V(0f, 0f, 60f), V(0f, 12f, 1f), V(18f, 64f, 0f)),
                F(V(-0.0218f, -0.0517f, -0.0047f), V(-2f, 13f, 109f), V(0f, 0f, 60f), V(4f, 1f, 1f), V(43f, 31f, 3f))),
            ["weapon.shotgun_pump|"] = (F(V(0.0324f, -0.0428f, -0.0223f), V(3f, -2f, -110f), V(0f, 0f, 60f), V(0f, 61f, 4f), V(47f, 30f, 37f)),
                F(V(0.0126f, 0.0338f, 0.359f), V(0f, 29f, 159f), V(0f, 0f, 60f), V(0f, 0f, 0f), V(18f, 83f, 2f))),
            ["weapon.shotgun_pump|SM_Wep_Shotgun_01"] = (F(V(0.0133f, -0.0181f, -0.0485f), V(7f, -1f, -101f), V(20f, 9f, 60f), V(0f, 0f, 2f), V(19f, 0f, 0f)),
                F(V(0.0023f, -0.0009f, 0.3579f), V(0f, 36f, 151f), V(0f, 4f, 60f), V(0f, 0f, 65f), V(50f, 37f, 0f))),
            ["weapon.sniper_bolt|"] = (F(V(0.0311f, -0.0338f, -0.0156f), V(-3f, -3f, -111f), V(0f, 0f, 60f), V(0f, 31f, 0f), V(52f, 36f, 0f)),
                F(V(0.0126f, 0.0338f, 0.359f), V(0f, 29f, 159f), V(0f, 0f, 60f), V(0f, 0f, 0f), V(18f, 83f, 2f))),
            ["weapon.sniper_bolt|SM_Wep_HuntingRifle_01"] = (F(V(0.0158f, -0.0139f, -0.0437f), V(7f, -2f, -99f), V(20f, 15f, 60f), V(0f, 0f, 0f), V(0f, 12f, 9f)),
                F(V(0.0019f, -0.0185f, 0.347f), V(-5f, 46f, 153f), V(0f, 0f, 60f), V(0f, 0f, 0f), V(32f, 67f, 1f))),
        };
    }
}
