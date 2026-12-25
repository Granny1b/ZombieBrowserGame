using System;
using System.Collections.Generic;
using System.Linq;
using Game.DevTools.Editor;
using Game.Net.Combat;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.Inventory.Tests
{
    /// <summary>How a weapon feels, in the Weapon Creator (ADR 046): the numbers in the owner's words, and whose they are.</summary>
    public sealed class WeaponFeelToolTests
    {
        private const string Carbine = "weapon.ar_carbine", Own = "weapon.own_gun";

        private readonly List<Object> _made = new List<Object>();
        private WeaponVisualDefinition _visuals;

        [SetUp]
        public void MakeTheVisuals()
        {
            _visuals = Made(ScriptableObject.CreateInstance<WeaponVisualDefinition>());
            WeaponVisualsGenerator.Fill(_visuals);
        }

        [TearDown]
        public void CleanUp()
        {
            _made.ForEach(Object.DestroyImmediate);
            _made.Clear();
        }

        private T Made<T>(T thing) where T : Object
        {
            _made.Add(thing);
            return thing;
        }

        private WeaponDefinition Weapon(string id, string modelId = null)
        {
            var weapon = Made(ScriptableObject.CreateInstance<WeaponDefinition>());
            StarterWeaponsGenerator.FillWeapon(weapon, WeaponVisualsGenerator.IsStarter(id) ? id : Carbine);
            (weapon.Id, weapon.ModelId) = (id, modelId ?? id);
            return weapon;
        }

        /// <summary>The look of an own weapon, made from another one's.</summary>
        private void Look(string from, string id)
        {
            var entries = _visuals.Entries.Where(e => e.ModelId == from).ToArray(); // the model and its stand-in
            for (var i = 0; i < entries.Length; i++)
            {
                entries[i].ModelId = id;
            }

            _visuals.Entries = _visuals.Entries.Concat(entries).ToArray();
        }

        private WeaponFeel Feel(string id) => _visuals.Feels.Single(f => f.ModelId == id);

        private static IEnumerable<WeaponFeels.Field> Fields => WeaponFeels.InTheHands.Concat(WeaponFeels.WhileAiming).Concat(WeaponFeels.AtAShot);

        private static IEnumerable<string> FieldNames() => Fields.Select(f => f.Name);

        // ------------------------------------------------------------------ the numbers

        [TestCaseSource(nameof(FieldNames))]
        public void EveryNumber_IsKept_AndItsLimitsAreAllowed(string name)
        {
            var field = Fields.Single(f => f.Name == name);
            foreach (var value in new[] { field.Least, field.Most, Mathf.Lerp(field.Least, field.Most, 0.3f) })
            {
                WeaponFeels.Change(_visuals, Carbine, (ref WeaponFeel f) => f = field.Set(f, value));
                Assert.That(field.Get(Feel(Carbine)), Is.EqualTo(value).Within(1e-3f));
                Assert.That(_visuals.Validate(), Is.Empty, $"{name} {value}");
            }

            foreach (var starter in StarterWeaponsGenerator.WeaponIds.Select(WeaponVisualsGenerator.StarterFeel))
            {
                Assert.That(field.Get(starter), Is.InRange(field.Least, field.Most), starter.ModelId);
            }
        }

        [Test]
        public void EveryNumberOfTheFeel_HasAField()
        {
            var before = WeaponVisualsGenerator.StarterFeel(Carbine);
            var after = Fields.Aggregate(before, (feel, field) => field.Set(feel, field.Get(feel) + 1f));
            foreach (var number in typeof(WeaponFeel).GetFields().Where(f => f.FieldType == typeof(float) || f.FieldType == typeof(Vector2)))
            {
                var (was, now) = (number.GetValue(before), number.GetValue(after));
                if (was is Vector2 a && now is Vector2 b)
                {
                    Assert.That(a.x != b.x && a.y != b.y, number.Name);
                }
                else
                {
                    Assert.That(now, Is.Not.EqualTo(was), number.Name);
                }
            }
        }

        [Test]
        public void AChange_StaysWithItsWeapon_AndTheLookFollowsTheKick()
        {
            var others = _visuals.Feels.Where(f => f.ModelId != Carbine).ToArray();
            WeaponFeels.Change(_visuals, Carbine, (ref WeaponFeel f) => (f.KickPitch, f.KickBack) = (7f, 0.05f));
            Assert.That(_visuals.Feels.Where(f => f.ModelId != Carbine), Is.EqualTo(others));
            Assert.That(_visuals.Entries.Where(e => e.ModelId == Carbine).Select(e => (e.KickPitch, e.KickBack)), Is.All.EqualTo((7f, 0.05f)));
            Assert.That(_visuals.Entries.Where(e => e.ModelId == "weapon.ar_battle").Select(e => e.KickPitch), Has.None.EqualTo(7f));
        }

        [Test]
        public void Undo_TakesAChangeBack()
        {
            var was = Feel(Carbine).AimDistance;
            Undo.IncrementCurrentGroup();
            Undo.RecordObject(_visuals, "Change Feel");
            WeaponFeels.Change(_visuals, Carbine, (ref WeaponFeel f) => f.AimDistance = 3f);
            Undo.FlushUndoRecordObjects();
            Assert.That(Feel(Carbine).AimDistance, Is.EqualTo(3f));
            Undo.PerformUndo();
            Assert.That(Feel(Carbine).AimDistance, Is.EqualTo(was));
        }

        [Test]
        public void TheFirstNumbers_ComeBack()
        {
            WeaponFeels.Change(_visuals, Carbine, (ref WeaponFeel f) => (f.AimDistance, f.ShotRoll, f.DropsMagazine) = (3f, 9f, false));
            WeaponFeels.Reset(_visuals, Weapon(Carbine));
            Assert.That(Feel(Carbine), Is.EqualTo(WeaponVisualsGenerator.StarterFeel(Carbine)));

            // An own weapon gets those of the first weapon of its type, and stays held as it is.
            Look("weapon.shotgun_pump", Own);
            var own = Weapon(Own);
            own.Class = WeaponClass.Sniper;
            WeaponFeels.Copy(_visuals, "weapon.shotgun_pump", Own, WeaponHold.Stockless);
            WeaponFeels.Reset(_visuals, own);
            Assert.That((Feel(Own).KickPitch, Feel(Own).Hold), Is.EqualTo((WeaponVisualsGenerator.StarterFeel("weapon.sniper_bolt").KickPitch, WeaponHold.Stockless)));
        }

        [Test]
        public void MakingTheLooksAgain_KeepsWhatTheOwnerSet()
        {
            WeaponFeels.Change(_visuals, Carbine, (ref WeaponFeel f) => (f.KickPitch, f.AimDistance) = (5f, 2.5f));
            WeaponVisualsGenerator.Fill(_visuals);
            Assert.That((Feel(Carbine).KickPitch, Feel(Carbine).AimDistance), Is.EqualTo((5f, 2.5f)));
            Assert.That(_visuals.Entries.Where(e => e.ModelId == Carbine).Select(e => e.KickPitch), Is.All.EqualTo(5f));
            Assert.That(_visuals.Feels, Has.Length.EqualTo(StarterWeaponsGenerator.WeaponIds.Length));
        }

        // ------------------------------------------------------------------ whose they are

        [Test]
        public void AnOwnModel_GetsACopy_OfTheFeelOfItsSource()
        {
            WeaponFeels.Change(_visuals, "weapon.ar_battle", (ref WeaponFeel f) => f.AimDistance = 2.2f);
            Look("weapon.ar_battle", Own);
            WeaponFeels.Copy(_visuals, "weapon.ar_battle", Own, WeaponHold.Rifle);
            Assert.That((Feel(Own).AimDistance, Feel(Own).KickPitch), Is.EqualTo((2.2f, Feel("weapon.ar_battle").KickPitch)), "not the first rifle's");

            WeaponFeels.Change(_visuals, Own, (ref WeaponFeel f) => f.AimDistance = 1.5f);
            Assert.That(Feel("weapon.ar_battle").AimDistance, Is.EqualTo(2.2f), "from now on they are two");
            WeaponFeels.Change(_visuals, Own, (ref WeaponFeel f) => f.KickPitch = 9f);
            _visuals.Entries = _visuals.Entries.Where(e => e.ModelId != Own).ToArray();
            Look(Carbine, Own);
            WeaponFeels.Copy(_visuals, "weapon.ar_carbine", Own, WeaponHold.Rifle);
            Assert.That(Feel(Own).AimDistance, Is.EqualTo(1.5f), "another model keeps what was tuned");
            Assert.That(_visuals.Entries.Where(e => e.ModelId == Own).Select(e => e.KickPitch), Is.All.EqualTo(9f), "and players far away see the same kick");
            Assert.That(_visuals.Validate(), Is.Empty);

            WeaponFeels.Remove(_visuals, Own);
            Assert.That(WeaponFeels.Has(_visuals, Own), Is.False);
            Assert.That(_visuals.Feels, Has.Length.EqualTo(StarterWeaponsGenerator.WeaponIds.Length));
        }

        [Test]
        public void HeldInAnotherWay_ItStartsLikeTheFirstWeaponHeldThatWay()
        {
            Look("weapon.pistol_light", Own);
            WeaponFeels.Copy(_visuals, Carbine, Own, WeaponHold.Pistol);
            Assert.That((Feel(Own).Hold, Feel(Own).KickPitch), Is.EqualTo((WeaponHold.Pistol, Feel("weapon.pistol_light").KickPitch)));
        }

        [Test]
        public void AModelFromBefore_BorrowsUntilItIsChanged()
        {
            Look("weapon.pistol_heavy", Own);
            Assert.That(WeaponFeels.Of(_visuals, Own).ModelId, Is.EqualTo("weapon.pistol_light"), "the first one held the same way");
            WeaponFeels.Change(_visuals, Own, (ref WeaponFeel f) => f.ShotFov = 3f);
            Assert.That(Feel(Own).ShotFov, Is.EqualTo(3f));
            Assert.That(Feel("weapon.pistol_light").ShotFov, Is.EqualTo(WeaponVisualsGenerator.StarterFeel("weapon.pistol_light").ShotFov));
        }

        [Test]
        public void ARememberedFeel_IsSavedToo()
        {
            var feel = WeaponVisualsGenerator.StarterFeel(Carbine);
            feel.KickPitch = 9f;
            Look(Carbine, Own);
            var before = EditorUtility.GetDirtyCount(_visuals);
            WeaponFeels.Restore(_visuals, Own, feel);
            Assert.That(Feel(Own).KickPitch, Is.EqualTo(9f));
            Assert.That(EditorUtility.GetDirtyCount(_visuals), Is.GreaterThan(before), "else the file keeps the old numbers");
        }

        [TestCase(Carbine, true)]
        [TestCase("weapon.pistol_light", true)]
        [TestCase("weapon.pistol_heavy", false)]
        [TestCase("weapon.sniper_bolt", false)]
        [TestCase("weapon.shotgun_pump", false)]
        [TestCase("weapon.nobody", false)]
        public void OnlyAWholeMagazine_CanFall(string id, bool falls) => Assert.That(WeaponFeels.HasAMagazineToDrop(_visuals, id), Is.EqualTo(falls));

        [Test]
        public void OnlyAWeaponWithItsOwnModel_HasNumbersToChange()
        {
            Assert.That(WeaponFeels.HasOwn(Weapon(Carbine)));
            Assert.That(WeaponFeels.HasOwn(Weapon(Carbine, Carbine + ".own")));
            Assert.That(WeaponFeels.HasOwn(Weapon(Own)));
            Assert.That(WeaponFeels.HasOwn(Weapon(Own, Carbine)), Is.False, "it looks like the carbine");
        }

        // ------------------------------------------------------------------ what is wrong, in words

        [Test]
        public void EveryProblem_IsSaidInTheOwnersWords()
        {
            var broken = Fields.Select(field => (WeaponFeels.Edit)((ref WeaponFeel f) => f = field.Set(f, 99000f)))
                .Append((ref WeaponFeel f) => f.AimShoulder = new Vector2(0.75f, 0.45f)).ToList();
            foreach (var edit in broken)
            {
                WeaponFeels.Reset(_visuals, Weapon(Carbine));
                WeaponFeels.Change(_visuals, Carbine, edit);
                var problems = WeaponFeels.Problems(_visuals, Carbine);
                Assert.That(problems, Is.Not.Empty);
                foreach (var problem in problems)
                {
                    var plain = WeaponWords.Plain(problem);
                    Assert.That(plain, Is.Not.EqualTo(problem), "not translated");
                    Assert.That(plain, Does.Not.Match(@"weapon\.|\(feel\)|parallax|hitbox|settle|server"), problem);
                }
            }

            Assert.That(WeaponWords.Plain("weapon.own.own (feel): kick back is 0.4, it must be 0 to 0.3.".Replace("0.4", $"{0.4f}").Replace("0.3", $"{0.3f}")),
                Is.EqualTo("How it feels - Jumps back: 40 is not possible. It must be 0 to 30 cm."));
            Assert.That(WeaponWords.Plain("weapon.own (feel): listed twice."), Does.Contain("twice").And.Not.Contain("feel)"));
        }

        [Test]
        public void TheFirstWeapons_HaveNoProblems() =>
            Assert.That(StarterWeaponsGenerator.WeaponIds.SelectMany(id => WeaponFeels.Problems(_visuals, id)), Is.Empty);
    }
}
