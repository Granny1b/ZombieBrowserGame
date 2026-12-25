#if UNITY_EDITOR
using System.Collections;
using System.Linq;
using Game.Core;
using Game.Net;
using Game.Player;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Game.Tests.PlayMode
{
    /// <summary>The camera on a real camera object: what a shot does belongs to the weapon (ADR 046), and only to the picture.</summary>
    public sealed class CameraRigPlayTests
    {
        [UnityTest]
        public IEnumerator AShot_WidensThePictureByTheWeaponsOwnNumber_AndLeavesTheAimAlone()
        {
            if (GameInfo.IsDedicatedServer)
            {
                Assert.Ignore("The active build target is the dedicated server, which has no camera.");
            }

            var feels = AssetDatabase.LoadAssetAtPath<WeaponVisualDefinition>("Assets/Game/Content/Weapons/WeaponVisuals.asset").Feels;
            var eye = new GameObject("Camera", typeof(Camera), typeof(ThirdPersonCameraRig)) { tag = "MainCamera" };
            var player = new GameObject("Player", typeof(PlayerInputSampler));
            try
            {
                var camera = eye.GetComponent<Camera>();
                var rig = ThirdPersonCameraRig.Follow(player.transform, player.GetComponent<PlayerInputSampler>(), 1.6f, PlayerMotorSettings.Default.StandPitch);
                Assert.AreSame(eye.GetComponent<ThirdPersonCameraRig>(), rig);
                var wide = new float[2];
                for (var i = 0; i < 2; i++)
                {
                    var feel = feels.Single(f => f.ModelId == (i == 0 ? "weapon.ar_carbine" : "weapon.pistol_heavy"));
                    feel.ShotFov = i == 0 ? 0.7f : 1.4f; // not the owner's number of today
                    rig.Weapon = new WeaponCameraInput { HasFeel = true, Feel = feel };
                    yield return new WaitForSecondsRealtime(0.6f); // the shake runs on real time
                    Assert.AreEqual(rig.Settings.FieldOfView, camera.fieldOfView, 0.01f, "at rest");
                    yield return ShortFrame();
                    var aim = rig.Pose.Position;
                    rig.Shot(1f);
                    yield return null;
                    wide[i] = camera.fieldOfView - rig.Settings.FieldOfView;
                    Assert.That(wide[i], Is.InRange(feel.ShotFov * 0.4f, feel.ShotFov), feel.ModelId);
                    Assert.Less(Vector3.Distance(aim, rig.Pose.Position), 1e-4f, "the shot goes where it went");
                    Assert.Greater(Vector3.Distance(eye.transform.position, rig.Pose.Position), 0.005f, "only the picture is pushed back");
                }

                Assert.Greater(wide[1], wide[0] * 1.5f, "the revolver slams");
                yield return new WaitForSecondsRealtime(0.6f); // the shake runs on real time
                yield return ShortFrame();
                rig.Kick(1f);
                yield return null;
                Assert.Greater(camera.fieldOfView - rig.Settings.FieldOfView, rig.Settings.Feel.ShotFov * 0.4f, "a kill is the same with every weapon");
            }
            finally
            {
                Object.Destroy(eye);
                Object.Destroy(player);
            }

            // The shake steps with the time of the frame it was asked in: after a long one little of it would be left to see.
            IEnumerator ShortFrame()
            {
                for (var i = 0; i < 100 && Time.unscaledDeltaTime > 0.035f; i++)
                {
                    yield return null;
                }
            }
        }
    }
}
#endif
