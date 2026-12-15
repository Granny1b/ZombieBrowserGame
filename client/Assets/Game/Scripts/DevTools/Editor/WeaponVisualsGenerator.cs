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

        /// <summary>Writes the numbers below into the committed asset again (after changing them, or after Fit Hands).</summary>
        [MenuItem("Tools/Setup/Regenerate Weapon Visuals", priority = 8)]
        public static void Regenerate()
        {
            var asset = Ensure();
            Fill(asset);
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
        }

        private static Vector3 V(float x, float y, float z) => new Vector3(x, y, z);

        private static HoldPose P(Vector3 position, Vector3 euler, float torsoYaw) => new HoldPose(position, euler, torsoYaw);

        /// <param name="fitted">False: the hands as written here, before <see cref="WeaponHandFits"/> (where a fit starts).</param>
        public static void Fill(WeaponVisualDefinition asset, bool fitted = true)
        {
            asset.Holds = new[]
            {
                new HoldProfile
                {
                    Hold = WeaponHold.Rifle,
                    Ready = P(V(0.08f, -0.08f, 0.38f), V(2f, 2f, 0f), 35f),
                    Aim = P(V(0f, 0.034f, 0.45f), V(0f, 0f, 0f), 33f),
                    Sprint = P(V(-0.07f, -0.23f, 0.30f), V(-29f, -49f, -3f), 10f),
                    Lowered = P(V(-0.02f, -0.45f, 0.26f), V(58f, -20f, 0f), 5f),
                    Reload = P(V(0.04f, -0.03f, 0.39f), V(-20f, -10f, -20f), 22f),
                    AimHeadTilt = 15f,
                    SupportWhileSprinting = true,
                    CrouchTorsoPitch = 28f,
                },
                new HoldProfile
                {
                    Hold = WeaponHold.Pistol,
                    Ready = P(V(0.03f, -0.11f, 0.46f), V(3f, 0f, 0f), 7f),
                    Aim = P(V(-0.06f, 0.086f, 0.56f), V(0f, 0f, 0f), 5f),
                    Sprint = P(V(0.02f, -0.27f, 0.28f), V(14f, -14f, 0f), 2f),
                    Lowered = P(V(0.06f, -0.45f, 0.14f), V(66f, 0f, 0f), 0f),
                    Reload = P(V(0.04f, -0.02f, 0.38f), V(-24f, -12f, -14f), 6f),
                    AimHeadTilt = 3f,
                    SupportWhileSprinting = false,
                    CrouchTorsoPitch = 28f,
                },
                new HoldProfile
                {
                    Hold = WeaponHold.Stockless,
                    Ready = P(V(0.08f, -0.10f, 0.36f), V(1f, 3f, 0f), 34f),
                    Aim = P(V(-0.01f, 0.047f, 0.46f), V(0f, 0f, 0f), 33f),
                    Sprint = P(V(-0.07f, -0.217f, 0.296f), V(-28f, -52f, -9f), 10f),
                    Lowered = P(V(-0.02f, -0.45f, 0.18f), V(60f, -20f, 0f), 5f),
                    Reload = P(V(0.04f, -0.06f, 0.35f), V(-18f, -8f, 25f), 22f),
                    AimHeadTilt = 8f,
                    SupportWhileSprinting = true,
                    CrouchTorsoPitch = 28f,
                },
                new HoldProfile
                {
                    Hold = WeaponHold.TwoHandedMelee,
                    Ready = P(V(0.064f, -0.13f, 0.374f), V(-66f, -17f, 3f), 16f),
                    Aim = P(V(-0.052f, -0.12f, 0.371f), V(-80f, -28f, 3f), 17f),
                    Sprint = P(V(-0.082f, -0.222f, 0.345f), V(-46f, -35f, -5f), 5f),
                    Lowered = P(V(0f, -0.467f, 0.143f), V(14f, -21f, -4f), 0f),
                    Reload = P(V(-0.08f, -0.20f, 0.33f), V(-58f, -25f, 0f), 15f),
                    SupportWhileSprinting = true,
                    SwingRaised = P(V(0.067f, 0.183f, 0.281f), V(-115f, 8f, -6f), 33f),
                    SwingImpact = P(V(-0.063f, -0.074f, 0.512f), V(-50f, -6f, -4f), 3f),
                    SwingFollow = P(V(-0.223f, -0.382f, 0.385f), V(-12f, -32f, -13f), -22f),
                    CrouchTorsoPitch = 28f,
                },
            };

            var grip = V(2f, -3f, -98f);
            var under = V(-8f, 44f, 150f);
            var beside = V(0f, 17f, 104f);
            var entries = new List<Entry>();

            Entry Gun(string id, string prefab, WeaponHold hold, Vector3 muzzle, float kickBack, float kickPitch) => new Entry
            {
                ModelId = id, PrefabName = prefab, Hold = hold, MuzzlePosition = muzzle, KickBack = kickBack, KickPitch = kickPitch,
                GripPosition = V(0.02f, -0.035f, -0.03f), GripEuler = grip, HasSupportHand = true, SupportHandEuler = under,
                MagazineHandEuler = V(-35f, 35f, 100f), ActionHandEuler = V(0f, 80f, 20f),
            };

            // ---------------------------------------------------------------- the owner's models (names only)
            var e = Gun("weapon.ar_carbine", "SM_Wep_AssaultRifle_03", WeaponHold.Rifle, V(0f, 0.1f, 0.715f), 0.02f, 1.2f);
            e.SupportHandPosition = V(0f, 0.07f, 0.33f);
            e.SprintPath = V(0f, -0.1f, 0.42f);
            e.HoldOffset = V(0f, 0f, 0.024f);
            e.AdsOffset = V(0f, 0f, -0.006f);
            e.SlideChild = "SM_Wep_AssaultRifle_03_Slide_01";
            e.SlideTravel = 0.05f;
            e.ActionPosition = V(0f, 0.14f, 0.0f);
            e.ActionHandEuler = V(-24f, 83f, 21f);
            e.MagazineChild = "SM_Wep_AssaultRifle_03_Magazine_01";
            e.MagazinePosition = V(0f, -0.13f, 0.16f);
            entries.Add(e);

            e = Gun("weapon.ar_battle", "SM_Wep_AssaultRifle_01", WeaponHold.Rifle, V(0f, 0.088f, 0.725f), 0.025f, 1.8f);
            e.SupportHandPosition = V(0f, 0.02f, 0.34f);
            e.SprintPath = V(0f, -0.2f, 0.36f);
            e.HoldOffset = V(0f, 0f, 0.022f);
            e.AdsOffset = V(0f, 0f, -0.022f);
            e.SlideChild = "SM_Wep_AssaultRifle_01_Slide_01";
            e.SlideTravel = 0.07f;
            e.ActionPosition = V(0.03f, 0.13f, 0.19f);
            e.ActionHandEuler = V(-10f, 82f, 20f);
            e.MagazineChild = "SM_Wep_AssaultRifle_01_Magazine_01";
            e.MagazinePosition = V(0f, -0.11f, 0.2f);
            entries.Add(e);

            e = Gun("weapon.pistol_light", "SM_Wep_Pistol_01", WeaponHold.Pistol, V(0f, 0.061f, 0.215f), 0.02f, 6f);
            e.SupportHandPosition = V(-0.025f, -0.045f, 0.0f);
            e.SprintPath = V(0f, 0.15f, 0.42f);
            e.SupportHandEuler = beside;
            e.SlideChild = "SM_Wep_Pistol_01_Slide_01";
            e.SlideTravel = 0.04f;
            e.ActionPosition = V(0f, 0.09f, -0.01f);
            e.MagazineChild = "SM_Wep_Pistol_01_Magazine_01";
            e.MagazinePosition = V(0f, -0.18f, -0.035f);
            e.MagazineHandEuler = V(-28f, 38f, 93f);
            entries.Add(e);

            e = Gun("weapon.pistol_heavy", "SM_Wep_Revolver_01", WeaponHold.Pistol, V(0f, 0.075f, 0.325f), 0.03f, 13f);
            e.SupportHandPosition = V(-0.025f, -0.045f, 0.0f);
            e.SprintPath = V(0f, 0.15f, 0.42f);
            e.SupportHandEuler = beside;
            e.MagazineChild = "SM_Wep_Revolver_01_Cylinder_Spin_01";
            e.ReloadMotion = WeaponReloadMotion.SwingOut;
            e.MagazinePosition = V(-0.03f, 0.054f, 0.09f);
            e.ActionPosition = V(-0.03f, 0.054f, 0.09f);
            entries.Add(e);

            e = Gun("weapon.shotgun_pump", "SM_Wep_Shotgun_01", WeaponHold.Stockless, V(0f, 0.058f, 0.53f), 0.05f, 8f);
            e.GripPosition = V(0.02f, -0.02f, -0.03f);
            e.GripEuler = V(6f, -9f, -97f);
            e.SupportHandPosition = V(0f, 0.0f, 0.34f);
            e.SprintPath = V(0f, -0.1f, 0.42f);
            e.Cycle = WeaponCycle.Lever;
            e.BoltChild = "SM_Wep_Shotgun_01_Handle_01";
            e.ActionPosition = V(0.02f, -0.05f, -0.005f);
            e.ActionTravel = -48f;
            e.ReloadMotion = WeaponReloadMotion.Rounds;
            e.MagazinePosition = V(0f, 0f, 0.17f);
            e.MagazineHandEuler = V(-16f, 37f, 97f);
            entries.Add(e);

            e = Gun("weapon.sniper_bolt", "SM_Wep_HuntingRifle_01", WeaponHold.Rifle, V(0f, 0.045f, 0.965f), 0.03f, 6f);
            e.GripPosition = V(0.022f, -0.02f, -0.035f);
            e.GripEuler = V(6f, -9f, -97f);
            e.SupportHandPosition = V(0f, -0.01f, 0.27f);
            e.SprintPath = V(-0.2f, -0.2f, 0.42f);
            e.HoldOffset = V(0.02f, 0.02f, 0.092f);
            e.OwnPoses = true;
            e.OwnSprint = P(V(-0.099f, -0.172f, 0.362f), V(-30f, -34f, 38f), 10f);
            e.OwnReload = P(V(0.105f, -0.01f, 0.49f), V(-12f, -6f, -14f), 24f);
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
                p.SprintPath = named.SprintPath;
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

            for (var i = 0; fitted && i < entries.Count; i++)
            {
                entries[i] = Fitted(entries[i]);
            }

            asset.Entries = entries.ToArray();
        }

        /// <summary>The hands as fitted to the model's surface; a model that was never fitted keeps the points above.</summary>
        private static Entry Fitted(Entry e)
        {
            if (!WeaponHandFits.All.TryGetValue($"{e.ModelId}|{e.PrefabName}", out var fit))
            {
                e.GripShape = e.SupportShape = HandShape.Pinch;
                return e;
            }

            e.GripPosition = fit.Right.Position;
            e.GripEuler = fit.Right.Euler;
            e.GripShape = fit.Right.Shape;
            if (e.HasSupportHand)
            {
                e.SupportHandPosition = fit.Left.Position;
                e.SupportHandEuler = fit.Left.Euler;
                e.SupportShape = fit.Left.Shape;
            }

            return e;
        }

        private static Entry Axe(string prefab) => new Entry
        {
            ModelId = "weapon.melee_fireaxe", PrefabName = prefab, Hold = WeaponHold.TwoHandedMelee,
            GripPosition = V(0.017f, -0.005f, 0.06f), GripEuler = V(60f, -32f, -126f),
            HasSupportHand = true, SupportHandPosition = V(-0.002f, -0.018f, -0.27f), SupportHandEuler = V(7f, 98f, -179f),
        };
    }
}
