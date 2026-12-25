using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Weapons
{
    /// <summary>How a weapon is held: which <see cref="WeaponVisualDefinition.HoldProfile"/> it uses.</summary>
    public enum WeaponHold : byte
    {
        /// <summary>A long gun with a stock against the shoulder.</summary>
        Rifle = 0,

        Pistol = 1,

        /// <summary>A long gun without a stock.</summary>
        Stockless = 2,

        /// <summary>Two hands on a shaft, swung.</summary>
        TwoHandedMelee = 3,
    }

    /// <summary>What the hand does between two shots.</summary>
    public enum WeaponCycle : byte
    {
        /// <summary>The weapon loads itself.</summary>
        None = 0,

        /// <summary>The right hand pulls the action straight back and pushes it home.</summary>
        Bolt = 1,

        /// <summary>The right hand swings the action about its own pivot, with the hand in it.</summary>
        Lever = 2,
    }

    /// <summary>What a reload looks like.</summary>
    public enum WeaponReloadMotion : byte
    {
        /// <summary>The left hand swaps the magazine child.</summary>
        Magazine = 0,

        /// <summary>The magazine child swings out to the left and is filled (a revolver's cylinder).</summary>
        SwingOut = 1,

        /// <summary>The left hand puts in rounds one by one.</summary>
        Rounds = 2,
    }

    /// <summary>
    /// How weapon models sit in the hands and move (ADR 005 W13, W18): grip, support hand, muzzle, moving children, the
    /// hold poses and the kick. Client-only presentation, committed and <b>not</b> hashed (a visual tweak never changes the
    /// content hash). One entry per model asset id <b>and</b> resolved prefab, because a placeholder gun and a local Synty
    /// mesh need different offsets: <see cref="Entry.PrefabName"/> empty = the placeholder; otherwise the name of the local
    /// override's prefab (a name only, never a GUID or path of a paid asset). <c>Game.Player.PlayerWeaponView</c> reads it
    /// every frame, so edits in play mode show at once.
    /// <para>
    /// Spaces: the <b>weapon's</b> space is the model's (barrel along +Z, up +Y, origin near the grip). A <b>palm</b>
    /// rotation has forward = along the fingers and up = out of the back of the hand. A hold pose is the weapon in the
    /// <b>hold frame</b>: origin at the right shoulder, forward along the look.
    /// </para>
    /// </summary>
    [CreateAssetMenu(menuName = "Game/Weapons/Weapon Visual", fileName = "WeaponVisuals")]
    public sealed class WeaponVisualDefinition : ScriptableObject
    {
        /// <summary>A position and rotation of the weapon in the hold frame.</summary>
        [Serializable]
        public struct HoldPose
        {
            public Vector3 Position;
            public Vector3 Euler;

            [Tooltip("Degrees the upper body is turned to the right under the head (brings the left hand forward).")]
            public float TorsoYaw;

            public HoldPose(Vector3 position, Vector3 euler, float torsoYaw)
            {
                Position = position;
                Euler = euler;
                TorsoYaw = torsoYaw;
            }
        }

        /// <summary>The poses of one <see cref="WeaponHold"/>.</summary>
        [Serializable]
        public sealed class HoldProfile
        {
            public WeaponHold Hold;
            public HoldPose Ready;
            public HoldPose Aim;
            public HoldPose Sprint;

            [Tooltip("The weapon on its way between the hold and the place where it is put away.")]
            public HoldPose Passing;

            [Tooltip("On the way from the hold to the passing pose, half way (metres x 4): the stock comes round the shoulder.")]
            public Vector3 PassArc;

            [Tooltip("Where the right elbow points in the passing pose, body axes (back only).")]
            public Vector3 PassElbow;

            [Tooltip("It is put away at the right hip; else on the back, over the right shoulder.")]
            public bool StowOnHip;

            [Tooltip("Where it is put away: from the hip bone, or from the right shoulder of the turned chest; body axes.")]
            public Vector3 StowPosition;

            public Vector3 StowEuler;

            [Tooltip("On the way between the passing pose and the stow place, half way (metres x 4): over the shoulder, not through it.")]
            public Vector3 StowArc;

            public HoldPose Reload;

            [Tooltip("The way out of the sprint carry back to the hold, added half way (metres x 4): round the chest and the elbow.")]
            public Vector3 SprintExit;

            [Tooltip("Degrees the head leans onto the weapon while aiming.")]
            public float AimHeadTilt;

            [Tooltip("Degrees the upper body straightens up while crouched, so the weapon stays out of the face.")]
            public float CrouchTorsoPitch;

            [Tooltip("Crouched and sprinting, the weapon leans this many degrees out to the right, so the head does not hide it from the camera.")]
            public float LeanOut;

            [Tooltip("The left hand stays on the weapon while sprinting.")]
            public bool SupportWhileSprinting = true;

            [Tooltip("Where the left hand fetches ammunition, in the hold frame without the look pitch.")]
            public Vector3 Pouch = new Vector3(-0.36f, -0.45f, 0.14f);

            [Header("Swing (melee only)")]
            [Tooltip("Asset id of a recorded body motion for the swing; without one on this PC the three poses below are used.")]
            public string SwingMotion;

            public HoldPose SwingRaised;
            public HoldPose SwingImpact;
            public HoldPose SwingFollow;
        }

        /// <summary>One model and prefab.</summary>
        [Serializable]
        public struct Entry
        {
            [Tooltip("The weapon's model asset id (WeaponDefinition.ModelId).")]
            public string ModelId;

            [Tooltip("Name of the resolved prefab; empty = the committed placeholder.")]
            public string PrefabName;

            [Tooltip("Name of the pack the prefab comes from (a folder of the owner's packs); empty = the first one with that name.")]
            public string PackName;

            [Tooltip("Moves the model in its local copy, metres, so that its grip is where the hand expects it.")]
            public Vector3 ModelOffset;

            [Tooltip("Turns the model in its local copy, degrees, so that it points along +Z.")]
            public Vector3 ModelEuler;

            public WeaponHold Hold;

            [Header("Hands (weapon space, metres and palm degrees)")]
            [Tooltip("Where the right palm touches the grip.")]
            public Vector3 GripPosition;

            public Vector3 GripEuler;

            [Tooltip("The right hand's fingers around the grip.")]
            public HandShape GripShape;

            [Tooltip("The left hand holds the weapon too.")]
            public bool HasSupportHand;

            public Vector3 SupportHandPosition;
            public Vector3 SupportHandEuler;

            [Tooltip("The left hand's fingers around the weapon.")]
            public HandShape SupportShape;

            [Header("Muzzle and kick")]
            [Tooltip("Muzzle point in the weapon's space, metres (tracers and flashes start here).")]
            public Vector3 MuzzlePosition;

            [Tooltip("Metres the weapon jumps back per shot.")]
            public float KickBack;

            [Tooltip("Degrees the muzzle jumps up per shot.")]
            public float KickPitch;

            [Header("Offsets on the hold's poses")]
            public Vector3 HoldOffset;

            [Tooltip("Added to the aim pose: puts this weapon's sight line in front of the eye, metres.")]
            public Vector3 AdsOffset;

            [Tooltip("The way into the sprint carry, round the right elbow: how far it dips (y, negative) and goes forward (z).")]
            public Vector3 SprintPath;

            [Tooltip("This weapon is carried in a sprint and reloaded in its own poses below, not the hold's: a long stock needs other room.")]
            public bool OwnPoses;

            [Tooltip("Added to the hold's stow place, body axes, metres.")]
            public Vector3 StowOffset;

            public HoldPose OwnSprint;
            public HoldPose OwnReload;
            public HoldPose OwnPassing;
            public Vector3 OwnSprintExit;
            public Vector3 OwnPassArc;
            public Vector3 OwnPassElbow;
            public Vector3 OwnStowArc;

            [Header("Moving parts (child names, empty = none)")]
            [Tooltip("Jumps back with every shot and when the action is worked.")]
            public string SlideChild;

            [Tooltip("The bolt or lever the right hand works.")]
            public string BoltChild;

            public string MagazineChild;

            [Tooltip("Metres the slide travels back.")]
            public float SlideTravel;

            public WeaponCycle Cycle;

            [Tooltip("Where the hand takes the action: a slide, a charging handle, a bolt or a lever.")]
            public Vector3 ActionPosition;

            [Tooltip("Bolt: metres back. Lever: degrees down.")]
            public float ActionTravel;

            public WeaponReloadMotion ReloadMotion;

            [Tooltip("Where the left hand takes the magazine, or puts in a round.")]
            public Vector3 MagazinePosition;

            [Tooltip("The left palm's rotation on the magazine (or the loading port), weapon space.")]
            public Vector3 MagazineHandEuler;

            [Tooltip("The left palm's rotation on the slide or charging handle, weapon space.")]
            public Vector3 ActionHandEuler;
        }

        public HoldProfile[] Holds = Array.Empty<HoldProfile>();

        public Entry[] Entries = Array.Empty<Entry>();

        [Tooltip("How each weapon kicks and how the camera shows it (ADR 046). One per model id.")]
        public WeaponFeel[] Feels = Array.Empty<WeaponFeel>();

        /// <summary>The feel of <paramref name="modelId"/>, else the first one held the same way.</summary>
        public bool TryFindFeel(string modelId, WeaponHold hold, out WeaponFeel feel)
        {
            var found = false;
            feel = default;
            foreach (var f in Feels ?? Array.Empty<WeaponFeel>())
            {
                if (f.ModelId == modelId)
                {
                    feel = f;
                    return true;
                }

                if (!found && f.Hold == hold)
                {
                    feel = f;
                    found = true;
                }
            }

            return found;
        }

        /// <summary>The entry of <paramref name="modelId"/> for <paramref name="prefabName"/>, else its placeholder entry.</summary>
        public bool TryFind(string modelId, string prefabName, out Entry entry)
        {
            var found = false;
            entry = default;
            foreach (var e in Entries ?? Array.Empty<Entry>())
            {
                if (e.ModelId != modelId)
                {
                    continue;
                }

                if ((e.PrefabName ?? string.Empty) == (prefabName ?? string.Empty))
                {
                    entry = e;
                    return true;
                }

                if (string.IsNullOrEmpty(e.PrefabName) && !found)
                {
                    entry = e;
                    found = true;
                }
            }

            return found;
        }

        /// <summary>The poses of <paramref name="hold"/>, or null.</summary>
        public HoldProfile FindHold(WeaponHold hold)
        {
            foreach (var profile in Holds ?? Array.Empty<HoldProfile>())
            {
                if (profile != null && profile.Hold == hold)
                {
                    return profile;
                }
            }

            return null;
        }

        public List<string> Validate()
        {
            var problems = new List<string>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in Entries ?? Array.Empty<Entry>())
            {
                if (string.IsNullOrEmpty(e.ModelId))
                {
                    problems.Add("An entry has no model id.");
                    continue;
                }

                if (!keys.Add(e.ModelId + "|" + e.PrefabName))
                {
                    problems.Add($"{e.ModelId} / '{e.PrefabName}': listed twice.");
                }

                if (FindHold(e.Hold) == null)
                {
                    problems.Add($"{e.ModelId} / '{e.PrefabName}': no hold profile for {e.Hold}.");
                }

                if (e.KickBack < 0f || e.KickBack > 0.3f || e.KickPitch < 0f || e.KickPitch > 45f)
                {
                    problems.Add($"{e.ModelId} / '{e.PrefabName}': the kick must be 0..0.3 m and 0..45 degrees.");
                }

                if (e.Cycle != WeaponCycle.None && string.IsNullOrEmpty(e.BoltChild))
                {
                    problems.Add($"{e.ModelId} / '{e.PrefabName}': {e.Cycle} needs a bolt child.");
                }

                if (IsPath(e.PrefabName))
                {
                    problems.Add($"{e.ModelId}: prefab name '{e.PrefabName}' must be a name, not a path.");
                }

                if (IsPath(e.PackName))
                {
                    problems.Add($"{e.ModelId}: pack name '{e.PackName}' must be a name, not a path.");
                }
            }

            keys.Clear();
            foreach (var f in Feels ?? Array.Empty<WeaponFeel>())
            {
                f.Validate(problems);
                if (!string.IsNullOrEmpty(f.ModelId) && !keys.Add(f.ModelId))
                {
                    problems.Add($"{f.ModelId} (feel): listed twice.");
                }
            }

            return problems;
        }

        private static bool IsPath(string name) => name != null && (name.Contains("/") || name.Contains("\\"));
    }
}
