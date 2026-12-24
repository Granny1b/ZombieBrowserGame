using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Core;
using Game.Net.FishNet.Editor;
using Game.Player;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.DevTools.Editor
{
    /// <summary>
    /// Creates the git-ignored local asset registry override on the owner's PC (roadmap section 6, ADR 003 D1).
    /// Everything it writes is under <see cref="LocalFolder"/> (<c>.gitignore</c>: <c>client/Assets/AssetRegistry/Local*</c>):
    /// <list type="bullet">
    /// <item><see cref="ClipSetPath"/>: the <see cref="CharacterAnimationClipSet"/> (editor-only type), filled from Synty
    /// ANIMATION Base Locomotion (Polygon, masculine, in-place clips) when empty; edit it to choose other clips;</item>
    /// <item><see cref="ControllerPath"/>: our Animator Controller, generated from the clip set
    /// (<see cref="CharacterAnimatorGenerator"/>, speeds from the movement definition);</item>
    /// <item><see cref="PlayerPrefabPath"/>: the chosen character prefab, unpacked and trimmed (inactive alternative
    /// meshes removed, which keeps them out of the WebGL download; colliders removed; Animator with our controller,
    /// root motion off);</item>
    /// <item><see cref="RegistryPath"/>: the override registry, in a <c>Resources</c> folder so client builds load it
    /// by name (<see cref="AssetRegistry.LocalOverrideResourcePath"/>) with no committed reference;
    /// <c>BuildTools.BuildLinuxServer</c> moves that folder aside (<see cref="LocalAssetBuildRules"/>).</item>
    /// </list>
    /// The character prefab is the selected prefab asset (Project window), else <c>-characterPrefab &lt;asset path&gt;</c>
    /// on the command line, else the POLYGON Apocalypse <see cref="DefaultCharacterName"/> found by name under the paid
    /// asset folder. Nothing here is ever copied into Assets/Game, and no committed file references these assets.
    ///
    /// Command line: <c>-executeMethod Game.DevTools.Editor.LocalAssetRegistrySetup.CreateFromCommandLine [-characterPrefab path]</c>
    /// </summary>
    public static class LocalAssetRegistrySetup
    {
        public const string LocalFolder = "Assets/AssetRegistry/Local";
        public const string ResourcesFolder = LocalFolder + "/Resources";
        public const string RegistryPath = ResourcesFolder + "/" + AssetRegistry.LocalOverrideResourcePath + ".asset";
        public const string ClipSetPath = LocalFolder + "/Editor/PlayerAnimationClips.asset";
        public const string ControllerPath = LocalFolder + "/Animation/PlayerLocomotion.controller";
        public const string PlayerPrefabPath = LocalFolder + "/Characters/character.player.prefab";


        /// <summary>Default character (POLYGON Apocalypse, masculine rig), found by name.</summary>
        public const string DefaultCharacterName = "SM_Chr_Hunter_Male_01";

        public const string CharacterPrefabFlag = "-characterPrefab";

        /// <summary>
        /// The clip the Vault state plays (step S12). Synty ANIMATION Base Locomotion has no vault, climb or mantle clip
        /// (checked by name on 2026-12-14), so the running jump stands in; replace it in the clip set when a pack with one
        /// is imported.
        /// </summary>
        public const string VaultClipName = "A_Jump_Running_Masc";

        private const string Tag = "[Local Asset Registry]";

        [MenuItem("Tools/Setup/Create Local Asset Registry", priority = 3)]
        public static void CreateFromMenu() => EditorTaskRunner.Run("Create Local Asset Registry", () =>
        {
            var selected = Selection.activeObject as GameObject;
            var selectedPath = selected != null ? AssetDatabase.GetAssetPath(selected) : null;
            Create(!string.IsNullOrEmpty(selectedPath) && IsPaidAsset(selectedPath) ? selected : null);
        });

        [MenuItem("Tools/Setup/Regenerate Character Animator", priority = 4)]
        public static void RegenerateAnimatorFromMenu() => EditorTaskRunner.Run("Regenerate Character Animator", () =>
        {
            var clips = AssetDatabase.LoadAssetAtPath<CharacterAnimationClipSet>(ClipSetPath);
            if (clips == null)
            {
                throw new InvalidOperationException($"No clip set at {ClipSetPath}: run Tools > Setup > Create Local Asset Registry.");
            }

            var controller = CharacterAnimatorGenerator.CreateAt(ControllerPath, clips, MotorSettings());
            Relink(controller);
            Debug.Log($"{Tag} regenerated {ControllerPath}");
        });

        /// <summary>The clips and the model of the character on this PC; false without them.</summary>
        internal static bool TryCharacter(out CharacterAnimationClipSet clips, out GameObject prefab)
        {
            clips = AssetDatabase.LoadAssetAtPath<CharacterAnimationClipSet>(ClipSetPath);
            prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            return clips != null && prefab != null;
        }

        /// <summary>Builds the controller again after the clip set changed, for <paramref name="registry"/> as well.</summary>
        internal static void RenewAnimator(AssetRegistry registry, CharacterAnimationClipSet clips)
        {
            EditorUtility.SetDirty(clips);
            var controller = CharacterAnimatorGenerator.CreateAt(ControllerPath, clips, MotorSettings());
            Relink(controller);
            if (registry.TryGet(AssetRegistry.PlayerCharacterId, out var entry))
            {
                entry.Controller = controller;
                registry.Set(entry);
            }
        }

        /// <summary>Batch-mode entry point.</summary>
        public static void CreateFromCommandLine() => EditorTaskRunner.Run("Create Local Asset Registry", () =>
        {
            GameObject prefab = null;
            var path = CommandLineValue(CharacterPrefabFlag);
            if (!string.IsNullOrEmpty(path))
            {
                prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab == null)
                {
                    throw new InvalidOperationException($"{CharacterPrefabFlag} {path}: no prefab there.");
                }
            }

            Create(prefab);
        });

        private const string AllLooks = "Apply All Local Looks";

        [MenuItem("Tools/Setup/" + AllLooks, priority = 9)]
        public static void ApplyAllFromMenu() => EditorTaskRunner.Run(AllLooks, ApplyAll);

        /// <summary>The looks of the packages, always in the same order.</summary>
        public static IEnumerable<ILocalLook> Looks() => TypeCache.GetTypesDerivedFrom<ILocalLook>().Where(t => !t.IsAbstract)
            .OrderBy(t => t.FullName, StringComparer.Ordinal).Select(t => (ILocalLook)Activator.CreateInstance(t));

        /// <summary>
        /// Renews every look this PC has art for: HUD, weapons, sounds and each <see cref="ILocalLook"/>. The character is only
        /// made when there is none yet, because which one it is was the owner's choice. One that fails does not stop the others.
        /// </summary>
        public static void ApplyAll()
        {
            if (PaidFolders().Count == 0)
            {
                throw new InvalidOperationException($"None of {string.Join(", ", LocalAssetBuildRules.PaidAssetRoots)} exists on this machine.");
            }

            var problems = new List<string>();
            void Try(string name, Action apply)
            {
                try
                {
                    apply();
                }
                catch (Exception e)
                {
                    problems.Add($"{name}: {e.Message}");
                    Debug.LogException(e);
                }
            }

            var registry = LoadOrCreateRegistry();
            if (!registry.TryGet(AssetRegistry.PlayerCharacterId, out var player) || player.Prefab == null)
            {
                Try("character", () => Create(null, withOthers: false));
            }

            Try("HUD", () => LocalHudSetup.AddTo(registry));
            Try("weapons", () => LocalWeaponSetup.AddTo(registry));
            Try("sounds", () => LocalSoundSetup.AddTo(registry));
            var looks = 0;
            foreach (var look in Looks())
            {
                Try(look.GetType().Name, () => look.AddTo(registry));
                looks++;
            }

            SaveRegistry(registry);
            Debug.Log($"{Tag} HUD, weapons, sounds and {looks} looks of packages applied to {RegistryPath}, {problems.Count} problems");
            if (problems.Count > 0)
            {
                throw new InvalidOperationException(string.Join("\n", problems));
            }
        }

        /// <summary>Runs one look on this PC's registry and saves it: for the menu item and the batch entry point of a package.</summary>
        public static void Apply(ILocalLook look)
        {
            var registry = LoadOrCreateRegistry();
            look.AddTo(registry);
            SaveRegistry(registry);
        }

        private static AssetRegistry LoadOrCreateRegistry()
        {
            LocalAssetBuildRules.RestoreAfterServerBuild(); // a crashed server build may have left the folder renamed
            EnsureFolder(ResourcesFolder);
            var registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>(RegistryPath);
            if (registry == null)
            {
                registry = ScriptableObject.CreateInstance<AssetRegistry>();
                AssetDatabase.CreateAsset(registry, RegistryPath);
            }

            return registry;
        }

        private static void SaveRegistry(AssetRegistry registry)
        {
            EditorUtility.SetDirty(registry);
            AssetDatabase.SaveAssets();
            AssetRegistry.ResetLocalOverrideCache();
        }

        /// <summary>Creates or updates everything under <see cref="LocalFolder"/>. <paramref name="character"/> null = default.</summary>
        /// <param name="withOthers">Also the HUD, the weapons and the sounds.</param>
        public static void Create(GameObject character, bool withOthers = true)
        {
            LocalAssetBuildRules.RestoreAfterServerBuild(); // a crashed server build may have left the folder renamed
            if (character == null)
            {
                character = FindByName<GameObject>(DefaultCharacterName, "t:Prefab", ".prefab");
                if (character == null)
                {
                    throw new InvalidOperationException(
                        $"Character prefab {DefaultCharacterName} not found under {string.Join(", ", LocalAssetBuildRules.PaidAssetRoots)}. " +
                        "Import POLYGON Apocalypse, or select a character prefab in the Project window first.");
                }
            }

            var characterPath = AssetDatabase.GetAssetPath(character);
            if (!IsPaidAsset(characterPath) && !characterPath.StartsWith(LocalFolder + "/", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"{characterPath} is not a local paid asset; the override is for those only.");
            }

            foreach (var folder in new[] { ResourcesFolder, Dir(ClipSetPath), Dir(ControllerPath), Dir(PlayerPrefabPath) })
            {
                EnsureFolder(folder);
            }

            var clips = AssetDatabase.LoadAssetAtPath<CharacterAnimationClipSet>(ClipSetPath);
            if (clips == null)
            {
                clips = ScriptableObject.CreateInstance<CharacterAnimationClipSet>();
                AssetDatabase.CreateAsset(clips, ClipSetPath);
            }

            if (clips.Idle == null && clips.Run.Forward == null)
            {
                var missing = FillFromBaseLocomotion(clips);
                EditorUtility.SetDirty(clips);
                Debug.Log($"{Tag} filled {ClipSetPath} from Base Locomotion (Polygon, masculine)" +
                          (missing.Count > 0 ? $"; not found: {string.Join(", ", missing)}" : string.Empty) +
                          $"; natural speeds walk {clips.Walk.NaturalSpeed:0.00}, run {clips.Run.NaturalSpeed:0.00}, " +
                          $"sprint {clips.SprintNaturalSpeed:0.00}, crouch {clips.Crouch.NaturalSpeed:0.00} m/s");
            }

            // Fields added after a clip set was first filled (step S12: the vault) are filled on their own.
            if (clips.Vault == null)
            {
                clips.Vault = FindClip(VaultClipName);
                EditorUtility.SetDirty(clips);
                Debug.Log($"{Tag} vault clip: {(clips.Vault != null ? clips.Vault.name : $"{VaultClipName} not found (the Vault state plays the jump start)")}; " +
                          "Base Locomotion has no vault or climb clip, so the running jump stands in");
            }

            AssetDatabase.SaveAssets();
            var motor = MotorSettings();
            var controller = CharacterAnimatorGenerator.CreateAt(ControllerPath, clips, motor);
            var avatar = CreateTrimmedPrefab(character, controller, out var prefab);

            var registry = LoadOrCreateRegistry();
            registry.Set(new AssetRegistry.Entry
            {
                Id = AssetRegistry.PlayerCharacterId,
                Prefab = prefab,
                Controller = controller,
                Avatar = avatar,
                Scale = 1f,
            });
            SaveRegistry(registry);
            if (withOthers)
            {
                LocalHudSetup.AddTo(registry); // the owner's HUD art, when it is on this PC
                LocalWeaponSetup.AddTo(registry); // the weapon models in the hands
                LocalSoundSetup.AddTo(registry); // the sounds made from the bought packs
            }

            Debug.Log($"{Tag} {RegistryPath}: {AssetRegistry.PlayerCharacterId} -> {character.name} " +
                      $"(trimmed copy {PlayerPrefabPath}, controller {ControllerPath}, avatar {(avatar != null ? avatar.name : "none")}; " +
                      $"walk ring at {motor.WalkSpeed} m/s, run ring at {motor.RunSpeed} m/s, sprint at {motor.SprintSpeed} m/s, " +
                      $"crouch ring at {motor.CrouchSpeed} m/s, vault {(clips.Vault != null ? clips.Vault.name : "jump start")} over " +
                      $"{PlayerMotorSimulation.VaultDuration(motor)} ticks, IK pass on for the spine pitch). All of it is git-ignored.");
        }

        /// <summary>True for paths inside the git-ignored paid-asset folders (<see cref="LocalAssetBuildRules.PaidAssetRoots"/>).</summary>
        public static bool IsPaidAsset(string assetPath) => LocalAssetBuildRules.IsPaidAsset(assetPath);

        /// <summary>
        /// The Base Locomotion clip names (Polygon, masculine, the "strafe forwards" sets Synty's own controller
        /// uses for a character that keeps facing the camera). Names only: the clips are looked up locally.
        /// </summary>
        private static List<string> FillFromBaseLocomotion(CharacterAnimationClipSet set)
        {
            var missing = new List<string>();
            AnimationClip Clip(string name)
            {
                var clip = FindClip(name);
                if (clip == null)
                {
                    missing.Add(name);
                }

                return clip;
            }

            void Ring(CharacterAnimationClipSet.Directional ring, string gait)
            {
                ring.Forward = Clip($"A_{gait}_FwdStrafeF_Masc");
                ring.ForwardRight = Clip($"A_{gait}_FwdStrafeFR_Masc");
                ring.Right = Clip($"A_{gait}_FwdStrafeR_Masc");
                ring.BackRight = Clip($"A_{gait}_FwdStrafeBR_Masc");
                ring.Back = Clip($"A_{gait}_BckStrafeB_Masc");
                ring.BackLeft = Clip($"A_{gait}_BckStrafeBL_Masc");
                ring.Left = Clip($"A_{gait}_FwdStrafeL_Masc");
                ring.ForwardLeft = Clip($"A_{gait}_FwdStrafeFL_Masc");
                ring.NaturalSpeed = NaturalSpeed($"A_{gait}_FwdStrafeF_RootMotion_Masc", gait == "Run" ? 2.5f : 1.4f);
            }

            set.Idle = Clip("A_Idle_Standing_Masc");
            Ring(set.Walk, "Walk");
            Ring(set.Run, "Run");
            set.SprintForward = Clip("A_Sprint_F_Masc");
            set.SprintNaturalSpeed = NaturalSpeed("A_Sprint_F_RootMotion_Masc", 7f);
            set.JumpStart = Clip("A_Jump_Running_Masc");
            set.Fall = Clip("A_InAir_FallShort_Masc");
            set.Land = Clip("A_Land_IdleSoft_Masc");
            set.CrouchIdle = Clip("A_Idle_Crouching_Masc");
            Ring(set.Crouch, "Crouch");
            return missing;
        }

        /// <summary>Horizontal root-motion speed of a RootMotion variant (m/s), or <paramref name="fallback"/>.</summary>
        private static float NaturalSpeed(string rootMotionClip, float fallback)
        {
            var clip = FindClip(rootMotionClip);
            if (clip == null)
            {
                return fallback;
            }

            var v = clip.averageSpeed;
            var speed = new Vector2(v.x, v.z).magnitude;
            return speed > 0.1f ? speed : fallback;
        }

        private static AnimationClip FindClip(string clipName)
        {
            foreach (var guid in AssetDatabase.FindAssets(clipName, ExistingPaidFolders()))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                foreach (var o in AssetDatabase.LoadAllAssetsAtPath(path))
                {
                    if (o is AnimationClip clip && clip.name == clipName)
                    {
                        return clip;
                    }
                }
            }

            return null;
        }

        /// <param name="pack">Only in this pack (<see cref="PackOf"/>); empty = the first one found in any.</param>
        internal static T FindByName<T>(string name, string typeFilter, string extension, string pack = null) where T : Object
        {
            var path = PathsByName(name, typeFilter, extension).Find(p => string.IsNullOrEmpty(pack) || PackOf(p) == pack);
            return path != null ? AssetDatabase.LoadAssetAtPath<T>(path) : null;
        }

        /// <summary>Every paid asset with exactly this file name: packs share names.</summary>
        internal static List<string> PathsByName(string name, string typeFilter, string extension)
        {
            var paths = new List<string>();
            foreach (var guid in AssetDatabase.FindAssets($"{name} {typeFilter}", ExistingPaidFolders()))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (Path.GetFileName(path) == name + extension && !paths.Contains(path))
                {
                    paths.Add(path);
                }
            }

            return paths;
        }

        /// <summary>The pack a paid asset belongs to: the folder directly under the paid root. Null for any other asset.</summary>
        public static string PackOf(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath))
            {
                return null;
            }

            foreach (var root in LocalAssetBuildRules.PaidAssetRoots)
            {
                if (!assetPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // "Assets/Synty/" holds packs, "Assets/Polygon" is the beginning of a pack's own folder name.
                var start = root.LastIndexOf('/') + 1;
                var end = assetPath.IndexOf('/', start);
                return end < 0 ? null : assetPath.Substring(start, end - start);
            }

            return null;
        }

        /// <summary>The paid folders on this PC; none on a clean clone. Only searched, never referenced from committed files.</summary>
        internal static List<string> PaidFolders()
        {
            var projectRoot = Path.GetDirectoryName(Application.dataPath) ?? ".";
            return LocalAssetBuildRules.ExistingRootFolders(projectRoot, includeLocal: false).FindAll(AssetDatabase.IsValidFolder);
        }

        private static string[] ExistingPaidFolders()
        {
            var folders = PaidFolders();
            if (folders.Count == 0)
            {
                throw new InvalidOperationException(
                    $"None of {string.Join(", ", LocalAssetBuildRules.PaidAssetRoots)} exists on this machine.");
            }

            return folders.ToArray();
        }

        /// <summary>
        /// Saves an unpacked, trimmed copy of <paramref name="source"/> at <see cref="PlayerPrefabPath"/>: inactive
        /// branches that hold no bone of a visible skinned mesh are removed (Synty character prefabs carry every
        /// character of the pack, switched off), colliders and rigid bodies too; the root gets an Animator with
        /// <paramref name="controller"/>. Returns the avatar (from the source's Animator).
        /// </summary>
        private static Avatar CreateTrimmedPrefab(GameObject source, RuntimeAnimatorController controller, out GameObject prefab)
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(source);
            try
            {
                PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                instance.name = source.name;
                instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);

                var removed = RemoveUnseen(instance.transform);
                foreach (var c in instance.GetComponentsInChildren<Collider>(true))
                {
                    Object.DestroyImmediate(c);
                }

                foreach (var r in instance.GetComponentsInChildren<Rigidbody>(true))
                {
                    Object.DestroyImmediate(r);
                }

                var animator = instance.GetComponent<Animator>();
                if (animator == null)
                {
                    animator = instance.GetComponentInChildren<Animator>(true);
                }

                if (animator == null)
                {
                    animator = instance.AddComponent<Animator>();
                }

                var avatar = animator.avatar;
                animator.runtimeAnimatorController = controller;
                animator.applyRootMotion = false;
                animator.cullingMode = AnimatorCullingMode.CullUpdateTransforms;

                prefab = PrefabUtility.SaveAsPrefabAsset(instance, PlayerPrefabPath, out var saved);
                if (!saved || prefab == null)
                {
                    throw new InvalidOperationException($"Could not save {PlayerPrefabPath}.");
                }

                Debug.Log($"{Tag} {PlayerPrefabPath}: removed {removed} inactive object(s); " +
                          $"{prefab.GetComponentsInChildren<Renderer>(true).Length} renderer(s) kept");
                return avatar;
            }
            finally
            {
                Object.DestroyImmediate(instance);
            }
        }

        /// <summary>
        /// A copy of a character of the packs at <paramref name="path"/> without the others of its pack, which it carries switched
        /// off: they would all be downloaded.
        /// </summary>
        public static GameObject SaveWithoutUnseen(GameObject source, string path)
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(source);
            try
            {
                PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                var removed = RemoveUnseen(instance.transform);
                EnsureFolder(Dir(path));
                var prefab = PrefabUtility.SaveAsPrefabAsset(instance, path, out var saved);
                Debug.Log($"{Tag} {path}: removed {removed} inactive object(s)");
                return saved && prefab != null ? prefab : throw new InvalidOperationException($"Could not save {path}.");
            }
            finally
            {
                Object.DestroyImmediate(instance);
            }
        }

        /// <summary>Removes what is switched off below <paramref name="root"/>, except bones of a visible body. Returns how many objects.</summary>
        public static int RemoveUnseen(Transform root)
        {
            var keep = new HashSet<Transform>();
            foreach (var skinned in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (!skinned.gameObject.activeInHierarchy)
                {
                    continue;
                }

                if (skinned.rootBone != null)
                {
                    keep.Add(skinned.rootBone);
                }

                foreach (var bone in skinned.bones)
                {
                    if (bone != null)
                    {
                        keep.Add(bone);
                    }
                }
            }

            var removed = 0;
            RemoveInactive(root, keep, ref removed);
            return removed;
        }

        private static void RemoveInactive(Transform t, HashSet<Transform> keep, ref int removed)
        {
            for (var i = t.childCount - 1; i >= 0; i--)
            {
                var child = t.GetChild(i);
                if (!child.gameObject.activeSelf && !ContainsAny(child, keep))
                {
                    Object.DestroyImmediate(child.gameObject);
                    removed++;
                    continue;
                }

                RemoveInactive(child, keep, ref removed);
            }
        }

        private static bool ContainsAny(Transform t, HashSet<Transform> set)
        {
            if (set.Contains(t))
            {
                return true;
            }

            for (var i = 0; i < t.childCount; i++)
            {
                if (ContainsAny(t.GetChild(i), set))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Points the override's character entry and the trimmed prefab at a regenerated controller.</summary>
        private static void Relink(RuntimeAnimatorController controller)
        {
            var registry = AssetDatabase.LoadAssetAtPath<AssetRegistry>(RegistryPath);
            if (registry != null && registry.TryGet(AssetRegistry.PlayerCharacterId, out var entry))
            {
                entry.Controller = controller;
                EditorUtility.SetDirty(registry);
            }

            var root = PrefabUtility.LoadPrefabContents(PlayerPrefabPath);
            try
            {
                var animator = root.GetComponentInChildren<Animator>(true);
                if (animator != null)
                {
                    animator.runtimeAnimatorController = controller;
                    PrefabUtility.SaveAsPrefabAsset(root, PlayerPrefabPath);
                }
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }

            AssetDatabase.SaveAssets();
            AssetRegistry.ResetLocalOverrideCache();
        }

        private static PlayerMotorSettings MotorSettings()
        {
            var movement = AssetDatabase.LoadAssetAtPath<CharacterMovementDefinition>(NetSceneSetup.MovementDefinitionPath);
            return movement != null ? movement.Bake() : PlayerMotorSettings.Default;
        }

        private static string CommandLineValue(string flag)
        {
            var args = Environment.GetCommandLineArgs();
            for (var i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                {
                    return args[i + 1];
                }
            }

            return null;
        }

        private static string Dir(string assetPath) => Path.GetDirectoryName(assetPath)?.Replace('\\', '/');

        internal static void EnsureFolder(string assetFolder)
        {
            if (string.IsNullOrEmpty(assetFolder) || AssetDatabase.IsValidFolder(assetFolder))
            {
                return;
            }

            var parent = Dir(assetFolder);
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(assetFolder));
        }
    }
}
