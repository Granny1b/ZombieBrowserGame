using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.DevTools.AnimationReview;
using Game.DevTools.Editor;
using Game.DevTools.WeaponCreator;
using Game.Inventory.Editor;
using Game.Net;
using Game.Net.Combat;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Game.Inventory.Tests
{
    /// <summary>
    /// The Weapon Creator without its window (ADR 012): new weapons, the item that follows the weapon, edits, words and
    /// numbers. Everything is made in memory, so the project's assets stay as they are.
    /// </summary>
    public sealed class WeaponCreatorTests
    {
        private readonly List<Object> _made = new List<Object>();

        private WeaponCatalog _weapons;
        private ItemCatalogDefinition _items;

        [SetUp]
        public void CopyTheCatalogs()
        {
            var (items, weapons) = ItemContentGenerator.LoadItems();
            _weapons = Made(Object.Instantiate(weapons));
            _items = Made(Object.Instantiate(items));
        }

        [TearDown]
        public void CleanUp()
        {
            foreach (var made in _made.Where(m => m != null))
            {
                Object.DestroyImmediate(made);
            }

            _made.Clear();
        }

        private T Made<T>(T thing) where T : Object
        {
            _made.Add(thing);
            return thing;
        }

        /// <summary>A first weapon with the numbers of the code: the owner's own could already break a rule of a test.</summary>
        private WeaponDefinition Starter(string id)
        {
            var weapon = Made(ScriptableObject.CreateInstance<WeaponDefinition>());
            StarterWeaponsGenerator.FillWeapon(weapon, id);
            return weapon;
        }

        private WeaponDefinition Make(string name, WeaponDefinition source, List<string> paths = null) =>
            WeaponCreation.Make(_weapons, _items, WeaponCreation.TakenIds(_weapons, _items), name, source, (asset, path) =>
            {
                Made(asset);
                paths?.Add(path);
            });

        // ------------------------------------------------------------------ names

        [TestCase("Uzi", "weapon.uzi")]
        [TestCase("  MP-5 K ", "weapon.mp_5_k")]
        [TestCase("Älgstudsare 98", "weapon.algstudsare_98")]
        [TestCase("St. Etienne", "weapon.st_etienne")]
        [TestCase("?!", "")]
        [TestCase("", "")]
        [TestCase(null, "")]
        public void AnId_IsMadeFromTheName(string name, string id)
        {
            Assert.That(WeaponCreation.IdOf(name), Is.EqualTo(id));
            Assert.That(id.Length == 0 || WeaponCreation.IsNewId(id));
        }

        [Test]
        public void AName_ThatCannotBeUsed_IsExplained()
        {
            var taken = new[] { "weapon.uzi" };
            Assert.That(WeaponCreation.NameProblem("Uzi 2", taken), Is.Null);
            Assert.That(WeaponCreation.NameProblem("UZI", taken), Is.Not.Null, "there is one");
            Assert.That(WeaponCreation.NameProblem("...", taken), Is.Not.Null, "nothing left");
            Assert.That(WeaponCreation.NameProblem(new string('a', 100), taken), Is.Not.Null, "too long");
            Assert.That(WeaponCreation.IsNewId("weapon.a.b"), Is.False);
            Assert.That(WeaponCreation.IsNewId("weapon.Uzi"), Is.False);
            Assert.That(WeaponCreation.TakenIds(_weapons, _items), Is.SupersetOf(_weapons.Weapons.Select(w => w.Id)));
            Assert.That(() => Make("Pistol Light", _weapons.Weapons[0]), Throws.ArgumentException);
        }

        // ------------------------------------------------------------------ a new weapon

        [TestCase("weapon.pistol_light", EquipSlotFlags.Sidearm)]
        [TestCase("weapon.shotgun_pump", EquipSlotFlags.LongGun)]
        [TestCase("weapon.ar_carbine", EquipSlotFlags.LongGun)]
        [TestCase("weapon.sniper_bolt", EquipSlotFlags.LongGun)]
        [TestCase("weapon.melee_fireaxe", EquipSlotFlags.Melee)]
        public void ANewWeapon_WorksAtOnce_AndLeavesTheOthersAlone(string sourceId, EquipSlotFlags slots)
        {
            var source = _weapons.FindWeapon(sourceId);
            var before = EditorJsonUtility.ToJson(source);
            var weaponsBefore = _weapons.Weapons.ToArray();
            var itemsBefore = _items.Items.ToArray();
            var paths = new List<string>();
            var weapon = Make("Test Weapon 4711", source, paths);

            Assert.That(weapon.Id, Is.EqualTo("weapon.test_weapon_4711"));
            Assert.That(weapon.name, Is.EqualTo(weapon.Id), "Unity wants the name of the file");
            Assert.That(weapon.DisplayName, Is.EqualTo("Test Weapon 4711"));
            Assert.That((weapon.ModelId, weapon.IconId), Is.EqualTo((source.ModelId, source.IconId)), "it looks like the source");
            Assert.That(weapon.DamageCentiHp, Is.EqualTo(source.DamageCentiHp));
            Assert.That(paths, Is.EqualTo(new[] { StarterWeaponsGenerator.WeaponPath(weapon.Id), WeaponItemSync.ItemPath(weapon.Id) }));

            Assert.That(_weapons.Weapons, Is.EqualTo(weaponsBefore.Append(weapon)), "at the end: the place is the number on the wire");
            var item = WeaponItemSync.Find(_items, weapon.Id);
            Assert.That(_items.Items, Is.EqualTo(itemsBefore.Append(item)));
            Assert.That(item.EquipSlots, Is.EqualTo(slots));
            Assert.That(WeaponItemSync.Matches(weapon, item));
            Assert.That(item.WeightGrams, Is.EqualTo(WeaponItemSync.Find(_items, sourceId).WeightGrams));

            Assert.That(_weapons.Validate(), Is.Empty);
            Assert.That(_items.Validate(_weapons), Is.Empty);
            Assert.That(EditorJsonUtility.ToJson(source), Is.EqualTo(before));
            Assert.That(() => Make("Test weapon 4711", source), Throws.ArgumentException, "only once");
        }

        [Test]
        public void OnlyANewWeapon_CanBeDeleted()
        {
            foreach (var id in StarterWeaponsGenerator.WeaponIds)
            {
                Assert.That(WeaponCreation.WhyNotDelete(_weapons.FindWeapon(id)), Is.Not.Null, id);
            }

            Assert.That(WeaponCreation.IsNewToGit(StarterWeaponsGenerator.WeaponPath("weapon.pistol_light")), Is.Not.True, "known, or git is not there");
        }

        [Test]
        public void AWeaponThatWasInAServerBuild_IsRememberedForGood()
        {
            var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            try
            {
                Assert.That(BuildTools.BuiltIds(path), Is.Empty, "no build yet");
                BuildTools.RememberBuilt(path, new[] { "weapon.uzi", "weapon.ar_carbine" });
                BuildTools.RememberBuilt(path, new[] { "weapon.ar_carbine", "weapon.knife" });
                Assert.That(BuildTools.BuiltIds(path), Is.EqualTo(new[] { "weapon.ar_carbine", "weapon.knife", "weapon.uzi" }));
            }
            finally
            {
                File.Delete(path);
            }
        }

        // ------------------------------------------------------------------ the committed content

        [Test]
        public void EveryCommittedWeapon_HasAnItemThatFollowsIt()
        {
            foreach (var weapon in _weapons.Weapons)
            {
                var item = WeaponItemSync.Find(_items, weapon.Id);
                Assert.That(item, Is.Not.Null, weapon.Id);
                Assert.That(item.EquipSlots, Is.EqualTo(WeaponItemSync.SlotsFor(weapon.Slot)), weapon.Id);
                Assert.That((item.DisplayName, item.ModelId, item.IconId), Is.EqualTo((weapon.DisplayName, weapon.ModelId, weapon.IconId)), weapon.Id);
                Assert.That(WeaponItemSync.Matches(weapon, item), weapon.Id);
            }
        }

        [Test]
        public void TheCommittedContent_HasNoProblems() =>
            Assert.That(WeaponCreation.AllProblems().Select(p => $"{WeaponWords.Name(p.Weapon)}: {p.Text}"), Is.Empty);

        // ------------------------------------------------------------------ edits

        [Test]
        public void AnotherType_ChangesWhereTheGunIsCarried_ButNeverIntoMelee()
        {
            var weapon = Starter("weapon.pistol_light");
            WeaponEdits.SetType(weapon, WeaponClass.AssaultRifle);
            Assert.That((weapon.Class, weapon.Slot), Is.EqualTo((WeaponClass.AssaultRifle, WeaponSlot.Primary)));
            WeaponEdits.SetType(weapon, WeaponClass.Pistol);
            Assert.That(weapon.Slot, Is.EqualTo(WeaponSlot.Sidearm));
            Assert.That(() => WeaponEdits.SetType(weapon, WeaponClass.Melee), Throws.ArgumentException);
            Assert.That(WeaponEdits.CanBecome(Starter("weapon.melee_fireaxe"), WeaponClass.Pistol), Is.False);
        }

        [Test]
        public void TheLastWayToFire_Stays_AndTheFirstOneIsAlwaysOneItHas()
        {
            var weapon = Starter("weapon.ar_carbine");
            weapon.FireModes = FireModeFlags.Semi | FireModeFlags.Auto;
            weapon.DefaultFireMode = FireMode.Auto;
            WeaponEdits.SetMode(weapon, FireMode.Auto, false);
            Assert.That((weapon.FireModes, weapon.DefaultFireMode), Is.EqualTo((FireModeFlags.Semi, FireMode.Semi)));
            WeaponEdits.SetMode(weapon, FireMode.Semi, false);
            Assert.That(weapon.FireModes, Is.EqualTo(FireModeFlags.Semi));
        }

        [Test]
        public void AnyNumberOfPellets_HasAPatternThatFits([NUnit.Framework.Range(1, WeaponDefinition.MaxPellets)] int count)
        {
            var weapon = Starter("weapon.shotgun_pump");
            WeaponEdits.SetPellets(weapon, count);
            var problems = weapon.Validate(_weapons.BakeRules(), _weapons.FindAmmo(weapon.AmmoId));
            Assert.That(problems.Where(p => p.StartsWith("Pellet", StringComparison.Ordinal)), Is.Empty);
            Assert.That(weapon.PelletCount, Is.EqualTo(count));
        }

        [Test]
        public void TheDamageAtADistance_StaysInOrder()
        {
            var weapon = Starter("weapon.ar_carbine");
            WeaponEdits.SetFalloff(weapon, 5000, 600, 3000);
            Assert.That(WeaponEdits.HasSimpleFalloff(weapon));
            Assert.That(weapon.Falloff[1].DistanceCm, Is.GreaterThan(weapon.Falloff[0].DistanceCm));
            Assert.That(DamageModel.FalloffPermille(weapon.Falloff, 5000), Is.EqualTo(1000));
            Assert.That(DamageModel.FalloffPermille(weapon.Falloff, 100000), Is.EqualTo(600));
            WeaponEdits.AddFalloff(weapon);
            Assert.That(WeaponEdits.HasSimpleFalloff(weapon), Is.False);
            Assert.That(weapon.Falloff[2].DistanceCm, Is.GreaterThan(weapon.Falloff[1].DistanceCm));
            WeaponEdits.RemoveFalloff(weapon, 2);
            Assert.That(WeaponEdits.HasSimpleFalloff(weapon));
        }

        [Test]
        public void AFlyingBullet_AndAShorterRange_KeepTheWeaponValid()
        {
            var weapon = Starter("weapon.ar_carbine");
            WeaponEdits.SetProjectile(weapon, true);
            WeaponEdits.SetMaxRange(weapon, 4000);
            Assert.That(weapon.EffectiveRangeCm, Is.LessThanOrEqualTo(4000));
            Assert.That(weapon.Validate(_weapons.BakeRules(), _weapons.FindAmmo(weapon.AmmoId)), Is.Empty);
        }

        [Test]
        public void ABulletThatIsGone_HitsNothing_AndTheGoodRangeMustBeBefore()
        {
            var weapon = Starter("weapon.sniper_bolt");
            weapon.MuzzleVelocityCmPerS = 5000;
            var flown = _weapons.Bake(weapon).MuzzleVelocityCmPerS; // one second
            var numbers = new WeaponNumbers(_weapons, weapon);
            Assert.That(flown, Is.LessThan(weapon.EffectiveRangeCm));
            Assert.That(numbers.Damage(flown), Is.GreaterThan(0f));
            Assert.That(numbers.Damage(flown + 1), Is.NaN);
            Assert.That(numbers.ShotsToKill(flown + 1), Is.EqualTo(WeaponNumbers.Never));

            var problems = weapon.Validate(_weapons.BakeRules(), _weapons.FindAmmo(weapon.AmmoId));
            Assert.That(problems.Select(WeaponWords.Plain), Has.Some.StartsWith("The bullet is gone after"));
            weapon.EffectiveRangeCm = flown;
            problems = weapon.Validate(_weapons.BakeRules(), _weapons.FindAmmo(weapon.AmmoId));
            Assert.That(problems.Select(WeaponWords.Plain), Has.None.StartsWith("The bullet is gone after"));
        }

        [Test]
        public void AnotherAmmo_TakesTheRoundsOfNewPlayersAlong()
        {
            var (old, other) = (_weapons.FindAmmo("ammo.9mm"), _weapons.FindAmmo("ammo.45acp"));
            var pistol = Starter("weapon.pistol_light");
            var kit = Made(ScriptableObject.CreateInstance<StarterKitDefinition>());
            kit.Sidearm = pistol;
            kit.Reserves = new[] { new StarterKitDefinition.AmmoReserve { Ammo = old, Rounds = 15 } };
            _weapons.StarterKit = kit;

            WeaponEdits.SetAmmo(_weapons, Starter("weapon.pistol_light"), other);
            Assert.That(kit.ReserveOf(old.Id), Is.EqualTo(15), "not a weapon new players start with");
            WeaponEdits.SetAmmo(_weapons, pistol, other);
            Assert.That((pistol.AmmoId, kit.ReserveOf(old.Id), kit.ReserveOf(other.Id)), Is.EqualTo((other.Id, 0, 15)));

            kit.Primary = Starter("weapon.pistol_light");
            kit.Primary.AmmoId = other.Id;
            WeaponEdits.SetAmmo(_weapons, pistol, old);
            Assert.That(kit.ReserveOf(other.Id), Is.EqualTo(15), "the other gun still needs them");
        }

        [Test]
        public void AStartWeaponInTheWrongPlace_IsToldOnThatWeapon()
        {
            var weapon = Make("Kit Gun 4711", _weapons.FindWeapon("weapon.pistol_light"));
            var kit = Made(ScriptableObject.CreateInstance<StarterKitDefinition>());
            (kit.Sidearm, kit.StartSlot) = (weapon, WeaponSlot.Sidearm);
            _weapons.StarterKit = kit;
            weapon.Slot = WeaponSlot.Primary;
            var problems = _weapons.Validate().Where(p => p.StartsWith("starter kit", StringComparison.Ordinal)).ToList();
            Assert.That(problems, Has.Count.EqualTo(1));
            var plain = WeaponCreation.Plain(problems[0], _weapons);
            Assert.That(plain.Weapon, Is.EqualTo(weapon));
            Assert.That(plain.Text, Does.Contain(WeaponWords.Carried(WeaponSlot.Sidearm)).And.Not.Contain("weapon."));
        }

        [Test]
        public void Recoil_IsScaledAsAWhole_AndTheStrengthIsFoundAgain()
        {
            var start = new[] { new RecoilKick(400, 0), new RecoilKick(500, -120), new RecoilKick(450, 90) };
            Assert.That(WeaponEdits.ScaleRecoil(start, 200)[1], Is.EqualTo(new RecoilKick(1000, -240)));
            foreach (var percent in new[] { 10, 55, 100, 137, 300 })
            {
                Assert.That(WeaponEdits.RecoilPercent(start, WeaponEdits.ScaleRecoil(start, percent), 300), Is.EqualTo(percent));
            }

            Assert.That(WeaponEdits.RecoilPercent(start, start.Take(2).ToArray(), 300), Is.EqualTo(-1), "another pattern");
            Assert.That(WeaponEdits.RecoilPercent(start, new[] { start[0], start[1], new RecoilKick(1, 900) }, 300), Is.EqualTo(-1));
        }

        [Test]
        public void TheOtherWayToReload_HasTimesToStartFrom()
        {
            var weapon = Starter("weapon.ar_carbine");
            (weapon.ReloadStartMs, weapon.ReloadPerRoundMs, weapon.ReloadEndMs) = (0, 0, 0);
            WeaponEdits.SetPerRound(weapon, true);
            Assert.That(weapon.ReloadPerRoundMs, Is.GreaterThan(0));
            Assert.That(WeaponEdits.FullReloadMs(weapon), Is.GreaterThan(weapon.MagazineSize * weapon.ReloadPerRoundMs));
        }

        // ------------------------------------------------------------------ words and numbers

        [Test]
        public void Problems_AreSaidWithoutTheWordsOfTheCode()
        {
            var edits = new Action<WeaponDefinition>[]
            {
                w => w.DisplayName = " ", w => w.AmmoId = string.Empty, w => w.Rpm = 0, w => w.Rpm = 1800, w => w.MagazineSize = 0, w => w.MagazineSize = 2,
                w => w.DamageCentiHp = 0, w => w.ReloadEmptyMs = 9000, w => w.SpreadHipMillideg = -1, w => w.NoiseRadiusCm = -1, w => w.Slot = WeaponSlot.Melee,
                w => w.FireModes = FireModeFlags.None, w => w.FireModes = FireModeFlags.Semi, w => (w.EquipMs, w.HolsterMs, w.Rpm) = (0, 0, 60),
                w => w.Falloff = new[] { new FalloffKey(10, 1000), new FalloffKey(5, 900) }, w => w.RecoilLoopStart = 99,
                w => w.RecoilPattern = new[] { new RecoilKick(30000, 0) }, w => w.PelletPattern = new PelletOffset[3], w => w.EffectiveRangeCm = 0,
            };
            for (var i = 0; i < edits.Length; i++)
            {
                var weapon = Starter("weapon.ar_carbine");
                edits[i](weapon);
                var problems = weapon.Validate(_weapons.BakeRules(), _weapons.FindAmmo(weapon.AmmoId));
                Assert.That(problems, Is.Not.Empty, $"edit {i}");
                foreach (var problem in problems)
                {
                    var plain = WeaponWords.Plain(problem);
                    Assert.That(plain, Is.Not.EqualTo(problem), "not translated");
                    Assert.That(plain, Does.Not.Match(@"permille|centi|millideg|\(ms\)|\bRPM\b|TTK|ticks|semi\b"), problem);
                }
            }

            Assert.That(WeaponWords.Plain("Damage (centi-HP) 0 must be 1..1000000."),
                Is.EqualTo($"Damage: 0 is not possible. It must be {0.01f:0.##} to 10000 health points."));
            Assert.That(WeaponWords.Plain("something new"), Is.EqualTo("something new"));
        }

        [Test]
        public void TheNumbers_AreTheOnesOfTheGame()
        {
            var rules = _weapons.BakeRules();
            foreach (var weapon in _weapons.Weapons)
            {
                var numbers = new WeaponNumbers(_weapons, weapon);
                var settings = _weapons.Bake(weapon);
                var distance = Math.Min(numbers.TypicalDistanceCm, weapon.EffectiveRangeCm);
                var hitting = settings.PelletCount > 1 ? rules.PelletHitPermille(distance) : 1000;
                Assert.That(numbers.ShotsToKill(distance),
                    Is.EqualTo(TtkModel.ShotsToKill(settings, rules.MaxHealthCentiHp, HitboxRegion.Torso, distance, hitting)), weapon.Id);
                Assert.That(numbers.TimeToKillMs(distance),
                    Is.EqualTo(TtkModel.MinTtkMs(settings, rules.MaxHealthCentiHp, HitboxRegion.Torso, distance, hitting)), weapon.Id);
                Assert.That(numbers.ShotsPerSecond, Is.GreaterThan(0f), weapon.Id);
                Assert.That(numbers.ShotsToKill(weapon.MaxRangeCm + 1), Is.EqualTo(WeaponNumbers.Never), weapon.Id);
                Assert.That(numbers.Damage(weapon.MaxRangeCm + 1), Is.NaN, weapon.Id);
                Assert.That(numbers.Recoil(1, aiming: false), Has.Length.EqualTo(1), weapon.Id);
            }
        }

        // ------------------------------------------------------------------ the picture

        [TestCase(WeaponHoldPreview.Pose.Ready)]
        [TestCase(WeaponHoldPreview.Pose.ModelOnly)]
        public void ThePicture_ShowsSomethingOnItsBackground(WeaponHoldPreview.Pose pose)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                Assert.Ignore("needs graphics");
            }

            using var preview = new WeaponHoldPreview("weapon.ar_carbine");
            var target = (RenderTexture)preview.Render(200, 300, 60f, 10f, 1f, pose);
            Assert.That((target.width, target.height, target.antiAliasing), Is.EqualTo((400, 600, 1)), "twice the size, for smooth edges");
            var picture = Made(new Texture2D(target.width, target.height, TextureFormat.RGBA32, false));
            var before = RenderTexture.active;
            RenderTexture.active = target;
            picture.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
            RenderTexture.active = before;

            var pixels = picture.GetPixels();
            var corner = pixels[0];
            Assert.That(corner.maxColorComponent, Is.InRange(0.2f, 0.6f), "the grey behind it");
            Assert.That(corner.a, Is.GreaterThan(0.99f), "the window does not show through");
            var share = pixels.Count(p => Mathf.Abs(p.r - corner.r) + Mathf.Abs(p.g - corner.g) + Mathf.Abs(p.b - corner.b) > 0.05f) / (float)pixels.Length;
            Assert.That(share, Is.InRange(0.01f, 0.95f));
        }
    }
}
