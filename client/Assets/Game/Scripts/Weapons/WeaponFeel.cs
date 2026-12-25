using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Weapons
{
    /// <summary>
    /// How one weapon feels to the player who holds it (ADR 046): how it kicks in the hands, and the picture the camera takes
    /// of it. Client-only and never hashed, like the rest of <see cref="WeaponVisualDefinition"/>: no number in here moves a
    /// shot, what climbs is <c>RecoilModel</c> alone.
    /// </summary>
    [Serializable]
    public struct WeaponFeel
    {
        [Tooltip("The weapon's model asset id (WeaponDefinition.ModelId).")]
        public string ModelId;

        [Tooltip("A weapon without a feel of its own takes the first one with the same hold.")]
        public WeaponHold Hold;

        [Header("In the hands")]
        [Tooltip("Degrees the muzzle jumps up per shot.")]
        public float KickPitch;

        [Tooltip("Metres the weapon jumps back per shot.")]
        public float KickBack;

        [Tooltip("Degrees the chest gives way per shot.")]
        public float ChestPitch;

        [Tooltip("Degrees the chest turns per shot.")]
        public float ChestTwist;

        [Tooltip("Seconds until the shoulder is back; a small swing the other way ends at 1.35 times that.")]
        public float SettleSeconds;

        [Tooltip("0..1: how much calmer it is crouched.")]
        public float CrouchBrace;

        [Tooltip("Seconds of looking the weapon over.")]
        public float InspectSeconds;

        [Tooltip("Degrees the muzzle turns down in front of a wall.")]
        public float WallPitch;

        [Tooltip("Reloaded from empty, the old magazine falls to the ground.")]
        public bool DropsMagazine;

        [Header("The camera while aiming")]
        [Tooltip("Metres behind the shoulder.")]
        public float AimDistance;

        [Tooltip("Degrees.")]
        public float AimFieldOfView;

        [Tooltip("Metres beside and above the neck.")]
        public Vector2 AimShoulder;

        [Tooltip("Seconds from the hold to the aim.")]
        public float AimSeconds;

        [Header("The camera at a shot")]
        [Tooltip("Degrees the picture widens.")]
        public float ShotFov;

        [Tooltip("Metres the camera is pushed back.")]
        public float ShotPush;

        [Tooltip("Degrees the picture rolls.")]
        public float ShotRoll;

        public void Validate(List<string> problems)
        {
            var name = string.IsNullOrEmpty(ModelId) ? "A feel without a model id" : $"{ModelId} (feel)";
            if (string.IsNullOrEmpty(ModelId)) problems.Add($"{name}: name the weapon it belongs to.");
            Check(problems, name, "kick", KickPitch, 0f, 45f);
            Check(problems, name, "kick back", KickBack, 0f, 0.3f);
            Check(problems, name, "chest", ChestPitch, 0f, 15f);
            Check(problems, name, "chest turn", ChestTwist, 0f, 15f);
            Check(problems, name, "settle time", SettleSeconds, 0.03f, 2f);
            Check(problems, name, "calmer crouched", CrouchBrace, 0f, 0.9f);
            Check(problems, name, "time to look it over", InspectSeconds, 0.5f, 6f);
            Check(problems, name, "fold at a wall", WallPitch, 0f, 80f);
            Check(problems, name, "camera distance", AimDistance, 0.5f, 5f);
            Check(problems, name, "field of view", AimFieldOfView, 20f, 80f);
            Check(problems, name, "camera beside", AimShoulder.x, 0f, 1f);
            Check(problems, name, "camera above", AimShoulder.y, -0.2f, 0.6f);
            Check(problems, name, "time to aim", AimSeconds, 0f, 1f);
            Check(problems, name, "widening at a shot", ShotFov, 0f, 10f);
            Check(problems, name, "push at a shot", ShotPush, 0f, 0.3f);
            Check(problems, name, "roll at a shot", ShotRoll, 0f, 10f);
        }

        private static void Check(List<string> problems, string name, string what, float value, float least, float most)
        {
            if (!(value >= least && value <= most))
            {
                problems.Add($"{name}: {what} is {value:0.###}, it must be {least:0.###} to {most:0.###}.");
            }
        }
    }
}
