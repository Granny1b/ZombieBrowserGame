using System;
using Game.Net.Combat;
using Game.Player;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>Drawing and holstering (ADR 028): the ways between body and hands, without the art.</summary>
    public sealed class TransferSetTests
    {
        private static TransferSet.Key[] Keys(params float[] progress) =>
            Array.ConvertAll(progress, p => new TransferSet.Key { progress = p, path = new Vector3(p, 2f * p, 0f), ready = p });

        [Test]
        public void AMove_StartsAndEndsExactlyInItsFirstAndLastKey([Values(0f, 0.2f, 0.5f)] float ease, [Values(2, 3, 4, 17)] int count)
        {
            var progress = new float[count];
            for (var i = 0; i < count; i++)
            {
                progress[i] = i / (count - 1f);
            }

            var keys = Keys(progress);
            Assert.That(TransferSet.At(keys, 0f, ease).progress, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(TransferSet.At(keys, 1f, ease).progress, Is.EqualTo(1f).Within(1e-5f));
            Assert.That(TransferSet.At(keys, 1f, ease).path.y, Is.EqualTo(2f).Within(1e-5f));
            Assert.That(TransferSet.At(keys, 7f, ease).progress, Is.EqualTo(1f).Within(1e-5f), "never past the end");
            Assert.That(TransferSet.At(keys, -1f, ease).progress, Is.EqualTo(0f).Within(1e-5f));
        }

        [Test]
        public void AMove_GoesOnlyForward_WithoutAJerkAtTheKeys()
        {
            var keys = Keys(0f, 0.1f, 0.5f, 0.55f, 1f);
            var (last, step) = (0f, 0f);
            for (var i = 1; i <= 400; i++)
            {
                var now = TransferSet.At(keys, i / 400f, 0.2f).progress;
                Assert.That(now, Is.GreaterThanOrEqualTo(last - 1e-5f), "at " + i);
                if (i > 1)
                {
                    Assert.That(now - last - step, Is.EqualTo(0f).Within(2e-4f), "speed at " + i);
                }

                (last, step) = (now, now - last);
            }
        }

        [Test]
        public void At_AllocatesNothing()
        {
            var keys = Keys(0f, 0.4f, 1f);
            TransferSet.At(keys, 0.5f);
            Assert.That(() => { TransferSet.At(keys, 0.3f, 0.2f); }, UnityEngine.TestTools.Constraints.ConstraintExtensions.AllocatingGCMemory(Is.Not));
        }

        [Test]
        public void AWeaponWithoutBothMoves_IsLeftToTheOldMotion()
        {
            var set = ScriptableObject.CreateInstance<TransferSet>();
            try
            {
                set.Weapons = new[]
                {
                    new TransferSet.Moves { ModelId = "weapon.a", Draw = Keys(0f, 1f), Holster = Keys(1f, 0f) },
                    new TransferSet.Moves { ModelId = "weapon.b", Draw = Keys(0f, 1f) },
                };
                Assert.That(set.Find("weapon.a"), Is.SameAs(set.Weapons[0]));
                Assert.That(set.Find("weapon.b"), Is.Null, "no way back to the body");
                Assert.That(set.Find("weapon.c"), Is.Null);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(set);
            }
        }

        [Test]
        public void WhileSomebodyElseMovesTheWeapon_ThePoseStaysTheHold()
        {
            const string folder = "Assets/Game/Content/Weapons/";
            var visuals = AssetDatabase.LoadAssetAtPath<WeaponVisualDefinition>(folder + "WeaponVisuals.asset");
            var weapon = AssetDatabase.LoadAssetAtPath<WeaponCatalog>(folder + "WeaponCatalog.asset").Weapons[0];
            Assert.That(visuals.TryFind(weapon.ModelId, string.Empty, out var entry));

            float Farthest(bool transfers)
            {
                var model = new WeaponPoseModel { Transfers = transfers };
                model.SetWeapon(visuals.FindHold(entry.Hold), entry, WeaponAnimTimings.Of(weapon), false);
                var ready = new WeaponAnimInput { Phase = WeaponPhase.Ready };
                for (var i = 0; i < 60; i++)
                {
                    model.Update(ready, 1f / 60f);
                }

                var (from, farthest, seconds) = (model.Pose.Position, 0f, weapon.HolsterMs / 1000f);
                for (var t = 0f; t < seconds; t += 1f / 60f)
                {
                    var pose = model.Update(new WeaponAnimInput { Phase = WeaponPhase.Switching, Stage = WeaponState.StageHolster, StageSecondsLeft = seconds - t }, 1f / 60f);
                    farthest = Mathf.Max(farthest, Vector3.Distance(from, pose.Position));
                }

                Assert.That(model.StageProgress, Is.GreaterThan(0.8f), "the stage is still the clock");
                return farthest;
            }

            Assert.That(Farthest(true), Is.LessThan(0.03f));
            Assert.That(Farthest(false), Is.GreaterThan(0.1f), "the old motion, without the art");
        }
    }
}
