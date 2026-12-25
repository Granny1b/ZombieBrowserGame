using System;
using System.Collections.Generic;
using System.Linq;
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
    /// truth: tune it in its inspector while playing. Only the starter weapons' entries are ours to write again; those of
    /// weapons made in the Weapon Creator stay as they are (ADR 012 E6).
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

        /// <summary>
        /// Writes the holds and hands below into the committed asset again (after changing them, or after Fit Hands). A feel that
        /// is in the asset stays: a changed number in Feels gets there with "Back to the first numbers" in the Weapon Creator.
        /// </summary>
        [MenuItem("Tools/Setup/Regenerate Weapon Visuals", priority = 8)]
        public static void Regenerate()
        {
            var asset = Ensure();
            Fill(asset);
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
        }

        /// <summary>The entries of this model id come from the numbers below; all others belong to the owner.</summary>
        public static bool IsStarter(string modelId) => Array.IndexOf(StarterWeaponsGenerator.WeaponIds, modelId) >= 0;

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
                    Aim = P(V(-0.03f, 0.023f, 0.46f), V(0f, 0f, 0f), 33f),
                    Sprint = P(V(-0.07f, -0.23f, 0.30f), V(-29f, -49f, -3f), 10f),
                    Passing = P(V(0.115f, 0.122f, 0.206f), V(-77f, -123f, 126f), 14f),
                    PassArc = V(0.48f, 0.1f, 0.36f),
                    PassElbow = V(-0.75f, -1f, 0.5f),
                    StowPosition = V(0.05f, 0.1f, -0.175f),
                    StowEuler = V(-262f, 6f, -33f),
                    StowArc = V(0.1f, 0.35f, 0f),
                    SprintExit = V(0f, 0.55f, 0.46f),
                    Reload = P(V(0.045f, -0.02f, 0.395f), V(-20f, -10f, -20f), 22f),
                    AimHeadTilt = 28f,
                    SupportWhileSprinting = true,
                    CrouchTorsoPitch = 28f,
                },
                new HoldProfile
                {
                    Hold = WeaponHold.Pistol,
                    Ready = P(V(-0.10f, -0.13f, 0.44f), V(3f, 0f, 0f), 0f),
                    Aim = P(V(-0.16f, 0.11f, 0.54f), V(0f, 0f, 0f), 0f),
                    Sprint = P(V(0.02f, -0.27f, 0.28f), V(14f, -14f, 0f), 2f),
                    Passing = P(V(0.08f, -0.30f, 0.22f), V(50f, 0f, 0f), 0f),
                    StowOnHip = true,
                    StowPosition = V(0.143f, 0.15f, 0f),
                    StowEuler = V(85f, -3f, -20f),
                    SprintExit = V(0f, 0.15f, 0.42f),
                    Reload = P(V(0.04f, -0.02f, 0.38f), V(-24f, -12f, -14f), 6f),
                    AimHeadTilt = 0f,
                    SupportWhileSprinting = false,
                    CrouchTorsoPitch = 28f,
                },
                new HoldProfile
                {
                    Hold = WeaponHold.Stockless,
                    Ready = P(V(0.08f, -0.10f, 0.36f), V(1f, 3f, 0f), 34f),
                    Aim = P(V(-0.05f, 0.055f, 0.47f), V(0f, 0f, 0f), 33f),
                    Sprint = P(V(-0.07f, -0.2f, 0.31f), V(-8f, -54f, -9f), 10f),
                    Passing = P(V(0.11f, 0.113f, 0.208f), V(-82f, -121f, 133f), 14f),
                    PassArc = V(0.1f, 0f, 0.1f),
                    PassElbow = V(-0.35f, -1f, 0.6f),
                    StowPosition = V(0.08f, 0.11f, -0.145f),
                    StowEuler = V(-259f, 7f, -31f),
                    StowArc = V(0.12f, 0.25f, 0f),
                    SprintExit = V(-0.1f, 0.2f, 0.42f),
                    Reload = P(V(0.04f, -0.06f, 0.35f), V(-18f, -8f, 25f), 22f),
                    AimHeadTilt = 16f,
                    SupportWhileSprinting = true,
                    CrouchTorsoPitch = 28f,
                },
                new HoldProfile
                {
                    Hold = WeaponHold.TwoHandedMelee,
                    Ready = P(V(0.05f, -0.13f, 0.42f), V(-76f, -17f, 3f), 26f),
                    Aim = P(V(0.03f, 0f, 0.33f), V(-98f, -8f, 0f), 24f),
                    Sprint = P(V(0f, -0.16f, 0.30f), V(-88f, -10f, 0f), 8f),
                    Passing = P(V(0.115f, -0.282f, 0.272f), V(-30f, -3f, 20f), 8f),
                    StowOnHip = true,
                    StowPosition = V(0.205f, 0.12f, -0.18f),
                    StowEuler = V(56f, -7f, 28f),
                    StowArc = V(0.07f, -0.05f, 0f),
                    SprintExit = V(0f, 0f, 0.2f),
                    Reload = P(V(-0.08f, -0.20f, 0.33f), V(-58f, -25f, 0f), 15f),
                    SupportWhileSprinting = true,
                    SwingMotion = "motion.swing_two_handed",
                    SwingRaised = P(V(0.06f, 0.175f, 0.3f), V(-115f, 8f, -6f), 33f),
                    SwingImpact = P(V(0.03f, -0.02f, 0.5f), V(-45f, -14f, 10f), 8f),
                    SwingFollow = P(V(-0.16f, -0.36f, 0.37f), V(-2f, -60f, -6f), -26f),
                    CrouchTorsoPitch = 28f,
                    LeanOut = 24f,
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
            var e = Gun("weapon.ar_carbine", "SM_Wep_AssaultRifle_03", WeaponHold.Rifle, V(0f, 0.1f, 0.715f), 0.035f, 3f);
            e.SupportHandPosition = V(0f, 0.07f, 0.33f);
            e.SprintPath = V(0f, -0.1f, 0.42f);
            e.HoldOffset = V(0.005f, 0f, 0.024f);
            e.StowOffset = V(0.01f, 0.04f, 0f);
            e.AdsOffset = V(-0.002f, -0.003f, -0.006f);
            e.SlideChild = "SM_Wep_AssaultRifle_03_Slide_01";
            e.SlideTravel = 0.05f;
            e.ActionPosition = V(0f, 0.14f, 0.0f);
            e.ActionHandEuler = V(-24f, 83f, 21f);
            e.MagazineChild = "SM_Wep_AssaultRifle_03_Magazine_01";
            e.MagazinePosition = V(-0.014f, -0.13f, 0.16f);
            entries.Add(e);

            e = Gun("weapon.ar_battle", "SM_Wep_AssaultRifle_01", WeaponHold.Rifle, V(0f, 0.088f, 0.725f), 0.042f, 3.8f);
            e.SupportHandPosition = V(0f, 0.02f, 0.34f);
            e.SprintPath = V(0.12f, -0.2f, 0.36f);
            e.HoldOffset = V(0.024f, 0f, 0.022f);
            e.StowOffset = V(0.02f, 0.04f, 0f);
            e.AdsOffset = V(-0.011f, -0.008f, 0.004f);
            e.SlideChild = "SM_Wep_AssaultRifle_01_Slide_01";
            e.SlideTravel = 0.07f;
            e.ActionPosition = V(0.03f, 0.13f, 0.19f);
            e.ActionHandEuler = V(-10f, 82f, 20f);
            e.MagazineChild = "SM_Wep_AssaultRifle_01_Magazine_01";
            e.MagazinePosition = V(-0.014f, -0.11f, 0.2f);
            entries.Add(e);

            e = Gun("weapon.pistol_light", "SM_Wep_Pistol_01", WeaponHold.Pistol, V(0f, 0.061f, 0.215f), 0.035f, 13f);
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

            e = Gun("weapon.pistol_heavy", "SM_Wep_Revolver_01", WeaponHold.Pistol, V(0f, 0.075f, 0.325f), 0.06f, 24f);
            e.SupportHandPosition = V(-0.025f, -0.045f, 0.0f);
            e.SprintPath = V(0f, 0.15f, 0.42f);
            e.SupportHandEuler = beside;
            e.MagazineChild = "SM_Wep_Revolver_01_Cylinder_Spin_01";
            e.ReloadMotion = WeaponReloadMotion.SwingOut;
            e.MagazinePosition = V(-0.03f, 0.054f, 0.09f);
            e.ActionPosition = V(-0.035f, 0.05f, 0.08f); // the palm pushes the cylinder shut from the side
            e.ActionHandEuler = V(-25f, 35f, 100f);
            entries.Add(e);

            e = Gun("weapon.shotgun_pump", "SM_Wep_Shotgun_01", WeaponHold.Stockless, V(0f, 0.058f, 0.53f), 0.07f, 11f);
            e.GripPosition = V(0.02f, -0.02f, -0.03f);
            e.GripEuler = V(6f, -9f, -97f);
            e.SupportHandPosition = V(0f, 0.0f, 0.34f);
            e.SprintPath = V(0f, -0.1f, 0.42f);
            e.HoldOffset = V(0.015f, 0f, 0f);
            e.AdsOffset = V(-0.015f, 0f, 0f);
            e.Cycle = WeaponCycle.Lever;
            e.BoltChild = "SM_Wep_Shotgun_01_Handle_01";
            e.ActionPosition = V(0.02f, -0.05f, -0.005f);
            e.ActionTravel = -34f;
            e.ReloadMotion = WeaponReloadMotion.Rounds;
            e.MagazinePosition = V(0f, 0f, 0.17f);
            e.MagazineHandEuler = V(-16f, 37f, 97f);
            entries.Add(e);

            e = Gun("weapon.sniper_bolt", "SM_Wep_HuntingRifle_01", WeaponHold.Rifle, V(0f, 0.045f, 0.965f), 0.045f, 9f);
            e.GripPosition = V(0.022f, -0.02f, -0.035f);
            e.GripEuler = V(6f, -9f, -97f);
            e.SupportHandPosition = V(0f, -0.01f, 0.27f);
            e.SprintPath = V(-0.2f, -0.2f, 0.42f);
            e.HoldOffset = V(0.04f, 0.02f, 0.086f);
            e.AdsOffset = V(-0.04f, 0.02f, 0.002f);
            e.OwnPoses = true;
            e.OwnPassing = P(V(0.115f, 0.122f, 0.206f), V(-77f, -123f, 126f), 14f);
            e.OwnPassArc = V(0.2f, 0f, 0.36f);
            e.OwnPassElbow = V(-0.35f, -1f, 0.6f);
            e.OwnStowArc = V(0.3f, 0.3f, 0f);
            e.OwnSprintExit = V(-0.16f, 0.5f, 0.42f);
            e.OwnSprint = P(V(-0.099f, -0.172f, 0.362f), V(-30f, -34f, 38f), 10f);
            e.OwnReload = P(V(0.108f, -0.014f, 0.55f), V(-12.5f, -6f, -8f), 28f);
            e.Cycle = WeaponCycle.Bolt;
            e.BoltChild = "SM_Wep_HuntingRifle_01_Bolt_01";
            e.ActionPosition = V(0.05f, 0.03f, 0.05f);
            e.ActionTravel = 0.09f;
            e.ReloadMotion = WeaponReloadMotion.Rounds;
            e.MagazinePosition = V(-0.035f, 0.04f, 0.14f); // from the side, under the scope
            e.MagazineHandEuler = V(-20f, 25f, 115f);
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

            entries.AddRange(Array.FindAll(asset.Entries ?? Array.Empty<Entry>(), x => !IsStarter(x.ModelId)));
            asset.Entries = entries.ToArray();

            // What the owner set under "How it feels" stays, also for the first weapons; the numbers here are for those without.
            var there = asset.Feels ?? Array.Empty<WeaponFeel>();
            asset.Feels = there.Concat(Feels.Where(f => there.All(t => t.ModelId != f.ModelId))).ToArray();
            foreach (var feel in asset.Feels.Where(f => IsStarter(f.ModelId)))
            {
                WeaponFeels.Put(asset, feel.ModelId, feel);
            }
        }

        /// <summary>The feel one of the first weapons came with.</summary>
        public static WeaponFeel StarterFeel(string weaponId) => Array.Find(Feels, f => f.ModelId == weaponId);

        /// <summary>The artist's numbers for the starter weapons (HUNTER_HANDLING of 2026-12-24, ADR 046).</summary>
        private static readonly WeaponFeel[] Feels =
        {
            new WeaponFeel
            {
                ModelId = "weapon.ar_carbine", Hold = WeaponHold.Rifle,
                KickPitch = 2.62f, KickBack = 0.031f, ChestPitch = 0.78f, ChestTwist = 0.62f, SettleSeconds = 0.116f, CrouchBrace = 0.22f,
                InspectSeconds = 1.9f, WallPitch = 58f, DropsMagazine = true,
                AimDistance = 1.87f, AimFieldOfView = 46f, AimShoulder = new Vector2(0.585f, 0.168f), AimSeconds = 0.146f,
                ShotFov = 0.67f, ShotPush = 0.029f, ShotRoll = 0.26f,
            },
            new WeaponFeel
            {
                ModelId = "weapon.ar_battle", Hold = WeaponHold.Rifle,
                KickPitch = 4.2f, KickBack = 0.044f, ChestPitch = 1.41f, ChestTwist = 1.12f, SettleSeconds = 0.154f, CrouchBrace = 0.21f,
                InspectSeconds = 2.03f, WallPitch = 56f, DropsMagazine = true,
                AimDistance = 1.94f, AimFieldOfView = 45f, AimShoulder = new Vector2(0.6f, 0.186f), AimSeconds = 0.166f,
                ShotFov = 1.04f, ShotPush = 0.042f, ShotRoll = 0.38f,
            },
            new WeaponFeel
            {
                ModelId = "weapon.sniper_bolt", Hold = WeaponHold.Rifle,
                KickPitch = 7.7f, KickBack = 0.041f, ChestPitch = 2.12f, ChestTwist = 1.07f, SettleSeconds = 0.455f, CrouchBrace = 0.23f,
                InspectSeconds = 2.2f, WallPitch = 46f, DropsMagazine = false,
                AimDistance = 1.94f, AimFieldOfView = 42f, AimShoulder = new Vector2(0.61f, 0.18f), AimSeconds = 0.19f,
                ShotFov = 1.18f, ShotPush = 0.051f, ShotRoll = 0.37f,
            },
            new WeaponFeel
            {
                ModelId = "weapon.pistol_light", Hold = WeaponHold.Pistol,
                KickPitch = 10.8f, KickBack = 0.032f, ChestPitch = 1.1f, ChestTwist = 0.84f, SettleSeconds = 0.18f, CrouchBrace = 0.19f,
                InspectSeconds = 1.5f, WallPitch = 30f, DropsMagazine = true,
                AimDistance = 1.72f, AimFieldOfView = 47f, AimShoulder = new Vector2(0.56f, 0.165f), AimSeconds = 0.144f,
                ShotFov = 0.92f, ShotPush = 0.037f, ShotRoll = 0.39f,
            },
            new WeaponFeel
            {
                ModelId = "weapon.pistol_heavy", Hold = WeaponHold.Pistol,
                KickPitch = 19.8f, KickBack = 0.055f, ChestPitch = 2.4f, ChestTwist = 1.62f, SettleSeconds = 0.29f, CrouchBrace = 0.17f,
                InspectSeconds = 1.78f, WallPitch = 31f, DropsMagazine = false,
                AimDistance = 1.84f, AimFieldOfView = 46f, AimShoulder = new Vector2(0.58f, 0.178f), AimSeconds = 0.161f,
                ShotFov = 1.42f, ShotPush = 0.057f, ShotRoll = 0.59f,
            },
            new WeaponFeel
            {
                ModelId = "weapon.shotgun_pump", Hold = WeaponHold.Stockless,
                KickPitch = 10f, KickBack = 0.062f, ChestPitch = 2.9f, ChestTwist = 1.34f, SettleSeconds = 0.4f, CrouchBrace = 0.19f,
                InspectSeconds = 2.06f, WallPitch = 56f, DropsMagazine = false,
                AimDistance = 2.01f, AimFieldOfView = 48f, AimShoulder = new Vector2(0.6f, 0.198f), AimSeconds = 0.177f,
                ShotFov = 1.37f, ShotPush = 0.063f, ShotRoll = 0.49f,
            },
            new WeaponFeel
            {
                ModelId = "weapon.melee_fireaxe", Hold = WeaponHold.TwoHandedMelee,
                KickPitch = 0f, KickBack = 0f, ChestPitch = 3.8f, ChestTwist = 2.4f, SettleSeconds = 0.285f, CrouchBrace = 0.12f,
                InspectSeconds = 2f, WallPitch = 0f, DropsMagazine = false,
                AimDistance = 2.55f, AimFieldOfView = 53f, AimShoulder = new Vector2(0.61f, 0.215f), AimSeconds = 0.18f,
                ShotFov = 0.72f, ShotPush = 0.041f, ShotRoll = 0.44f,
            },
        };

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
