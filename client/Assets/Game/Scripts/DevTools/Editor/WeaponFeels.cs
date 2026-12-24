using System;
using System.Collections.Generic;
using System.Linq;
using Game.Net;
using Game.Net.Combat;
using Game.Net.FishNet.Editor;
using Game.Player;
using Game.Weapons;
using UnityEditor;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// How a weapon feels (<see cref="WeaponFeel"/>, ADR 046) for the Weapon Creator: the numbers in the owner's words and
    /// units, and which model has which. A weapon that looks like another one also feels like it: a feel belongs to a model.
    /// Undo is the caller's, but for <see cref="Restore"/>.
    /// </summary>
    public static class WeaponFeels
    {
        public delegate void Edit(ref WeaponFeel feel);

        /// <summary>One number as it is shown. Its limits are inside those of <see cref="WeaponFeel.Validate"/>.</summary>
        public sealed class Field
        {
            public string Name, Unit, Hint;
            public float Least, Most;
            public bool OnlyGuns;
            public Func<WeaponFeel, float> Get;
            public Func<WeaponFeel, float, WeaponFeel> Set;
        }

        private static Field F(string name, string unit, float least, float most, Func<WeaponFeel, float> get, Func<WeaponFeel, float, WeaponFeel> set,
            string hint = null, bool onlyGuns = false) =>
            new Field { Name = name, Unit = unit, Least = least, Most = most, Get = get, Set = set, Hint = hint, OnlyGuns = onlyGuns };

        public static readonly Field[] InTheHands =
        {
            F("Jumps up", "degrees", 0f, 45f, f => f.KickPitch, (f, v) => { f.KickPitch = v; return f; }, "With every shot. Only a picture: the recoil of the aim is above.", true),
            F("Jumps back", "cm", 0f, 30f, f => f.KickBack * 100f, (f, v) => { f.KickBack = v / 100f; return f; }, null, true),
            F("The chest gives way", "degrees", 0f, 15f, f => f.ChestPitch, (f, v) => { f.ChestPitch = v; return f; }),
            F("The chest turns", "degrees", 0f, 15f, f => f.ChestTwist, (f, v) => { f.ChestTwist = v; return f; }),
            F("Back in place after", "s", 0.03f, 2f, f => f.SettleSeconds, (f, v) => { f.SettleSeconds = v; return f; }, "Longer = the weapon feels heavier."),
            F("Calmer when crouched", "%", 0f, 90f, f => f.CrouchBrace * 100f, (f, v) => { f.CrouchBrace = v / 100f; return f; }),
            F("Looking it over", "s", 0.5f, 6f, f => f.InspectSeconds, (f, v) => { f.InspectSeconds = v; return f; }, "Key V."),
            F("Turns down at a wall", "degrees", 0f, 80f, f => f.WallPitch, (f, v) => { f.WallPitch = v; return f; }, null, true),
        };

        public static readonly Field[] WhileAiming =
        {
            F("Behind the shoulder", "m", 0.5f, 3.5f, f => f.AimDistance, (f, v) => { f.AimDistance = v; return f; }, "Smaller = closer."),
            F("Field of view", "degrees", 20f, 60f, f => f.AimFieldOfView, (f, v) => { f.AimFieldOfView = v; return f; }, "Smaller = everything looks nearer. Not aiming it is 60."),
            F("Beside the head", "cm", 0f, 75f, f => f.AimShoulder.x * 100f, (f, v) => { f.AimShoulder.x = v / 100f; return f; }),
            F("Above the eyes", "cm", -20f, 45f, f => f.AimShoulder.y * 100f, (f, v) => { f.AimShoulder.y = v / 100f; return f; }),
            F("Time to aim", "s", 0f, 1f, f => f.AimSeconds, (f, v) => { f.AimSeconds = v; return f; }, "Of the picture only. A scope opens as fast on every weapon."),
        };

        public static readonly Field[] AtAShot =
        {
            F("The picture widens", "degrees", 0f, 10f, f => f.ShotFov, (f, v) => { f.ShotFov = v; return f; }),
            F("The camera moves back", "cm", 0f, 15f, f => f.ShotPush * 100f, (f, v) => { f.ShotPush = v / 100f; return f; }),
            F("The picture tilts", "degrees", 0f, 10f, f => f.ShotRoll, (f, v) => { f.ShotRoll = v; return f; }),
        };

        /// <summary>It has numbers of its own: one of the game's first weapons as it came, or one with a model chosen for it.</summary>
        public static bool HasOwn(WeaponDefinition weapon) => WeaponModelSetup.HasOwnModel(weapon) || weapon.ModelId == weapon.Id && WeaponVisualsGenerator.IsStarter(weapon.Id);

        /// <summary>What the game uses for this model now.</summary>
        public static WeaponFeel Of(WeaponVisualDefinition visuals, string modelId)
        {
            var hold = visuals.TryFind(modelId, string.Empty, out var entry) ? entry.Hold : WeaponHold.Rifle;
            visuals.TryFindFeel(modelId, hold, out var feel);
            return feel;
        }

        /// <summary>Changes the numbers of one model. One that borrowed them until now gets a copy first.</summary>
        public static void Change(WeaponVisualDefinition visuals, string modelId, Edit edit)
        {
            var feel = Of(visuals, modelId);
            edit(ref feel);
            Put(visuals, modelId, feel);
        }

        /// <summary>Writes the feel of a model. Its look has the same kick for players far away, so that follows.</summary>
        public static void Put(WeaponVisualDefinition visuals, string modelId, WeaponFeel feel)
        {
            feel.ModelId = modelId;
            var feels = visuals.Feels ?? Array.Empty<WeaponFeel>();
            var index = Array.FindIndex(feels, f => f.ModelId == modelId);
            if (index >= 0)
            {
                feels[index] = feel;
            }
            else
            {
                visuals.Feels = feels.Append(feel).ToArray();
            }

            for (var i = 0; i < visuals.Entries.Length; i++)
            {
                if (visuals.Entries[i].ModelId == modelId)
                {
                    (visuals.Entries[i].KickPitch, visuals.Entries[i].KickBack) = (feel.KickPitch, feel.KickBack);
                }
            }
        }

        /// <summary>Gives a model the feel back it had before, with Undo, and marks the file to be saved.</summary>
        public static void Restore(WeaponVisualDefinition visuals, string modelId, in WeaponFeel feel)
        {
            Undo.RecordObject(visuals, "Choose weapon model");
            Put(visuals, modelId, feel);
            EditorUtility.SetDirty(visuals);
        }

        /// <summary>The hand takes a whole magazine out of this model: nothing falls from a cylinder or a gun loaded round by round.</summary>
        public static bool HasAMagazineToDrop(WeaponVisualDefinition visuals, string modelId) =>
            WeaponModelSetup.TryFindEntries(visuals, modelId, out var model, out _) && model.ReloadMotion == WeaponReloadMotion.Magazine && !string.IsNullOrEmpty(model.MagazineChild);

        /// <summary>A model of its own starts with the feel of the weapon it was made from, if both are held alike.</summary>
        public static void Copy(WeaponVisualDefinition visuals, string fromModelId, string toModelId, WeaponHold hold)
        {
            if (Has(visuals, toModelId))
            {
                Put(visuals, toModelId, visuals.Feels.First(f => f.ModelId == toModelId)); // it was here before: its new look takes the numbers it had
                return;
            }

            if (!visuals.TryFindFeel(fromModelId, hold, out var feel) || feel.Hold != hold && !visuals.TryFindFeel(string.Empty, hold, out feel))
            {
                return;
            }

            feel.Hold = hold;
            Put(visuals, toModelId, feel);
        }

        public static bool Has(WeaponVisualDefinition visuals, string modelId) => (visuals.Feels ?? Array.Empty<WeaponFeel>()).Any(f => f.ModelId == modelId);

        public static void Remove(WeaponVisualDefinition visuals, string modelId) =>
            visuals.Feels = (visuals.Feels ?? Array.Empty<WeaponFeel>()).Where(f => f.ModelId != modelId).ToArray();

        /// <summary>The first weapon whose numbers this one can go back to: itself, or the one of its type.</summary>
        public static string StarterOf(WeaponDefinition weapon) => WeaponVisualsGenerator.IsStarter(weapon.Id) ? weapon.Id : weapon.Class switch
        {
            WeaponClass.Pistol => "weapon.pistol_light",
            WeaponClass.Shotgun => "weapon.shotgun_pump",
            WeaponClass.Sniper => "weapon.sniper_bolt",
            WeaponClass.Melee => "weapon.melee_fireaxe",
            _ => "weapon.ar_carbine",
        };

        /// <summary>Puts the numbers back the game came with. How it is held stays.</summary>
        public static void Reset(WeaponVisualDefinition visuals, WeaponDefinition weapon)
        {
            var hold = Of(visuals, weapon.ModelId).Hold;
            var feel = WeaponVisualsGenerator.StarterFeel(StarterOf(weapon));
            feel.Hold = hold;
            Put(visuals, weapon.ModelId, feel);
        }

        /// <summary>What is wrong with the feel of one model, in the words of the checks.</summary>
        public static List<string> Problems(WeaponVisualDefinition visuals, string modelId)
        {
            var problems = new List<string>();
            var camera = AssetDatabase.LoadAssetAtPath<ThirdPersonCameraDefinition>(GreyBoxSceneGenerator.CameraDefinitionPath);
            var hitboxes = AssetDatabase.LoadAssetAtPath<HitboxLayoutDefinition>(NetSceneSetup.HitboxDefinitionPath);
            foreach (var feel in (visuals.Feels ?? Array.Empty<WeaponFeel>()).Where(f => f.ModelId == modelId))
            {
                feel.Validate(problems);
                if (camera != null && hitboxes != null && ThirdPersonCameraDefinition.LargestShoulderOffset(camera.Settings, feel) > hitboxes.Shots.ParallaxRadius)
                {
                    problems.Add(ThirdPersonCameraDefinition.ParallaxProblem(camera.Settings, hitboxes.Shots, new[] { feel }));
                }
            }

            return problems;
        }
    }
}
