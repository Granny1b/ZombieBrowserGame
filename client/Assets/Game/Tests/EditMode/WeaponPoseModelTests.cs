using System;
using Game.DevTools.Editor;
using Game.Net;
using Game.Net.Combat;
using Game.Player;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Tests.EditMode
{
    /// <summary>The procedural weapon animation (ADR 005 round 4): the pose model, the arm reach and the committed numbers.</summary>
    public sealed class WeaponPoseModelTests
    {
        private const float Frame = 1f / 60f;
        private const string Visuals = "Assets/Game/Content/Weapons/WeaponVisuals.asset";
        private const string Catalog = "Assets/Game/Content/Weapons/WeaponCatalog.asset";

        private static WeaponVisualDefinition LoadVisuals() => AssetDatabase.LoadAssetAtPath<WeaponVisualDefinition>(Visuals);

        private static WeaponCatalog LoadCatalog() => AssetDatabase.LoadAssetAtPath<WeaponCatalog>(Catalog);

        private static WeaponPoseModel Model(string weaponId, out WeaponDefinition weapon, out WeaponVisualDefinition.HoldProfile hold)
        {
            // The numbers the game came with: what the owner sets in the Weapon Creator must not turn these red.
            var visuals = ScriptableObject.CreateInstance<WeaponVisualDefinition>();
            WeaponVisualsGenerator.Fill(visuals);
            var catalog = LoadCatalog();
            weapon = catalog.Weapons[catalog.IndexOf(weaponId)];
            Assert.IsTrue(visuals.TryFind(weaponId, string.Empty, out var entry), weaponId);
            hold = visuals.FindHold(entry.Hold);
            Object.DestroyImmediate(visuals);
            var model = new WeaponPoseModel();
            model.SetWeapon(hold, entry, WeaponAnimTimings.Of(weapon), false);
            return model;
        }

        private static WeaponAnimInput Simulated(WeaponPhase phase, byte stage, float left, bool empty = false) =>
            new WeaponAnimInput { Phase = phase, Stage = stage, StageSecondsLeft = left, MagazineEmpty = empty };

        private static WeaponAnimInput Remote(WeaponPhase phase = WeaponPhase.Ready) =>
            new WeaponAnimInput { Phase = phase, StageSecondsLeft = -1f };

        private static WeaponPose Run(WeaponPoseModel model, WeaponAnimInput input, float seconds)
        {
            for (var t = 0f; t < seconds; t += Frame)
            {
                model.Update(input, Frame);
            }

            return model.Pose;
        }

        /// <summary>One simulated stage, its clock running down; <paramref name="each"/> sees every frame's t and pose.</summary>
        private static void RunStage(WeaponPoseModel model, WeaponPhase phase, byte stage, float seconds, bool empty,
            Action<float, WeaponPose> each)
        {
            for (var t = 0f; t < seconds; t += Frame)
            {
                each?.Invoke(t / seconds, model.Update(Simulated(phase, stage, seconds - t, empty), Frame));
            }
        }

        // ------------------------------------------------------------------ the committed numbers

        [Test]
        public void TheCommittedVisuals_AreValid_AndCoverEveryWeaponWithAPlaceholder()
        {
            var visuals = LoadVisuals();
            Assert.IsNotNull(visuals, "run Tools > Setup > Create Weapon Visuals");
            Assert.IsEmpty(visuals.Validate());
            foreach (var weapon in LoadCatalog().Weapons)
            {
                Assert.IsTrue(visuals.TryFind(weapon.ModelId, string.Empty, out var entry), weapon.ModelId);
                Assert.IsTrue(string.IsNullOrEmpty(entry.PrefabName), $"{weapon.ModelId} has no placeholder entry");
                Assert.AreEqual(weapon.IsMelee, entry.Hold == WeaponHold.TwoHandedMelee, weapon.ModelId);
                var model = PlaceholderWeapon.Create(entry.Hold, null);
                try
                {
                    foreach (var part in new[] { entry.SlideChild, entry.BoltChild, entry.MagazineChild })
                    {
                        Assert.IsTrue(string.IsNullOrEmpty(part) || model.transform.Find(part) != null,
                            $"{weapon.ModelId}: the placeholder has no part '{part}'");
                    }
                }
                finally
                {
                    Object.DestroyImmediate(model);
                }
            }
        }

        [Test]
        public void TheGenerator_StillMakesTheCommittedAsset()
        {
            var made = ScriptableObject.CreateInstance<WeaponVisualDefinition>();
            var committed = Object.Instantiate(LoadVisuals());
            try
            {
                made.Feels = committed.Feels; // set in the Weapon Creator, and kept
                WeaponVisualsGenerator.Fill(made);
                made.name = committed.name = "WeaponVisuals";
                // The other entries are the owner's, made in the Weapon Creator.
                committed.Entries = Array.FindAll(committed.Entries, e => WeaponVisualsGenerator.IsStarter(e.ModelId));
                Assert.AreEqual(EditorJsonUtility.ToJson(made), EditorJsonUtility.ToJson(committed),
                    "tuned in the inspector? put the numbers in WeaponVisualsGenerator too");
            }
            finally
            {
                Object.DestroyImmediate(made);
                Object.DestroyImmediate(committed);
            }
        }

        // ------------------------------------------------------------------ the arm

        [Test]
        public void Elbow_KeepsTheArmLengths_AndBendsTowardsThePole()
        {
            ArmIk.Elbow(Vector3.zero, new Vector3(0f, 0f, 0.4f), Vector3.down, 0.34f, 0.27f, out var elbow, out var wrist);
            Assert.AreEqual(0.34f, elbow.magnitude, 1e-4f);
            Assert.AreEqual(0.27f, Vector3.Distance(elbow, wrist), 1e-4f);
            Assert.AreEqual(0f, Vector3.Distance(wrist, new Vector3(0f, 0f, 0.4f)), 1e-4f);
            Assert.Less(elbow.y, -0.1f);
        }

        [TestCase(0f, 0f, 2f)] // out of reach
        [TestCase(0f, 0f, 0f)] // at the shoulder
        [TestCase(0f, -0.4f, 0f)] // along the pole
        public void Elbow_IsFiniteAndInReach_ForAnyTarget(float x, float y, float z)
        {
            ArmIk.Elbow(Vector3.zero, new Vector3(x, y, z), Vector3.down, 0.34f, 0.27f, out var elbow, out var wrist);
            Assert.IsTrue(Finite(elbow) && Finite(wrist));
            Assert.AreEqual(0.34f, elbow.magnitude, 1e-3f);
            Assert.AreEqual(0.27f, Vector3.Distance(elbow, wrist), 1e-3f);
        }

        // ------------------------------------------------------------------ reloads

        [TestCase("weapon.ar_carbine", false)]
        [TestCase("weapon.ar_carbine", true)]
        [TestCase("weapon.ar_battle", true)]
        [TestCase("weapon.pistol_light", false)]
        public void AMagazineReload_TakesItOut_HidesItAtThePouch_AndEndsHolding(string id, bool empty)
        {
            var model = Model(id, out var weapon, out _);
            Run(model, Simulated(WeaponPhase.Ready, 0, 0f), 0.5f);
            bool carried = false, hidden = false, seatedAtEnd = false;
            var seconds = (empty ? weapon.ReloadEmptyMs : weapon.ReloadTacticalMs) / 1000f;
            RunStage(model, WeaponPhase.Reloading, WeaponState.StageReloadWhole, seconds, empty, (t, pose) =>
            {
                carried |= pose.MagazineInHand && !pose.MagazineHidden;
                hidden |= pose.MagazineHidden;
                seatedAtEnd = !pose.MagazineInHand && !pose.MagazineHidden && pose.Left.To == HandAnchor.Hold;
            });
            Assert.IsTrue(carried && hidden && seatedAtEnd);
            var after = Run(model, Simulated(WeaponPhase.Ready, 0, 0f), 0.5f);
            Assert.AreEqual(WeaponPhase.Ready, model.ShownPhase);
            Assert.AreEqual(HandAnchor.Hold, after.Left.To);
            Assert.AreEqual(0f, after.Slide);
        }

        [Test]
        public void AnInterruptedReload_PutsTheMagazineBack()
        {
            var model = Model("weapon.ar_carbine", out var weapon, out _);
            var seconds = weapon.ReloadTacticalMs / 1000f;
            RunStage(model, WeaponPhase.Reloading, WeaponState.StageReloadWhole, seconds * 0.45f, false, null);
            var pose = model.Update(Simulated(WeaponPhase.Switching, WeaponState.StageHolster, 0.2f), Frame);
            Assert.IsFalse(pose.MagazineHidden || pose.MagazineInHand);
        }

        [Test]
        public void ShellsOfARemotePlayer_RepeatUntilTheFlagDrops_ThenItIsReady()
        {
            var model = Model("weapon.shotgun_pump", out var weapon, out _);
            Run(model, Remote(), 0.3f);
            var loads = 0;
            var wasIn = false;
            var seconds = (weapon.ReloadStartMs + 3 * weapon.ReloadPerRoundMs) / 1000f;
            for (var t = 0f; t < seconds; t += Frame)
            {
                var pose = model.Update(Remote(WeaponPhase.Reloading), Frame);
                var isIn = pose.Left.To == HandAnchor.Magazine && pose.Left.Blend >= 1f ||
                           pose.Left.From == HandAnchor.Magazine;
                loads += isIn && !wasIn ? 1 : 0;
                wasIn = isIn;
            }

            Assert.AreEqual(3, loads);
            // The flag covers the server's closing stage too: when it drops the player can fire.
            Run(model, Remote(WeaponPhase.Reloading), weapon.ReloadEndMs / 1000f);
            var after = model.Update(Remote(), Frame);
            Assert.AreEqual(WeaponPhase.Ready, model.ShownPhase);
            Assert.Less(after.Settled, 0.1f, "eased, not jumped");
        }

        [Test]
        public void AShotOfARemotePlayer_EndsTheDraw()
        {
            var model = Model("weapon.ar_carbine", out var weapon, out var hold);
            Assert.IsTrue(LoadVisuals().TryFind(weapon.ModelId, string.Empty, out var entry));
            model.SetWeapon(hold, entry, WeaponAnimTimings.Of(weapon), true);
            model.Update(Remote(), Frame);
            Assert.AreEqual(WeaponPhase.Switching, model.ShownPhase);
            model.Shot();
            model.Update(Remote(), Frame);
            Assert.AreEqual(WeaponPhase.Ready, model.ShownPhase);
        }

        [Test]
        public void AFrozenWeaponStep_HoldsTheMotion_InsteadOfSawing()
        {
            // While the player vaults the phase ticks stand still.
            var model = Model("weapon.shotgun_pump", out var weapon, out _);
            Run(model, Simulated(WeaponPhase.Ready, 0, 0f), 0.5f);
            RunStage(model, WeaponPhase.Reloading, WeaponState.StageShellStart, weapon.ReloadStartMs / 1000f, false, null);
            RunStage(model, WeaponPhase.Reloading, WeaponState.StageShellRound, 0.1f, false, null);
            var frozen = Simulated(WeaponPhase.Reloading, WeaponState.StageShellRound, weapon.ReloadPerRoundMs / 1000f - 0.1f);
            var last = -1f;
            for (var i = 0; i < 60; i++)
            {
                var pose = model.Update(frozen, Frame);
                Assert.AreEqual(HandAnchor.Magazine, pose.Left.To);
                Assert.GreaterOrEqual(pose.Left.Blend, last - 1e-4f, $"frame {i}");
                last = pose.Left.Blend;
            }
        }

        [TestCase(WeaponState.StageShellStart, 0.2f)]
        [TestCase(WeaponState.StageShellRound, 0.5f)]
        public void AShellReload_StoppedByTheTrigger_IsEased(byte stage, float at)
        {
            var model = Model("weapon.shotgun_pump", out var weapon, out _);
            var last = Run(model, Simulated(WeaponPhase.Ready, 0, 0f), 1f);
            if (stage == WeaponState.StageShellRound)
            {
                RunStage(model, WeaponPhase.Reloading, WeaponState.StageShellStart, weapon.ReloadStartMs / 1000f, false, null);
            }

            var seconds = (stage == WeaponState.StageShellStart ? weapon.ReloadStartMs : weapon.ReloadPerRoundMs) / 1000f;
            for (var t = 0f; t < seconds * at; t += Frame)
            {
                last = model.Update(Simulated(WeaponPhase.Reloading, stage, seconds - t), Frame);
            }

            var pose = model.Update(Simulated(WeaponPhase.Reloading, WeaponState.StageShellEnd, weapon.ReloadEndMs / 1000f), Frame);
            Assert.AreEqual(0f, pose.Settled, 0.05f, "the view eases the left hand by this");
            Assert.Less(Vector3.Distance(last.Position, pose.Position), 0.03f);
            Assert.Less(Quaternion.Angle(last.Rotation, pose.Rotation), 5f);
        }

        [TestCase("weapon.sniper_bolt", WeaponPhase.Switching)]
        [TestCase("weapon.sniper_bolt", WeaponPhase.Reloading)]
        [TestCase("weapon.shotgun_pump", WeaponPhase.Switching)]
        public void LeavingWhileTheBoltIsOpen_ClosesItSmoothly(string id, WeaponPhase next)
        {
            var model = Model(id, out var weapon, out _);
            var ready = Simulated(WeaponPhase.Ready, 0, 0f);
            Run(model, ready, 1f);
            model.Shot();
            var last = model.Pose;
            for (var i = 0; i < 90 && last.Action < 0.95f; i++)
            {
                last = model.Update(ready, Frame);
            }

            Assert.Greater(last.Action, 0.9f);
            var stage = next == WeaponPhase.Switching ? WeaponState.StageHolster : WeaponState.StageReloadWhole;
            var seconds = (next == WeaponPhase.Switching ? weapon.HolsterMs : weapon.ReloadTacticalMs) / 1000f;
            RunStage(model, next, stage, seconds, false, (t, pose) =>
            {
                Assert.Less(Mathf.Abs(pose.Action - last.Action), 0.3f, $"action, t {t}");
                Assert.Less(Mathf.Abs(OnAction(pose) - OnAction(last)), 0.3f, $"right hand, t {t}");
                Assert.Less(Mathf.Abs(pose.PitchWeight - last.PitchWeight), 0.3f, $"pitch, t {t}");
                last = pose;
            });
        }

        [TestCase("weapon.ar_carbine")]
        [TestCase("weapon.shotgun_pump")]
        [TestCase("weapon.melee_fireaxe")]
        public void PuttingAway_StartsWhereTheWeaponIs_AndEndsOnTheBody_WithoutAJump(string id)
        {
            foreach (var aiming in new[] { false, true })
            {
                var model = Model(id, out var weapon, out _);
                var ready = Simulated(WeaponPhase.Ready, 0, 0f);
                ready.Aiming = aiming;
                var last = Run(model, ready, 1f);
                RunStage(model, WeaponPhase.Switching, WeaponState.StageHolster, weapon.HolsterMs / 1000f, false, (t, pose) =>
                {
                    Assert.Less(Vector3.Distance(pose.Position, last.Position), 0.1f, $"aiming {aiming}, t {t}");
                    Assert.GreaterOrEqual(pose.Stow, last.Stow - 1e-4f, $"aiming {aiming}, t {t}");
                    last = pose;
                });
                Assert.AreEqual(1f, last.Stow, 0.02f, $"aiming {aiming}");
                Assert.AreEqual(0f, last.LeftArm, 0.3f, "the left hand has let go");
            }
        }

        [Test]
        public void TheFirstMotion_OfAWeaponAlreadyInTheHands_IsEased()
        {
            // A player who joins, or is seen for the first time, has no draw before it.
            var model = Model("weapon.ar_carbine", out var weapon, out _);
            model.Update(Simulated(WeaponPhase.Ready, 0, 0f), Frame);
            var reload = model.Update(Simulated(WeaponPhase.Reloading, WeaponState.StageReloadWhole, weapon.ReloadTacticalMs / 1000f), Frame);
            Assert.Less(reload.Settled, 0.2f);
        }

        private static float OnAction(in WeaponPose pose) => pose.Right.To == HandAnchor.Action ? pose.Right.Blend : 0f;

        private sealed class Wall : ILevelRaycaster
        {
            public float Z;

            public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out float distance)
            {
                distance = direction.z > 1e-5f ? (Z - origin.z) / direction.z : float.MaxValue;
                return distance >= 0f && distance <= maxDistance;
            }
        }

        [Test]
        public void TheMuzzleOfAShot_IsNeverBehindAWallOrPastTheTarget()
        {
            var eye = new Vector3(0f, 1.6f, 0f);
            var barrel = new Vector3(0.2f, 1.4f, 1.2f);
            var wall = new Wall { Z = 0.4f };
            Assert.Less(TracerPool.ClearMuzzle(wall, barrel, eye, Vector3.forward, 0.4f).z, 0.4f, "at a wall");
            wall.Z = 50f;
            Assert.Less(TracerPool.ClearMuzzle(wall, barrel, eye, Vector3.forward, 0.9f).z, 0.9f, "a zombie closer than the barrel");
            Assert.AreEqual(barrel, TracerPool.ClearMuzzle(wall, barrel, eye, Vector3.forward, 50f), "in the open");
        }

        // ------------------------------------------------------------------ shots and swings

        [Test]
        public void AShot_KicksBackAndUp_AndSettlesWithinHalfASecond()
        {
            var model = Model("weapon.ar_carbine", out _, out _);
            var aim = Simulated(WeaponPhase.Ready, 0, 0f);
            aim.Aiming = true;
            var before = Run(model, aim, 1f);
            model.Shot();
            var kicked = model.Update(aim, Frame);
            Assert.Less(kicked.Position.z, before.Position.z - 0.005f);
            Assert.Greater(kicked.Slide, 0.5f);
            Assert.Greater((kicked.Rotation * Vector3.forward).y, (before.Rotation * Vector3.forward).y);
            var after = Run(model, aim, 0.5f);
            Assert.AreEqual(before.Position.z, after.Position.z, 0.001f);
            Assert.AreEqual(0f, after.Slide);
        }

        [Test]
        public void AutomaticFire_NeverClimbsAway()
        {
            var model = Model("weapon.ar_carbine", out _, out _);
            var ready = Simulated(WeaponPhase.Ready, 0, 0f);
            var start = Run(model, ready, 1f);
            for (var i = 0; i < 300; i++)
            {
                if (i % 4 == 0)
                {
                    model.Shot();
                }

                var pose = model.Update(ready, Frame);
                Assert.Less(Quaternion.Angle(start.Rotation, pose.Rotation), 8f);
                Assert.Less(Vector3.Distance(start.Position, pose.Position), 0.08f);
            }
        }

        [Test]
        public void TheBolt_IsWorkedAfterEachShot_AndClosedBeforeTheNext()
        {
            var model = Model("weapon.sniper_bolt", out var weapon, out _);
            var ready = Simulated(WeaponPhase.Ready, 0, 0f);
            Run(model, ready, 1f);
            model.Shot();
            var open = 0f;
            for (var t = 0f; t < 60f / weapon.Rpm - Frame; t += Frame)
            {
                open = Mathf.Max(open, model.Update(ready, Frame).Action);
            }

            Assert.Greater(open, 0.95f);
            Assert.AreEqual(0f, model.Pose.Action);
            Assert.AreEqual(HandAnchor.Hold, model.Pose.Right.To);
        }

        [Test]
        public void ASwing_LooksTheSame_FromTheSimulationAndFromARemoteFlag()
        {
            var own = Model("weapon.melee_fireaxe", out var weapon, out var hold);
            var remote = Model("weapon.melee_fireaxe", out _, out _);
            Run(own, Simulated(WeaponPhase.Ready, 0, 0f), 0.5f);
            Run(remote, Remote(), 0.5f);
            remote.Swing();
            var stages = new[] { weapon.WindupMs / 1000f, weapon.ActiveMs / 1000f, weapon.RecoveryMs / 1000f };
            var nearest = float.MaxValue;
            for (byte stage = 0; stage < 3; stage++)
            {
                RunStage(own, WeaponPhase.Swing, stage, stages[stage], false, (t, pose) =>
                {
                    var other = remote.Update(Remote(), Frame);
                    nearest = Mathf.Min(nearest, Vector3.Distance(pose.Position, hold.SwingImpact.Position));
                    if (stage != 1) // the active stage moves far per frame; a frame of difference is fine there
                    {
                        Assert.Less(Vector3.Distance(pose.Position, other.Position), 0.12f, $"stage {stage}, t {t}");
                    }
                });
            }

            Assert.Less(nearest, 0.1f, "the swing goes through the impact pose");
            Run(remote, Remote(), 0.3f);
            Assert.AreEqual(WeaponPhase.Ready, remote.ShownPhase);
        }

        // ------------------------------------------------------------------ every weapon, every phase

        [Test]
        public void NothingJumps_ThroughEveryPhaseOfEveryWeapon()
        {
            foreach (var weapon in LoadCatalog().Weapons)
            {
                var model = Model(weapon.Id, out _, out _);
                var last = Run(model, Simulated(WeaponPhase.Ready, 0, 0f), 1f);

                void Check(float t, WeaponPose pose)
                {
                    Assert.IsTrue(Finite(pose.Position) && Finite(pose.Rotation * Vector3.forward), weapon.Id);
                    Assert.Less(Vector3.Distance(last.Position, pose.Position), 0.09f, $"{weapon.Id} {model.ShownPhase} t {t}");
                    Assert.Less(Quaternion.Angle(last.Rotation, pose.Rotation), 30f, $"{weapon.Id} {model.ShownPhase} t {t}");
                    last = pose;
                }

                void Rest(float seconds) =>
                    RunStage(model, WeaponPhase.Ready, 0, seconds, false, (t, _) => Check(t, model.Update(Simulated(WeaponPhase.Ready, 0, 0f), Frame)));

                if (!weapon.IsMelee)
                {
                    if (weapon.PerShellReload)
                    {
                        RunStage(model, WeaponPhase.Reloading, WeaponState.StageShellStart, weapon.ReloadStartMs / 1000f, false, Check);
                        RunStage(model, WeaponPhase.Reloading, WeaponState.StageShellRound, weapon.ReloadPerRoundMs / 1000f, false, Check);
                        RunStage(model, WeaponPhase.Reloading, WeaponState.StageShellRound, weapon.ReloadPerRoundMs / 1000f, false, Check);
                        RunStage(model, WeaponPhase.Reloading, WeaponState.StageShellEnd, weapon.ReloadEndMs / 1000f, false, Check);
                    }
                    else
                    {
                        RunStage(model, WeaponPhase.Reloading, WeaponState.StageReloadWhole, weapon.ReloadTacticalMs / 1000f, false, Check);
                        Rest(0.4f);
                        RunStage(model, WeaponPhase.Reloading, WeaponState.StageReloadWhole, weapon.ReloadEmptyMs / 2000f, true, Check);
                    }

                    Rest(0.4f);
                }

                RunStage(model, WeaponPhase.Switching, WeaponState.StageHolster, weapon.HolsterMs / 1000f, false, Check);
                RunStage(model, WeaponPhase.Switching, WeaponState.StageEquip, weapon.EquipMs / 1000f, false, Check);
                Rest(0.4f);
            }
        }

        [Test]
        public void UpdatesAndShots_AllocateNothing()
        {
            var model = Model("weapon.ar_carbine", out _, out _);
            var reload = Simulated(WeaponPhase.Reloading, WeaponState.StageReloadWhole, 1f);
            Run(model, reload, 0.1f);
            model.Shot();
            Assert.That(() =>
                {
                    for (var i = 0; i < 1000; i++)
                    {
                        model.Shot();
                        model.Update(reload, Frame);
                    }
                },
                UnityEngine.TestTools.Constraints.ConstraintExtensions.AllocatingGCMemory(Is.Not));

            // Control: the measurement sees an allocation.
            Assert.That(() => { _ = new float[16]; }, UnityEngine.TestTools.Constraints.Is.AllocatingGCMemory());
        }

        private static bool Finite(Vector3 v) => float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);
    }
}
