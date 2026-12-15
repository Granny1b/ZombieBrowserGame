using System.Collections.Generic;
using Game.Net.FishNet.Editor;
using Game.Player;
using Game.Weapons;
using UnityEditor;
using UnityEngine;
using Entry = Game.Weapons.WeaponVisualDefinition.Entry;
using HoldPose = Game.Weapons.WeaponVisualDefinition.HoldPose;
using HoldProfile = Game.Weapons.WeaponVisualDefinition.HoldProfile;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Creates <c>Assets/Game/Content/Weapons/WeaponVisuals.asset</c> when it is missing: the hold poses, and per starter
    /// weapon the hand points of the placeholder and of the owner's model (its name only). Afterwards the asset is the
    /// truth: tune it in its inspector while playing.
    /// </summary>
    public static class WeaponVisualsGenerator
    {
        [MenuItem("Tools/Setup/Create Weapon Visuals", priority = 8)]
        public static void CreateFromMenu() => EditorTaskRunner.Run("Create Weapon Visuals", () => Ensure());

        /// <summary>Batch-mode entry point.</summary>
        public static void CreateFromCommandLine() => EditorTaskRunner.Run("Create Weapon Visuals", () => Ensure());

        public static WeaponVisualDefinition Ensure()
        {
            var asset = AssetDatabase.LoadAssetAtPath<WeaponVisualDefinition>(NetSceneSetup.WeaponVisualsPath);
            if (asset != null)
            {
                return asset;
            }

            asset = ScriptableObject.CreateInstance<WeaponVisualDefinition>();
            Fill(asset);
            LocalAssetRegistrySetup.EnsureFolder(System.IO.Path.GetDirectoryName(NetSceneSetup.WeaponVisualsPath)?.Replace('\\', '/'));
            AssetDatabase.CreateAsset(asset, NetSceneSetup.WeaponVisualsPath);
            AssetDatabase.SaveAssets();
            Debug.Log($"[Weapon Visuals] created {NetSceneSetup.WeaponVisualsPath}: {asset.Entries.Length} entries");
            return asset;
        }

        private static Vector3 V(float x, float y, float z) => new Vector3(x, y, z);

        private static HoldPose P(Vector3 position, Vector3 euler, float torsoYaw) => new HoldPose(position, euler, torsoYaw);

        public static void Fill(WeaponVisualDefinition asset)
        {
            asset.Holds = new[]
            {
                new HoldProfile
                {
                    Hold = WeaponHold.Rifle,
                    Ready = P(V(0.10f, 0.00f, 0.36f), V(3f, 3f, 0f), 42f),
                    Aim = P(V(0.0f, 0.06f, 0.40f), V(0f, 0f, 0f), 40f),
                    Sprint = P(V(-0.10f, -0.24f, 0.24f), V(-38f, -55f, 0f), 12f),
                    Lowered = P(V(-0.02f, -0.45f, 0.18f), V(60f, -20f, 0f), 5f),
                    Reload = P(V(0.02f, 0.05f, 0.32f), V(-28f, -6f, -22f), 24f),
                    AimHeadTilt = 15f,
                    SupportWhileSprinting = true,
                },
                new HoldProfile
                {
                    Hold = WeaponHold.Pistol,
                    Ready = P(V(0.07f, 0.04f, 0.46f), V(4f, 0f, 0f), 10f),
                    Aim = P(V(-0.04f, 0.14f, 0.58f), V(0f, 0f, 0f), 10f),
                    Sprint = P(V(0.02f, -0.34f, 0.2f), V(25f, -12f, 0f), 0f),
                    Lowered = P(V(0.06f, -0.48f, 0.02f), V(75f, 0f, 0f), 0f),
                    Reload = P(V(0.04f, 0.08f, 0.34f), V(-26f, -10f, -14f), 6f),
                    AimHeadTilt = 3f,
                    SupportWhileSprinting = false,
                },
                new HoldProfile
                {
                    Hold = WeaponHold.Stockless,
                    Ready = P(V(0.12f, -0.04f, 0.34f), V(2f, 3f, 0f), 34f),
                    Aim = P(V(-0.02f, 0.08f, 0.41f), V(0f, 0f, 0f), 32f),
                    Sprint = P(V(-0.10f, -0.24f, 0.24f), V(-38f, -55f, 0f), 12f),
                    Lowered = P(V(-0.02f, -0.45f, 0.18f), V(60f, -20f, 0f), 5f),
                    Reload = P(V(0.02f, 0.02f, 0.32f), V(-24f, -6f, 25f), 22f),
                    AimHeadTilt = 8f,
                    SupportWhileSprinting = true,
                },
                new HoldProfile
                {
                    Hold = WeaponHold.TwoHandedMelee,
                    Ready = P(V(0.10f, -0.10f, 0.33f), V(-60f, 14f, 0f), 15f),
                    Aim = P(V(-0.05f, -0.10f, 0.32f), V(-75f, -15f, 0f), 20f),
                    Sprint = P(V(-0.06f, -0.26f, 0.24f), V(-40f, -50f, 0f), 10f),
                    Lowered = P(V(0f, -0.45f, 0.15f), V(40f, -30f, 0f), 0f),
                    Reload = P(V(-0.08f, -0.20f, 0.33f), V(-58f, -25f, 0f), 15f),
                    SupportWhileSprinting = true,
                    SwingRaised = P(V(0.06f, 0.24f, 0.14f), V(-125f, 14f, 0f), 38f),
                    SwingImpact = P(V(-0.03f, 0.05f, 0.47f), V(-14f, 4f, -16f), 6f),
                    SwingFollow = P(V(-0.24f, -0.34f, 0.36f), V(46f, -38f, -25f), -26f),
                },
            };

            var grip = V(20f, 0f, -90f);
            var under = V(0f, 55f, 180f);
            var beside = V(22f, 5f, 90f);
            var entries = new List<Entry>();

            Entry Gun(string id, string prefab, WeaponHold hold, Vector3 muzzle, float kickBack, float kickPitch) => new Entry
            {
                ModelId = id, PrefabName = prefab, Hold = hold, MuzzlePosition = muzzle, KickBack = kickBack, KickPitch = kickPitch,
                GripPosition = V(0.02f, -0.035f, -0.03f), GripEuler = grip, HasSupportHand = true, SupportHandEuler = under,
            };

            // ---------------------------------------------------------------- the owner's models (names only)
            var e = Gun("weapon.ar_carbine", "SM_Wep_AssaultRifle_03", WeaponHold.Rifle, V(0f, 0.1f, 0.715f), 0.028f, 1.2f);
            e.SupportHandPosition = V(0f, 0.07f, 0.33f);
            e.SlideChild = "SM_Wep_AssaultRifle_03_Slide_01";
            e.SlideTravel = 0.05f;
            e.ActionPosition = V(0f, 0.14f, 0.0f);
            e.MagazineChild = "SM_Wep_AssaultRifle_03_Magazine_01";
            e.MagazinePosition = V(0f, -0.1f, 0.16f);
            entries.Add(e);

            e = Gun("weapon.ar_battle", "SM_Wep_AssaultRifle_01", WeaponHold.Rifle, V(0f, 0.088f, 0.725f), 0.036f, 1.8f);
            e.SupportHandPosition = V(0f, 0.02f, 0.37f);
            e.SlideChild = "SM_Wep_AssaultRifle_01_Slide_01";
            e.SlideTravel = 0.07f;
            e.ActionPosition = V(0.03f, 0.13f, 0.19f);
            e.MagazineChild = "SM_Wep_AssaultRifle_01_Magazine_01";
            e.MagazinePosition = V(0f, -0.11f, 0.2f);
            entries.Add(e);

            e = Gun("weapon.pistol_light", "SM_Wep_Pistol_01", WeaponHold.Pistol, V(0f, 0.061f, 0.215f), 0.02f, 6f);
            e.SupportHandPosition = V(-0.025f, -0.045f, 0.0f);
            e.SupportHandEuler = beside;
            e.SlideChild = "SM_Wep_Pistol_01_Slide_01";
            e.SlideTravel = 0.04f;
            e.ActionPosition = V(0f, 0.09f, -0.01f);
            e.MagazineChild = "SM_Wep_Pistol_01_Magazine_01";
            e.MagazinePosition = V(0f, -0.18f, -0.035f);
            entries.Add(e);

            e = Gun("weapon.pistol_heavy", "SM_Wep_Revolver_01", WeaponHold.Pistol, V(0f, 0.075f, 0.325f), 0.03f, 13f);
            e.SupportHandPosition = V(-0.025f, -0.045f, 0.0f);
            e.SupportHandEuler = beside;
            e.MagazineChild = "SM_Wep_Revolver_01_Cylinder_Spin_01";
            e.ReloadMotion = WeaponReloadMotion.SwingOut;
            e.MagazinePosition = V(-0.03f, 0.054f, 0.09f);
            e.ActionPosition = V(-0.03f, 0.054f, 0.09f);
            entries.Add(e);

            e = Gun("weapon.shotgun_pump", "SM_Wep_Shotgun_01", WeaponHold.Stockless, V(0f, 0.058f, 0.53f), 0.07f, 8f);
            e.GripPosition = V(0.02f, -0.02f, -0.03f);
            e.GripEuler = V(42f, 0f, -90f);
            e.SupportHandPosition = V(0f, 0.0f, 0.34f);
            e.Cycle = WeaponCycle.Lever;
            e.BoltChild = "SM_Wep_Shotgun_01_Handle_01";
            e.ActionPosition = V(0.02f, -0.05f, -0.005f);
            e.ActionTravel = -48f;
            e.ReloadMotion = WeaponReloadMotion.Rounds;
            e.MagazinePosition = V(0f, 0f, 0.17f);
            entries.Add(e);

            e = Gun("weapon.sniper_bolt", "SM_Wep_HuntingRifle_01", WeaponHold.Rifle, V(0f, 0.045f, 0.965f), 0.075f, 5f);
            e.GripPosition = V(0.022f, -0.02f, -0.035f);
            e.GripEuler = V(38f, 0f, -90f);
            e.SupportHandPosition = V(0f, -0.01f, 0.34f);
            e.HoldOffset = V(0f, 0.04f, 0f);
            e.Cycle = WeaponCycle.Bolt;
            e.BoltChild = "SM_Wep_HuntingRifle_01_Bolt_01";
            e.ActionPosition = V(0.05f, 0.03f, 0.05f);
            e.ActionTravel = 0.09f;
            e.ReloadMotion = WeaponReloadMotion.Rounds;
            e.MagazinePosition = V(-0.02f, 0.07f, 0.16f);
            entries.Add(e);

            entries.Add(Axe("SM_Wep_FireAxe_01"));

            // ---------------------------------------------------------------- placeholders (a clean clone)
            foreach (var id in StarterWeaponsGenerator.WeaponIds)
            {
                if (id == "weapon.melee_fireaxe")
                {
                    entries.Add(Axe(string.Empty));
                    continue;
                }

                var named = entries.Find(x => x.ModelId == id);
                var pistol = named.Hold == WeaponHold.Pistol;
                var p = Gun(id, string.Empty, named.Hold, pistol ? V(0f, 0.045f, 0.18f) : V(0f, 0.095f, 0.72f), named.KickBack, named.KickPitch);
                p.SupportHandPosition = pistol ? V(-0.025f, -0.045f, 0f) : V(0f, 0.05f, 0.36f);
                p.SupportHandEuler = pistol ? beside : under;
                p.MagazinePosition = pistol ? V(0f, -0.1f, -0.01f) : V(0f, -0.1f, 0.16f);
                p.ActionPosition = pistol ? V(0f, 0.07f, 0f) : V(0.05f, 0.1f, 0.1f);
                p.MagazineChild = named.Hold == WeaponHold.Stockless ? string.Empty : PlaceholderWeapon.Magazine;
                if (named.Cycle == WeaponCycle.None)
                {
                    p.SlideChild = PlaceholderWeapon.Action;
                    p.SlideTravel = 0.05f;
                }
                else
                {
                    p.Cycle = WeaponCycle.Bolt;
                    p.BoltChild = PlaceholderWeapon.Action;
                    p.ActionTravel = 0.08f;
                    p.ReloadMotion = WeaponReloadMotion.Rounds;
                }

                entries.Add(p);
            }

            asset.Entries = entries.ToArray();
        }

        private static Entry Axe(string prefab) => new Entry
        {
            ModelId = "weapon.melee_fireaxe", PrefabName = prefab, Hold = WeaponHold.TwoHandedMelee,
            GripPosition = V(0.022f, 0f, 0.06f), GripEuler = V(90f, 90f, 0f),
            HasSupportHand = true, SupportHandPosition = V(-0.022f, 0.005f, -0.27f), SupportHandEuler = V(90f, -90f, 0f),
        };
    }
}
