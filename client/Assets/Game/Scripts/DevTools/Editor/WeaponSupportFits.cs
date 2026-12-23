using System.Collections.Generic;
using Game.Weapons;
using UnityEngine;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Written by HandFitter.FitSupportsFromCommandLine; do not edit by hand. Per model id: the left hand of a long gun where the
    /// Hunter holds it (ADR 028), in the weapon's space.
    /// </summary>
    public static class WeaponSupportFits
    {
        private static Vector3 V(float x, float y, float z) => new Vector3(x, y, z);

        private static WeaponHandFits.Fit F(Vector3 position, Vector3 euler, Vector3 thumb, Vector3 index, Vector3 fingers) =>
            new WeaponHandFits.Fit(position, euler, new HandShape(thumb, index, fingers));

        public static readonly Dictionary<string, WeaponHandFits.Fit> All = new Dictionary<string, WeaponHandFits.Fit>
        {
            ["weapon.ar_carbine"] = F(V(-0.0206f, 0.0548f, 0.2242f), V(6f, 18f, 141f), V(0f, 15f, 60f), V(0f, 2f, 2f), V(0f, 45f, 1f)),
            ["weapon.ar_battle"] = F(V(-0.0074f, 0.0026f, 0.2434f), V(1f, 39f, 145f), V(0f, 0f, 60f), V(0f, 0f, 22f), V(0f, 100f, 7f)),
            ["weapon.shotgun_pump"] = F(V(0.0112f, -0.0048f, 0.2489f), V(6f, 25f, 155f), V(0f, 0f, 60f), V(0f, 0f, 0f), V(32f, 61f, 22f)),
            ["weapon.sniper_bolt"] = F(V(0.0101f, -0.0119f, 0.1505f), V(6f, 29f, 161f), V(0f, 2f, 60f), V(0f, 0f, 0f), V(0f, 100f, 7f)),
        };
    }
}
