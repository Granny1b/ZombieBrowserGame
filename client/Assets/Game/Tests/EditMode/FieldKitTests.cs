using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.DevTools.Editor;
using Game.Net.Combat;
using Game.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using ConstraintExtensions = UnityEngine.TestTools.Constraints.ConstraintExtensions;

namespace Game.Tests.EditMode
{
    /// <summary>
    /// The Field Kit HUD (<see cref="FieldKitView"/>): what it binds, what it removes, the plain HUD without the art, one
    /// canvas, and no allocation per shot. The art itself is git-ignored, so these tests build a stand-in with the same
    /// child names; the last test checks the real prefab on a PC whose local registry maps it.
    /// </summary>
    public class FieldKitTests
    {
        private static readonly string[] ExampleTexts =
        {
            // "BLEEDING" is no example since ADR 023: the game says the same.
            "CANTEEN", "0.7 L", "HOLD TO DRINK", "NORTH QUAY", "248 m", "76", "KIT", "SEARCH",
        };

        private readonly List<Object> _created = new List<Object>();
        private Sprite _icon;

        [SetUp]
        public void SetUp()
        {
            var texture = new Texture2D(4, 4);
            _icon = Sprite.Create(texture, new Rect(0f, 0f, 4f, 4f), Vector2.zero);
            _created.Add(texture);
            _created.Add(_icon);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _created)
            {
                if (o != null)
                {
                    Object.DestroyImmediate(o);
                }
            }

            _created.Clear();
        }

        // ---- the plain HUD without the art ----

        [Test]
        public void WithoutTheArt_TheHudIsThePlainOne()
        {
            var hud = BuildHud(null);
            Assert.That(hud.transform.Find("FieldKit"), Is.Null);
            AssertShared(hud);
            Assert.That(hud.transform.Find("Health/Value"), Is.Not.Null);
            Assert.That(hud.transform.Find("Weapon/Magazine"), Is.Not.Null);

            // A local registry that lists other art only (the character) changes nothing.
            var other = BuildHud(Registry((AssetRegistry.PlayerCharacterId, Track(new GameObject("model")))));
            Assert.That(other.transform.Find("FieldKit"), Is.Null);
            Assert.That(other.transform.Find("Health"), Is.Not.Null);
        }

        [Test]
        public void AnArtPrefabThatDoesNotFit_IsRefusedWithAWarning()
        {
            var kit = FakeKit();
            Object.DestroyImmediate(kit.transform.Find("Exploration/Equipped/Amount").gameObject);
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Exploration/Equipped/Amount.*plain HUD"));
            var hud = BuildHud(Registry((HudSkinIds.FieldKit, kit)));
            Assert.That(hud.transform.Find("FieldKit"), Is.Null);
            Assert.That(hud.transform.Find("Health"), Is.Not.Null);
            Assert.That(hud.transform.Find("Weapon"), Is.Not.Null);

            Assert.That(FieldKitView.Problem(Track(new GameObject("3D model")).transform), Does.Contain("RectTransform"));

            // The art without the pack its fonts come from: the numbers would be invisible.
            var fontless = FakeKit();
            fontless.transform.Find("Exploration/Vitals/HealthValue").GetComponent<Text>().font = null;
            Assert.That(FieldKitView.Problem(fontless.transform), Does.Contain("HealthValue").And.Contain("font"));
        }

        // ---- the art on the one canvas ----

        [Test]
        public void WithTheArt_ItReplacesThePlainPanelsOnTheSameCanvas()
        {
            var hud = BuildHud(Registry((HudSkinIds.FieldKit, FakeKit())));
            var kit = hud.transform.Find("FieldKit");
            Assert.That(kit, Is.Not.Null);
            Assert.That(kit.GetSiblingIndex(), Is.EqualTo(0), "behind the reticle, hit marker, kill feed and death screen");
            Assert.That(hud.transform.Find("Health"), Is.Null);
            Assert.That(hud.transform.Find("Weapon"), Is.Null);
            AssertShared(hud);
        }

        [Test]
        public void EverythingWithoutDataIsRemoved()
        {
            var kit = Bind(out _).Root;
            foreach (var path in new[]
                     {
                         "Inventory", "Exploration/Location", "Exploration/Interact", "Exploration/Bearing/Waypoint",
                         "Exploration/Bearing/Flag backing", "Exploration/QuickSlots/Slot 5", "Exploration/New example",
                     })
            {
                Assert.That(kit.Find(path), Is.Null, path);
            }

            // Hunger, thirst and bleeding have data since ADR 023: they stay, hidden until the server said something.
            foreach (var path in new[] { "Exploration/Vitals/Hunger", "Exploration/Vitals/Thirst", "Exploration/Vitals/Bleeding" })
            {
                Assert.That(kit.Find(path), Is.Not.Null, path);
                Assert.That(kit.Find(path).gameObject.activeSelf, Is.False, path);
            }

            AssertNoExampleText(kit);
            Assert.That(kit.Find("Exploration/Vitals").gameObject.activeSelf, Is.False, "nothing shows before there is data");
            Assert.That(kit.Find("Exploration/Equipped").gameObject.activeSelf, Is.False);
            Assert.That(kit.Find("Exploration/QuickSlots").gameObject.activeSelf, Is.False);
            Assert.That(kit.Find("Exploration/Bearing").gameObject.activeSelf, Is.False);
            Assert.That(kit.Find("Injury").gameObject.activeSelf, Is.False);
        }

        [Test]
        public void TheCompass_TellsOthersWhereItsDirectionsAre()
        {
            var kit = Bind(out _).Root;
            var strip = CompassStrip.Current;
            Assert.That(strip, Is.Not.Null);
            Assert.That(strip.Area.parent, Is.SameAs(kit.Find("Exploration/Bearing")), "hidden together with the compass");
            Assert.That(strip.UnitsPerDegree, Is.EqualTo(64f / 15f).Within(0.001f), "a mark every 15 degrees, 64 units apart");
            Assert.That(strip.HalfWidth, Is.EqualTo(275f));
            Assert.That(strip.Area.anchoredPosition, Is.EqualTo(new Vector2(0f, -16f)), "the lower edge of the strip");
        }

        // ---- vitals ----

        [Test]
        public void Vitals_ShowHealthAndStamina()
        {
            var view = Bind(out var kit).View;
            view.SetHealth(7550, 10000);
            view.SetStamina(6200, 10000);
            Assert.That(Image(kit, "Exploration/Vitals/Health/Fill").fillAmount, Is.EqualTo(0.755f).Within(1e-4f));
            Assert.That(TextAt(kit, "Exploration/Vitals/HealthValue"), Is.EqualTo("76"), "whole HP, rounded up");
            Assert.That(Image(kit, "Exploration/Vitals/Stamina/Fill").fillAmount, Is.EqualTo(0.62f).Within(1e-4f));

            view.SetHealth(0, 10000);
            view.SetStamina(0, 0);
            Assert.That(Image(kit, "Exploration/Vitals/Health/Fill").fillAmount, Is.EqualTo(0f));
            Assert.That(TextAt(kit, "Exploration/Vitals/HealthValue"), Is.EqualTo("0"));
            Assert.That(Image(kit, "Exploration/Vitals/Stamina/Fill").fillAmount, Is.EqualTo(0f));
        }

        [Test]
        public void Needs_ShowFoodWaterAndBleeding()
        {
            var view = Bind(out var kit).View;
            Assert.That(view.HasNeeds);
            Assert.That(FieldKitView.Active, Is.SameAs(view), "the survival part finds the kit");
            var hunger = kit.Find("Exploration/Vitals/Hunger").gameObject;
            var thirst = kit.Find("Exploration/Vitals/Thirst").gameObject;
            var bleeding = kit.Find("Exploration/Vitals/Bleeding").gameObject;
            var foodIcon = Image(kit, "Exploration/Vitals/Hunger/Icon");
            var artColour = foodIcon.color;

            view.SetNeeds(true, 650, 1000, false, false, false);
            Assert.That((hunger.activeSelf, thirst.activeSelf, bleeding.activeSelf), Is.EqualTo((true, true, false)));
            Assert.That(Image(kit, "Exploration/Vitals/Hunger/Gauge/Fill").fillAmount, Is.EqualTo(0.65f).Within(1e-4f));
            Assert.That(Image(kit, "Exploration/Vitals/Thirst/Gauge/Fill").fillAmount, Is.EqualTo(1f));

            view.SetNeeds(true, 0, 2000, true, true, false);
            Assert.That(bleeding.activeSelf);
            Assert.That(TextAt(kit, "Exploration/Vitals/Bleeding/Name"), Is.EqualTo(FieldKitView.BleedingWord));
            Assert.That(Image(kit, "Exploration/Vitals/Hunger/Gauge/Fill").fillAmount, Is.EqualTo(0f));
            Assert.That(Image(kit, "Exploration/Vitals/Thirst/Gauge/Fill").fillAmount, Is.EqualTo(1f), "never past full");
            Assert.That(foodIcon.color, Is.Not.EqualTo(artColour), "empty food is marked");

            view.SetNeeds(true, 10, 500, false, false, false);
            Assert.That(foodIcon.color, Is.EqualTo(artColour), "the art's colour comes back");
            Assert.That(bleeding.activeSelf, Is.False);

            view.SetNeeds(false, 10, 500, true, false, false);
            Assert.That((hunger.activeSelf, thirst.activeSelf, bleeding.activeSelf), Is.EqualTo((false, false, false)), "dead or not told");
        }

        [Test]
        public void AnOlderCopyWithoutNeeds_StillBinds()
        {
            var parent = (RectTransform)Track(new GameObject("canvas", typeof(RectTransform))).transform;
            var view = FieldKitView.TryCreate(Registry((HudSkinIds.FieldKit, FakeKit(false))), parent, WeaponName, _ => _icon);
            Assert.That(view, Is.Not.Null);
            Assert.That(view.HasNeeds, Is.False);
            view.SetNeeds(true, 500, 500, true, true, true); // nothing to show it on, and no error
        }

        [Test]
        public void TheSetupTool_ClearsOnlyThePicturesOfItems()
        {
            var kit = FakeKit().transform;
            Assert.That(LocalHudSetup.IsItemPicture(kit.Find("Exploration/QuickSlots/Slot 1/Icon")));
            Assert.That(LocalHudSetup.IsItemPicture(kit.Find("Exploration/Equipped/Icon")));
            Assert.That(LocalHudSetup.IsItemPicture(kit.Find("Exploration/Vitals/Hunger/Icon")), Is.False);
            Assert.That(LocalHudSetup.IsItemPicture(kit.Find("Exploration/Vitals/Bleeding/Icon")), Is.False);
        }

        // ---- weapons ----

        [Test]
        public void EquippedWeapon_ShowsNameMagazineReserveModeAndReload()
        {
            var view = Bind(out var kit).View;
            const string panel = "Exploration/Equipped/";
            var loadout = Loadout();
            var state = new WeaponState { Slot = 0, Magazine = 30, Mode = FireMode.Auto };
            view.SetWeapons(state, loadout);
            Assert.That(TextAt(kit, panel + "Name"), Is.EqualTo("CARBINE"));
            Assert.That(TextAt(kit, panel + "Amount"), Is.EqualTo("30"));
            Assert.That(TextAt(kit, panel + "Reserve"), Is.EqualTo("/ 120"));
            Assert.That(TextAt(kit, panel + "Hint"), Is.EqualTo("AUTO"));
            Assert.That(Image(kit, panel + "Capacity/Fill").fillAmount, Is.EqualTo(1f));
            Assert.That(Image(kit, panel + "Icon").enabled, Is.True);
            Assert.That(Image(kit, panel + "Icon").sprite, Is.SameAs(_icon));
            var normal = kit.Find(panel + "Amount").GetComponent<Text>().color;

            state.Magazine = 3;
            state.Mode = FireMode.Semi;
            view.SetWeapons(state, loadout);
            Assert.That(TextAt(kit, panel + "Amount"), Is.EqualTo("3"));
            Assert.That(TextAt(kit, panel + "Hint"), Is.EqualTo("SEMI"));
            Assert.That(Image(kit, panel + "Capacity/Fill").fillAmount, Is.EqualTo(0.1f).Within(1e-4f));
            Assert.That(kit.Find(panel + "Amount").GetComponent<Text>().color, Is.Not.EqualTo(normal), "low magazine");

            state.Phase = WeaponPhase.Reloading;
            view.SetWeapons(state, loadout);
            Assert.That(TextAt(kit, panel + "Hint"), Is.EqualTo("RELOADING"));
            state.Phase = WeaponPhase.Ready;
            view.SetWeapons(state, loadout);
            Assert.That(TextAt(kit, panel + "Hint"), Is.EqualTo("SEMI"));

            // Melee: no ammo, no bar.
            view.SetWeapons(new WeaponState { Slot = 3 }, loadout);
            Assert.That(TextAt(kit, panel + "Name"), Is.EqualTo("FIRE AXE"));
            Assert.That(TextAt(kit, panel + "Amount"), Is.Empty);
            Assert.That(TextAt(kit, panel + "Reserve"), Is.Empty);
            Assert.That(TextAt(kit, panel + "Hint"), Is.EqualTo("MELEE"));
            Assert.That(kit.Find(panel + "Capacity").gameObject.activeSelf, Is.False);

            view.SetWeapons(new WeaponState { Slot = 0, Magazine = 3 }, loadout);
            Assert.That(kit.Find(panel + "Capacity").gameObject.activeSelf, Is.True, "back on a gun");
            Assert.That(TextAt(kit, panel + "Amount"), Is.EqualTo("3"));
        }

        [Test]
        public void Slots_ShowTheLoadoutAndFollowTheSelection()
        {
            var view = Bind(out var kit).View;
            var loadout = Loadout();
            view.SetWeapons(new WeaponState { Slot = 0, Magazine = 17 }, loadout);
            Assert.That(SlotText(kit, 1, "Stack"), Is.EqualTo("17"), "the active magazine is the predicted state's");
            Assert.That(SlotText(kit, 1, "Key"), Is.EqualTo("1"));
            Assert.That(Image(kit, "Exploration/QuickSlots/Slot 1/Icon").sprite, Is.SameAs(_icon));
            Assert.That(SlotText(kit, 1, "Label"), Is.Empty);

            // Slot 2 is empty; slot 3's weapon has no icon mapped: its class is written instead; melee has no count.
            Assert.That(Image(kit, "Exploration/QuickSlots/Slot 2/Icon").enabled, Is.False);
            Assert.That(SlotText(kit, 2, "Stack"), Is.Empty);
            Assert.That(SlotText(kit, 2, "Label"), Is.Empty);
            Assert.That(Image(kit, "Exploration/QuickSlots/Slot 3/Icon").enabled, Is.False);
            Assert.That(SlotText(kit, 3, "Label"), Is.EqualTo("PISTOL"));
            Assert.That(SlotText(kit, 3, "Stack"), Is.EqualTo("12"), "a holstered magazine is the loadout's");
            Assert.That(SlotText(kit, 4, "Stack"), Is.Empty);
            AssertSelected(kit, 1);

            view.SetWeapons(new WeaponState { Slot = 2, Magazine = 12 }, loadout);
            AssertSelected(kit, 3);

            // The four slots are centred although the art has five.
            var centre = kit.Find("Exploration/QuickSlots").GetComponent<RectTransform>().anchoredPosition.x +
                         Enumerable.Range(1, 4).Average(i =>
                             kit.Find("Exploration/QuickSlots/Slot " + i).GetComponent<RectTransform>().anchoredPosition.x);
            Assert.That(centre, Is.EqualTo(0f).Within(1e-3f));
        }

        [Test]
        public void AShot_AllocatesNothing()
        {
            var hud = BuildHud(Registry((HudSkinIds.FieldKit, FakeKit())));
            var view = FieldKitView.TryCreate(Registry((HudSkinIds.FieldKit, FakeKit())), (RectTransform)hud.transform,
                WeaponName, _ => _icon);
            view.SetVisible(true, true, true);
            var loadout = Loadout();
            void Spray()
            {
                for (var magazine = 30; magazine >= 0; magazine--)
                {
                    loadout.SetReserve(0, 120 - magazine);
                    view.SetWeapons(new WeaponState { Slot = 0, Magazine = (byte)magazine, Mode = FireMode.Auto }, loadout);
                    view.SetHealth(10000 - magazine * 100, 10000);
                    view.SetStamina(magazine * 300, 10000);
                    view.SetHeading(magazine * 5f);
                    view.SetInjury(magazine / 30f);
                    view.SetNeeds(true, magazine * 30, 1000 - magazine * 30, true, magazine == 0, magazine == 30);
                }
            }

            Spray(); // Unity's own UI rebuild queues grow once
            Assert.That(Spray, ConstraintExtensions.AllocatingGCMemory(Is.Not));
        }

        // ---- compass ----

        [TestCase(0f, 0, 0f)]
        [TestCase(7f, 0, 7f)]
        [TestCase(8f, 1, -7f)]
        [TestCase(90f, 6, 0f)]
        [TestCase(359f, 0, -1f)]
        [TestCase(-90f, 18, 0f)]
        [TestCase(725f, 0, 5f)]
        public void Compass_SplitsTheHeading(float yaw, int mark, float offset)
        {
            CompassMath.Split(yaw, out var m, out var o);
            Assert.That(m, Is.EqualTo(mark));
            Assert.That(o, Is.EqualTo(offset).Within(1e-3f));
        }

        [Test]
        public void Compass_NeedleAlwaysPointsAtTheHeading()
        {
            var view = Bind(out var kit).View;
            var strip = kit.Find("Exploration/Bearing/Window/Strip").GetComponent<RectTransform>();
            Assert.That(strip.parent.GetComponent<RectMask2D>(), Is.Not.Null);
            Assert.That(kit.Find("Exploration/Bearing/Needle"), Is.Not.Null, "the needle does not scroll");
            Assert.That(CompassMath.Label(0), Is.EqualTo("N"));
            Assert.That(CompassMath.Label(6), Is.EqualTo("E"));
            Assert.That(CompassMath.Label(12), Is.EqualTo("S"));
            Assert.That(CompassMath.Label(-6), Is.EqualTo("W"));

            var pixelsPerDegree = 16f / CompassMath.DegreesPerTick;
            foreach (var yaw in new[] { 0f, 3f, 7.4f, 7.6f, 44f, 90f, 181f, 275f, 352f, 359.9f })
            {
                view.SetHeading(yaw);
                foreach (var mark in strip.GetComponentsInChildren<Text>(true))
                {
                    var index = Enumerable.Range(0, CompassMath.Marks).First(i => CompassMath.Label(i) == mark.text);
                    var x = mark.rectTransform.anchoredPosition.x + strip.anchoredPosition.x;
                    var expected = Mathf.DeltaAngle(yaw, index * CompassMath.DegreesPerMark) * pixelsPerDegree;
                    Assert.That(x, Is.EqualTo(expected).Within(0.1f), $"'{mark.text}' at yaw {yaw}");
                }

                // The strip covers the whole window at every heading.
                var ticks = strip.Cast<Transform>().Where(t => t.name.StartsWith("Tick")).Select(t => ((RectTransform)t).anchoredPosition.x).ToArray();
                Assert.That(ticks.Length, Is.EqualTo(CompassMath.TicksPerSide * 2 + 1));
                Assert.That(ticks.Min() + strip.anchoredPosition.x, Is.LessThan(-275f), $"yaw {yaw}");
                Assert.That(ticks.Max() + strip.anchoredPosition.x, Is.GreaterThan(275f), $"yaw {yaw}");
            }
        }

        [Test]
        public void Compass_TicksKeepTheArtsPattern()
        {
            Bind(out var kit);
            var strip = kit.Find("Exploration/Bearing/Window/Strip");
            for (var i = -CompassMath.TicksPerSide; i <= CompassMath.TicksPerSide; i++)
            {
                var tick = (RectTransform)strip.Find("Tick " + i);
                var pattern = Mathf.Abs(i) % 4 == 0 ? 15f : Mathf.Abs(i) % 2 == 0 ? 9f : 5f;
                Assert.That(tick.sizeDelta.y, Is.EqualTo(pattern), tick.name);
                Assert.That(tick.anchoredPosition.y, Is.EqualTo(((RectTransform)strip.Find("Tick " + (i % 4 == 0 ? 4 : Mathf.Abs(i) % 4)))
                    .anchoredPosition.y), tick.name);
            }
        }

        // ---- injury flash ----

        [Test]
        public void InjuryFlash_IsStrongerForBiggerHitsAndFadesOut()
        {
            var flash = default(InjuryFlash);
            Assert.That(flash.Alpha(0f), Is.EqualTo(0f));
            flash.Trigger(0, 10000, 1f);
            Assert.That(flash.Alpha(1f), Is.EqualTo(0f), "no damage, no flash");

            flash.Trigger(4000, 10000, 1f);
            Assert.That(flash.Alpha(1f), Is.EqualTo(1f));
            flash.Trigger(100, 10000, 1.1f);
            Assert.That(flash.Alpha(1.1f), Is.EqualTo(1f), "a scratch does not dim a showing flash");
            Assert.That(flash.Alpha(1.1f + InjuryFlash.Seconds), Is.EqualTo(0f));

            flash.Trigger(100, 10000, 10f);
            Assert.That(flash.Alpha(10f), Is.InRange(InjuryFlash.MinStrength, 0.5f), "a scratch alone is faint");
            Assert.That(flash.Alpha(10f + InjuryFlash.Seconds * 0.7f), Is.LessThan(flash.Alpha(10f)));
        }

        [Test]
        public void InjuryLayer_ShowsOnlyWhileFlashing()
        {
            var view = Bind(out var kit).View;
            var injury = kit.Find("Injury").gameObject;
            view.SetInjury(0.6f);
            Assert.That(injury.activeSelf, Is.True);
            Assert.That(injury.GetComponent<CanvasGroup>().alpha, Is.EqualTo(0.6f));
            Assert.That(injury.GetComponent<CanvasGroup>().blocksRaycasts, Is.False);
            Assert.That(injury.GetComponentInChildren<RawImage>(true).enabled, Is.False, "no texture: no white square");
            view.SetInjury(0f);
            Assert.That(injury.activeSelf, Is.False);
        }

        // ---- narrow windows ----

        [Test]
        public void NarrowCanvas_ScalesTheWholeLayoutDown()
        {
            Assert.That(HudMath.FieldKitScale(1920f), Is.EqualTo(1f));
            Assert.That(HudMath.FieldKitScale(2580f), Is.EqualTo(1f), "ultrawide: the corners move out, the size stays");
            Assert.That(HudMath.FieldKitScale(1440f), Is.EqualTo(0.75f));
            Assert.That(HudMath.FieldKitScale(0f), Is.EqualTo(1f), "no size yet");

            var view = Bind(out var kit).View;
            ((RectTransform)kit.parent).sizeDelta = new Vector2(1440f, 1080f);
            view.Fit(new Vector2(1440f, 1080f));
            var rect = ((RectTransform)kit).rect;
            Assert.That(rect.width, Is.EqualTo(1920f).Within(0.01f));
            Assert.That(rect.width * kit.localScale.x, Is.EqualTo(1440f).Within(0.01f), "still covers the canvas");
            Assert.That(rect.height * kit.localScale.y, Is.EqualTo(1080f).Within(0.01f));
        }

        // ---- the real art, on the owner's PC ----

        [Test]
        public void TheLocalArt_BindsAndShowsNoExampleValues()
        {
            var local = AssetRegistry.LocalOverride;
            if (local == null || !local.TryGet(HudSkinIds.FieldKit, out _))
            {
                Assert.Ignore("No Field Kit art mapped on this machine (clean clone or CI).");
            }

            var hud = BuildHud(local);
            var kit = hud.transform.Find("FieldKit");
            Assert.That(kit, Is.Not.Null, "the mapped art does not fit: run Tools > Setup > Add Field Kit HUD To Local Registry");
            AssertShared(hud);
            AssertNoExampleText(kit);
            var name = kit.Find("Exploration/Equipped/Name").GetComponent<Text>();
            Assert.That(name.rectTransform.rect.height,
                Is.GreaterThanOrEqualTo(name.font.lineHeight * name.resizeTextMaxSize / (float)name.font.fontSize),
                "a box lower than one line shrinks every weapon name");
            foreach (var (iconId, _) in LocalHudSetup.WeaponIcons.Concat(LocalHudSetup.ItemIcons))
            {
                Assert.That(local.TryGet(iconId, out var entry) && entry.Prefab != null && entry.Prefab.GetComponent<Image>().sprite != null,
                    Is.True, iconId);
            }
        }

        [Test]
        public void EveryItemIcon_HasItsOwnPicture()
        {
            // The quick keys and the inventory show only the picture: two items with one would look the same (ADR 023 D13).
            Assert.That(LocalHudSetup.WeaponIcons.Concat(LocalHudSetup.ItemIcons).Select(i => i.Sprite), Is.Unique);
        }

        [Test]
        public void EveryStarterWeaponsIconId_IsInTheSetupToolsTable_AndOthersShareOneOrHaveTheirOwn()
        {
            var ids = LocalHudSetup.WeaponIcons.Select(i => i.IconId).ToArray();
            Assert.That(ids, Is.Unique);
            var weapons = UnityEditor.AssetDatabase.FindAssets("t:WeaponDefinition", new[] { "Assets/Game/Content/Weapons" })
                .Select(g => UnityEditor.AssetDatabase.LoadAssetAtPath<Game.Weapons.WeaponDefinition>(UnityEditor.AssetDatabase.GUIDToAssetPath(g))).ToArray();
            // Those of the owner's weapons are made from their models on the owner's PC; a copy may share one.
            var made = weapons.Where(w => !WeaponVisualsGenerator.IsStarter(w.Id)).Select(WeaponModelSetup.OwnIconId).ToArray();
            foreach (var weapon in weapons)
            {
                Assert.That(WeaponVisualsGenerator.IsStarter(weapon.Id) ? ids : ids.Concat(made), Does.Contain(weapon.IconId), weapon.Id);
            }
        }

        // ---- fixtures ----

        private static string WeaponName(int index) => index switch { 0 => "Carbine", 1 => "Light pistol", 2 => "Fire axe", _ => null };

        private static WeaponLoadout Loadout()
        {
            var rifle = WeaponSettings.TestRifle;
            rifle.MagazineSize = 30;
            var pistol = WeaponSettings.TestRifle;
            pistol.Class = WeaponClass.Pistol;
            var axe = WeaponSettings.TestRifle;
            axe.Class = WeaponClass.Melee;
            return new WeaponLoadout
            {
                Primary = WeaponSlotLoadout.Of(rifle, 30, 120, 0, 0),
                Sidearm = WeaponSlotLoadout.Of(pistol, 12, 60, 1, 1),
                Melee = WeaponSlotLoadout.Of(axe, 0, 0, -1, 2),
            };
        }

        private (FieldKitView View, Transform Root) Bind(out Transform kit)
        {
            var parent = (RectTransform)Track(new GameObject("canvas", typeof(RectTransform))).transform;
            var view = FieldKitView.TryCreate(Registry((HudSkinIds.FieldKit, FakeKit())), parent, WeaponName,
                index => index == 1 ? null : _icon);
            Assert.That(view, Is.Not.Null);
            kit = parent.Find("FieldKit");
            return (view, kit);
        }

        private GameHud BuildHud(AssetRegistry skins)
        {
            var hud = Track(new GameObject("GameHud")).AddComponent<GameHud>();
            hud.Build(skins);
            return hud;
        }

        private static void AssertShared(GameHud hud)
        {
            Assert.That(hud.GetComponentsInChildren<Canvas>(true).Length, Is.EqualTo(1), "one canvas");
            Assert.That(hud.GetComponentsInChildren<CanvasScaler>(true).Length, Is.EqualTo(1));
            Assert.That(hud.GetComponentsInChildren<GraphicRaycaster>(true), Is.Empty);
            Assert.That(hud.GetComponentsInChildren<Selectable>(true), Is.Empty);
            Assert.That(hud.GetComponentsInChildren<Graphic>(true).Any(g => g.raycastTarget), Is.False);
            foreach (var name in new[] { "Reticle", "BlockedMarker", "HitMarker", "KillFeed", "Damage0", "Damage3", "DeathScreen" })
            {
                Assert.That(hud.transform.Find(name), Is.Not.Null, name);
            }
        }

        private static void AssertNoExampleText(Transform kit)
        {
            foreach (var text in kit.GetComponentsInChildren<Text>(true))
            {
                Assert.That(ExampleTexts, Does.Not.Contain(text.text), text.name);
            }
        }

        private static void AssertSelected(Transform kit, int selected)
        {
            for (var i = 1; i <= FieldKitView.SlotCount; i++)
            {
                var slot = kit.Find("Exploration/QuickSlots/Slot " + i);
                Assert.That(slot.Find("Selected").gameObject.activeSelf, Is.EqualTo(i == selected), slot.name);
                Assert.That(slot.Find("Plate").GetComponent<Image>().color, Is.EqualTo(i == selected ? Color.yellow : Color.grey), slot.name);
                Assert.That(slot.Find("Recess").GetComponent<Image>().color, Is.EqualTo(i == selected ? Color.red : Color.black), slot.name);
            }
        }

        private static Image Image(Transform kit, string path) => kit.Find(path).GetComponent<Image>();

        private static string TextAt(Transform kit, string path) => kit.Find(path).GetComponent<Text>().text;

        private static string SlotText(Transform kit, int slot, string part) => TextAt(kit, $"Exploration/QuickSlots/Slot {slot}/{part}");

        private AssetRegistry Registry(params (string Id, GameObject Prefab)[] entries)
        {
            var registry = ScriptableObject.CreateInstance<AssetRegistry>();
            _created.Add(registry);
            foreach (var (id, prefab) in entries)
            {
                registry.Set(new AssetRegistry.Entry { Id = id, Prefab = prefab, Scale = 1f });
            }

            return registry;
        }

        private GameObject Track(GameObject go)
        {
            _created.Add(go);
            return go;
        }

        /// <summary>A stand-in for the art: the same child names and example values, plain images.</summary>
        private GameObject FakeKit(bool needs = true)
        {
            var kit = Track(new GameObject("HUD_FieldKit", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster)));
            var injury = Node(kit, "Injury");
            injury.AddComponent<CanvasGroup>();
            Node(injury, "Left").AddComponent<RawImage>();
            injury.SetActive(false);
            Label(Node(kit, "Inventory"), "Title", "KIT");

            var exploration = Node(kit, "Exploration");
            Label(Node(exploration, "Location"), "Zone", "NORTH QUAY");
            Label(Node(exploration, "Interact"), "Verb", "SEARCH");
            Node(exploration, "New example");

            var bearing = Node(exploration, "Bearing");
            Picture(bearing, "Shade", Color.black, 0f, 16f, 550f, 64f);
            Picture(bearing, "Flag backing", Color.black);
            Label(Node(bearing, "Waypoint"), "Distance", "248 m");
            Picture(bearing, "Needle", Color.yellow);
            for (var i = -16; i <= 16; i++)
            {
                var height = i % 4 == 0 ? 15f : i % 2 == 0 ? 9f : 5f;
                Picture(bearing, "Tick " + i, i == 0 ? Color.yellow : Color.white, i * 16f, height / 2f - 7f, 1f, height);
                if (i % 4 == 0)
                {
                    Label(bearing, "Mark " + i, "300", i * 16f, 22f);
                }
            }

            var vitals = Node(exploration, "Vitals");
            Picture(Picture(vitals, "Health", Color.black), "Fill", Color.red).GetComponent<Image>().type = UnityEngine.UI.Image.Type.Filled;
            Picture(Picture(vitals, "Stamina", Color.black), "Fill", Color.red).GetComponent<Image>().type = UnityEngine.UI.Image.Type.Filled;
            Label(vitals, "HealthValue", "76");
            if (needs)
            {
                foreach (var (name, colour) in new[] { ("Hunger", new Color(1f, 0.741f, 0.349f)), ("Thirst", new Color(0.498f, 0.867f, 0.831f)) })
                {
                    var need = Node(vitals, name);
                    Picture(need, "Icon", colour);
                    Picture(Picture(need, "Gauge", Color.black), "Fill", colour).GetComponent<Image>().type = UnityEngine.UI.Image.Type.Filled;
                }

                var bleeding = Node(vitals, "Bleeding");
                Picture(bleeding, "Warning", Color.red);
                Picture(bleeding, "Icon", Color.red);
                Label(bleeding, "Name", "BLEEDING");
                bleeding.SetActive(false);
            }

            var slots = Node(exploration, "QuickSlots");
            for (var i = 1; i <= 5; i++)
            {
                var slot = Node(slots, "Slot " + i);
                ((RectTransform)slot.transform).anchoredPosition = new Vector2((i - 3) * 101f, 0f);
                var selected = i == 2;
                Picture(slot, "Plate", selected ? Color.yellow : Color.grey).AddComponent<Button>();
                Picture(slot, "Recess", selected ? Color.red : Color.black);
                Picture(slot, "Icon", Color.white).GetComponent<Image>().sprite = _icon;
                Label(slot, "Stack", "6");
                Label(slot, "Key", i.ToString());
                Picture(slot, "Selected", Color.yellow).SetActive(selected);
            }

            var equipped = Node(exploration, "Equipped");
            Picture(equipped, "Stripe", Color.cyan);
            Picture(equipped, "Icon", Color.white).GetComponent<Image>().sprite = _icon;
            Label(equipped, "Name", "CANTEEN");
            Label(equipped, "Amount", "0.7 L");
            Picture(Picture(equipped, "Capacity", Color.black), "Fill", Color.cyan).GetComponent<Image>().type = UnityEngine.UI.Image.Type.Filled;
            Label(equipped, "Hint", "HOLD TO DRINK");
            Assert.That(FieldKitView.Problem(kit.transform), Is.Null);
            return kit;
        }

        private static GameObject Node(GameObject parent, string name)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent.transform, false);
            return go;
        }

        private static GameObject Picture(GameObject parent, string name, Color colour, float x = 0f, float y = 0f, float width = 10f, float height = 10f)
        {
            var go = Node(parent, name);
            go.AddComponent<Image>().color = colour;
            ((RectTransform)go.transform).anchoredPosition = new Vector2(x, y);
            ((RectTransform)go.transform).sizeDelta = new Vector2(width, height);
            return go;
        }

        private static void Label(GameObject parent, string name, string value, float x = 0f, float y = 0f)
        {
            var go = Node(parent, name);
            go.AddComponent<Text>().text = value;
            ((RectTransform)go.transform).anchoredPosition = new Vector2(x, y);
        }
    }
}
