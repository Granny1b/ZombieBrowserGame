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
            ["weapon.ar_battle|"] = (F(V(0.0214f, -0.0353f, -0.0204f), V(-4f, 4f, -114f), V(0f, 0f, 60f), V(0f, 34f, 1f), V(41f, 53f, 0f)),
                F(V(0.0032f, 0.0471f, 0.3612f), V(8f, 34f, 159f), V(0f, 0f, 60f), V(0f, 0f, 3f), V(0f, 88f, 2f))),
            ["weapon.ar_battle|SM_Wep_AssaultRifle_01"] = (F(V(0.0204f, -0.0282f, -0.0187f), V(-2f, 7f, -115f), V(0f, 0f, 60f), V(0f, 50f, 0f), V(46f, 29f, 3f)),
                F(V(-0.0045f, 0.0243f, 0.3674f), V(3f, 34f, 155f), V(0f, 8f, 60f), V(0f, 0f, 0f), V(26f, 48f, 0f))),
            ["weapon.ar_carbine|"] = (F(V(0.0214f, -0.0353f, -0.0204f), V(-4f, 4f, -114f), V(0f, 0f, 60f), V(0f, 34f, 1f), V(41f, 53f, 0f)),
                F(V(0.0032f, 0.0471f, 0.3612f), V(8f, 34f, 159f), V(0f, 0f, 60f), V(0f, 0f, 3f), V(0f, 88f, 2f))),
            ["weapon.ar_carbine|SM_Wep_AssaultRifle_03"] = (F(V(0.0251f, -0.0225f, -0.0334f), V(-6f, 5f, -109f), V(0f, 0f, 60f), V(0f, 40f, 0f), V(0f, 60f, 2f)),
                F(V(0.0071f, 0.0641f, 0.3231f), V(7f, 27f, 154f), V(0f, 0f, 60f), V(0f, 0f, 5f), V(32f, 59f, 2f))),
            ["weapon.melee_fireaxe|"] = (F(V(0.0105f, 0.013f, 0.0657f), V(56f, -29f, -125f), V(20f, 0f, 60f), V(0f, 10f, 10f), V(0f, 93f, 4f)),
                F(V(0.005f, -0.0252f, -0.2708f), V(11f, 95f, -164f), V(0f, 0f, 60f), V(41f, 65f, 1f), V(56f, 46f, 28f))),
            ["weapon.melee_fireaxe|SM_Wep_FireAxe_01"] = (F(V(0.0273f, 0.0058f, 0.0687f), V(50f, -28f, -136f), V(0f, 6f, 60f), V(0f, 33f, 1f), V(28f, 7f, 65f)),
                F(V(0.0021f, -0.0268f, -0.2748f), V(7f, 103f, -165f), V(0f, 10f, 60f), V(62f, 35f, 0f), V(36f, 37f, 65f))),
            ["weapon.pistol_heavy|"] = (F(V(0.0078f, -0.0376f, -0.0388f), V(-13f, 0f, -99f), V(60f, 1f, 60f), V(0f, 0f, 0f), V(8f, 62f, 64f)),
                F(V(-0.0179f, -0.0398f, 0.0005f), V(-5f, 14f, 117f), V(0f, 0f, 60f), V(0f, 8f, 1f), V(63f, 50f, 0f))),
            ["weapon.pistol_heavy|SM_Wep_Revolver_01"] = (F(V(0.0116f, -0.0364f, -0.0307f), V(-12f, -6f, -95f), V(20f, 3f, 60f), V(0f, 0f, 0f), V(2f, 18f, 0f)),
                F(V(-0.0265f, -0.0433f, 0.0014f), V(1f, 16f, 118f), V(0f, 9f, 60f), V(0f, 16f, 2f), V(59f, 13f, 0f))),
            ["weapon.pistol_light|"] = (F(V(0.0031f, -0.0356f, -0.0228f), V(-15f, 5f, -95f), V(40f, 0f, 60f), V(0f, 0f, 0f), V(9f, 100f, 13f)),
                F(V(-0.0179f, -0.0398f, 0.0005f), V(-5f, 14f, 117f), V(0f, 0f, 60f), V(0f, 8f, 1f), V(63f, 50f, 0f))),
            ["weapon.pistol_light|SM_Wep_Pistol_01"] = (F(V(0.0236f, -0.0385f, -0.0293f), V(-1f, 3f, -110f), V(0f, 0f, 60f), V(0f, 42f, 8f), V(17f, 23f, 20f)),
                F(V(-0.0194f, -0.0408f, 0.0123f), V(0f, 9f, 112f), V(0f, 0f, 60f), V(0f, 20f, 0f), V(68f, 14f, 3f))),
            ["weapon.shotgun_pump|"] = (F(V(0.0219f, -0.0393f, -0.0349f), V(-2f, 0f, -115f), V(0f, 0f, 60f), V(0f, 31f, 3f), V(1f, 85f, 1f)),
                F(V(0.0064f, 0.0416f, 0.3577f), V(8f, 27f, 152f), V(0f, 0f, 60f), V(0f, 0f, 0f), V(16f, 83f, 0f))),
            ["weapon.shotgun_pump|SM_Wep_Shotgun_01"] = (F(V(0.0187f, -0.0262f, -0.0199f), V(-4f, 0f, -97f), V(0f, 14f, 60f), V(0f, 1f, 0f), V(0f, 29f, 0f)),
                F(V(0.0095f, -0.002f, 0.3432f), V(3f, 31f, 155f), V(0f, 0f, 60f), V(0f, 10f, 50f), V(18f, 82f, 2f))),
            ["weapon.sniper_bolt|"] = (F(V(0.0214f, -0.0353f, -0.0204f), V(-4f, 4f, -114f), V(0f, 0f, 60f), V(0f, 34f, 1f), V(41f, 53f, 0f)),
                F(V(0.0032f, 0.0471f, 0.3612f), V(8f, 34f, 159f), V(0f, 0f, 60f), V(0f, 0f, 3f), V(0f, 88f, 2f))),
            ["weapon.sniper_bolt|SM_Wep_HuntingRifle_01"] = (F(V(0.0246f, -0.0247f, -0.0427f), V(2f, -3f, -94f), V(0f, 22f, 60f), V(0f, 3f, 0f), V(16f, 0f, 1f)),
                F(V(-0.002f, -0.0178f, 0.2672f), V(3f, 40f, 159f), V(0f, 0f, 60f), V(0f, 0f, 19f), V(33f, 61f, 1f))),
        };
    }
}
