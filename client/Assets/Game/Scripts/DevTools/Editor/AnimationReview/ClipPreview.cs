using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Game.Player;
using Game.Weapons;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using Object = UnityEngine.Object;

namespace Game.DevTools.AnimationReview
{
    /// <summary>
    /// Plays recorded clips on the player's model with one of our weapons in the right hand and draws each as a contact sheet
    /// (rows: front, right side, behind the shoulder as in the game, close from the front right; columns: even steps), to judge
    /// a bought clip before the weapon system is built on it. Beside the pictures a CSV per clip with both palms in the body's
    /// space. Batch mode: <c>-executeMethod Game.DevTools.AnimationReview.ClipPreview.RunFromCommandLine -clips folder
    /// -clipFilter text,text -clipWeapon weapon.melee_fireaxe -clipOut AnimationReview/clips</c>. The clips are local
    /// (git-ignored): nothing here names one.
    /// </summary>
    public static class ClipPreview
    {
        private const int Columns = 8;
        private static readonly int[] Rows = { 0, 3, 4, 5 };

        public static void RunFromCommandLine()
        {
            string folder = "Assets/ThirdParty/WeaponClips", filter = string.Empty, weapon = "weapon.melee_fireaxe", output = "AnimationReview/clips";
            var args = Environment.GetCommandLineArgs();
            for (var i = 0; i + 1 < args.Length; i++)
            {
                switch (args[i])
                {
                    case "-clips": folder = args[i + 1]; break;
                    case "-clipFilter": filter = args[i + 1]; break;
                    case "-clipWeapon": weapon = args[i + 1]; break;
                    case "-clipOut": output = args[i + 1]; break;
                }
            }

            EditorApplication.Exit(Run(folder, filter.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries), weapon, output) > 0 ? 0 : 1);
        }

        public static int Run(string folder, string[] filter, string weapon, string output)
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
            Directory.CreateDirectory(output);
            foreach (var guid in AssetDatabase.FindAssets("t:Model", new[] { folder }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (AssetDatabase.LoadAssetAtPath<AnimationClip>(path) == null || !AssetDatabase.LoadAssetAtPath<AnimationClip>(path).humanMotion)
                {
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate); // came in before the model with its avatar
                }
            }

            using var stage = new AnimationReviewStage();
            var prefab = Game.Core.AssetRegistry.Resolve(weapon, stage.Registry).Prefab;
            if (!stage.Visuals.TryFind(weapon, prefab.name, out _grip))
            {
                Debug.LogError($"[Clip Preview] no grip for {weapon}");
                return 0;
            }

            var count = 0;
            Debug.Log($"[Clip Preview] {AssetDatabase.FindAssets("t:AnimationClip", new[] { folder }).Length} clip files under {folder}");
            foreach (var guid in AssetDatabase.FindAssets("t:AnimationClip", new[] { folder }))
            {
                foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GUIDToAssetPath(guid)))
                {
                    if (!(asset is AnimationClip clip) || clip.name.StartsWith("__", StringComparison.Ordinal) || !clip.humanMotion ||
                        filter.Length > 0 && Array.FindIndex(filter, f => Path.GetFileNameWithoutExtension(AssetDatabase.GetAssetPath(clip)).Contains(f)) < 0)
                    {
                        continue;
                    }

                    Draw(stage, clip, prefab, $"{output}/{Path.GetFileNameWithoutExtension(AssetDatabase.GetAssetPath(clip)).Replace('@', '_')}");
                    count++;
                }
            }

            Debug.Log($"[Clip Preview] {count} clips in {Path.GetFullPath(output)}");
            return count;
        }

        private static void Draw(AnimationReviewStage stage, AnimationClip clip, GameObject prefab, string file)
        {
            stage.Spawn();
            stage.Visual.EnsureBuilt();
            var animator = stage.Visual.Animator;
            var right = new ArmIk(animator, false);
            var left = new ArmIk(animator, true);
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate; // the numbers are read before anything is drawn
            foreach (var skin in animator.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                skin.forceMatrixRecalculationPerRender = true; // outside play mode the skin is not refreshed between two pictures
                skin.updateWhenOffscreen = true;
            }

            var held = Object.Instantiate(prefab, stage.Root);
            var graph = PlayableGraph.Create("Clip Preview");
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            var playable = AnimationClipPlayable.Create(graph, clip);
            AnimationPlayableOutput.Create(graph, "Clip", animator).SetSourcePlayable(playable);
            var sheet = new Texture2D(AnimationReviewStage.Cell * Columns, AnimationReviewStage.Cell * Rows.Length, TextureFormat.RGB24, false);
            var text = new StringBuilder("time,rx,ry,rz,lx,ly,lz,between,hipsx,hipsy,hipsz,hipsyaw,chestyaw,lfx,lfy,lfz,rfx,rfy,rfz\n");
            try
            {
                var samples = Mathf.Max(2, Mathf.RoundToInt(clip.length * 30f) + 1);
                for (var i = 0; i < samples; i++)
                {
                    Pose(i / (samples - 1f) * clip.length);
                    var r = stage.Root.InverseTransformPoint(right.PalmPosition);
                    var l = stage.Root.InverseTransformPoint(left.PalmPosition);
                    var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
                    var h = stage.Root.InverseTransformPoint(hips.position);
                    var across = right.Shoulder.position - left.Shoulder.position;
                    var legs = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg).position - animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg).position;
                    text.AppendFormat(CultureInfo.InvariantCulture, "{0:F3},{1:F3},{2:F3},{3:F3},{4:F3},{5:F3},{6:F3},{7:F3},{8:F3},{9:F3},{10:F3},{11:F1},{12:F1},{13:F3},{14:F3},{15:F3},{16:F3},{17:F3},{18:F3}\n",
                        i / (samples - 1f) * clip.length, r.x, r.y, r.z, l.x, l.y, l.z, Vector3.Distance(r, l), h.x, h.y, h.z,
                        -Mathf.Atan2(legs.z, legs.x) * Mathf.Rad2Deg, -Mathf.Atan2(across.z, across.x) * Mathf.Rad2Deg,
                        Foot(HumanBodyBones.LeftToes).x, Foot(HumanBodyBones.LeftToes).y, Foot(HumanBodyBones.LeftToes).z,
                        Foot(HumanBodyBones.RightToes).x, Foot(HumanBodyBones.RightToes).y, Foot(HumanBodyBones.RightToes).z);
                }

                for (var c = 0; c < Columns; c++)
                {
                    Pose(c / (Columns - 1f) * clip.length);
                    stage.Frame(new ReviewMoment(), 0f);
                    stage.Read(sheet, Rows, c);
                }
            }
            finally
            {
                graph.Destroy();
            }

            File.WriteAllText(file + ".csv", text.ToString());
            File.WriteAllBytes(file + ".jpg", sheet.EncodeToJPG(88));
            Object.DestroyImmediate(sheet);
            Debug.Log($"[Clip Preview] {Path.GetFileName(file)} {clip.length:F2} s");

            Vector3 Foot(HumanBodyBones bone) => stage.Root.InverseTransformPoint(animator.GetBoneTransform(bone).position);

            void Pose(float time)
            {
                playable.SetTime(time);
                graph.Evaluate();
                var rotation = right.PalmRotation * Quaternion.Inverse(Quaternion.Euler(_grip.GripEuler));
                held.transform.SetPositionAndRotation(right.PalmPosition - rotation * _grip.GripPosition, rotation);
            }
        }

        private static WeaponVisualDefinition.Entry _grip;
    }
}
