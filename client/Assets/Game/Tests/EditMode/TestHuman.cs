using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>A humanoid skeleton in a T-pose, 1.75 m, for tests that must run without bought art.</summary>
    internal static class TestHuman
    {
        public static Animator Build(GameObject root, List<Object> made, bool toes = false)
        {
            var human = new List<HumanBone>();
            var skeleton = new List<SkeletonBone> { new SkeletonBone { name = root.name, rotation = Quaternion.identity, scale = Vector3.one } };

            Transform Bone(Transform parent, HumanBodyBones bone, float x, float y, float z = 0f)
            {
                var t = new GameObject(bone.ToString()).transform;
                t.SetParent(parent, false);
                t.position = new Vector3(x, y, z);
                var name = HumanTrait.BoneName[(int)bone];
                human.Add(new HumanBone { boneName = t.name, humanName = name, limit = new HumanLimit { useDefaultValues = true } });
                skeleton.Add(new SkeletonBone { name = t.name, position = t.localPosition, rotation = Quaternion.identity, scale = Vector3.one });
                return t;
            }

            var hips = Bone(root.transform, HumanBodyBones.Hips, 0f, 1f);
            var chest = Bone(Bone(Bone(hips, HumanBodyBones.Spine, 0f, 1.1f), HumanBodyBones.Chest, 0f, 1.25f), HumanBodyBones.UpperChest, 0f, 1.4f);
            Bone(Bone(chest, HumanBodyBones.Neck, 0f, 1.55f), HumanBodyBones.Head, 0f, 1.65f);
            foreach (var left in new[] { true, false })
            {
                var side = left ? -1f : 1f;
                var arm = Bone(chest, left ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm, side * 0.2f, 1.45f);
                var fore = Bone(arm, left ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm, side * 0.48f, 1.45f);
                Bone(fore, left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand, side * 0.74f, 1.45f);
                var leg = Bone(hips, left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg, side * 0.1f, 0.95f);
                var shin = Bone(leg, left ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg, side * 0.1f, 0.5f, 0.01f);
                var foot = Bone(shin, left ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot, side * 0.1f, 0.08f);
                if (toes)
                {
                    Bone(foot, left ? HumanBodyBones.LeftToes : HumanBodyBones.RightToes, side * 0.1f, 0.02f, 0.12f);
                }
            }

            var avatar = AvatarBuilder.BuildHumanAvatar(root, new HumanDescription
            {
                human = human.ToArray(), skeleton = skeleton.ToArray(), upperArmTwist = 0.5f, lowerArmTwist = 0.5f,
                upperLegTwist = 0.5f, lowerLegTwist = 0.5f, armStretch = 0.05f, legStretch = 0.05f,
            });
            made.Add(avatar);
            Assert.That(avatar.isValid && avatar.isHuman, "the test's own body");
            var animator = root.AddComponent<Animator>();
            animator.avatar = avatar;
            return animator;
        }
    }
}
