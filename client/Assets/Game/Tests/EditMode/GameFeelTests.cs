using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.DevTools.Editor;
using Game.Net;
using Game.Net.Combat;
using Game.Player;
using Game.UI;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>Sounds, effects and the small reactions of the screen: the parts that can be checked without eyes and ears.</summary>
    public sealed class GameFeelTests
    {
        [Test]
        public void APickedSound_IsNeverTheSameTwice_AndEveryOneComesUp()
        {
            var random = new System.Random(4);
            foreach (var count in new[] { 2, 3, 5 })
            {
                var last = -1;
                var seen = new HashSet<int>();
                for (var i = 0; i < 300; i++)
                {
                    var pick = GameAudio.Pick(count, last, (float)random.NextDouble());
                    Assert.That(pick, Is.InRange(0, count - 1));
                    Assert.That(pick, Is.Not.EqualTo(last));
                    seen.Add(last = pick);
                }

                Assert.That(seen.Count, Is.EqualTo(count));
            }

            Assert.That(GameAudio.Pick(1, 0, 0.9f), Is.Zero);
            Assert.That(GameAudio.Pick(4, 2, 1f), Is.EqualTo(3));
        }

        [Test]
        public void Loudness_IsFullNear_SilentFar_AndOnlyFalls()
        {
            Assert.That(GameAudio.Loudness(2f, 3f, 30f), Is.EqualTo(1f));
            Assert.That(GameAudio.Loudness(30f, 3f, 30f), Is.Zero);
            for (var d = 0f; d < 35f; d += 0.5f)
            {
                Assert.That(GameAudio.Loudness(d + 0.5f, 3f, 30f), Is.LessThanOrEqualTo(GameAudio.Loudness(d, 3f, 30f)));
            }

            Assert.That(PlayerAudio.FarShare(20f), Is.Zero);
            Assert.That(PlayerAudio.FarShare(200f), Is.EqualTo(1f));
        }

        [Test]
        public void WithoutSounds_TheGameIsSilentAndSaysSo()
        {
            var empty = ScriptableObject.CreateInstance<SoundSet>();
            empty.Sounds.Add(new SoundSet.Sound { Id = "sfx.test" });
            Assert.That(empty.Find("sfx.test"), Is.Not.Null);
            Assert.That(empty.Find("sfx.other"), Is.Null);
            Assert.That(empty.Find(null), Is.Null);
            Object.DestroyImmediate(empty);
            GameAudio.Voice nothing = default;
            Assert.That(nothing.IsPlaying, Is.False);
            nothing.Stop();
            Assert.DoesNotThrow(() => GameAudio.Play("sfx.other", Vector3.zero).Stop());
        }

        [Test]
        public void EveryWeaponHasItsSounds_OnTheOwnersPc()
        {
            var set = AssetRegistry.Resolve(GameAudio.SetId, null)?.Data as SoundSet;
            if (set == null)
            {
                Assert.Ignore("No local sounds on this machine.");
            }

            var catalog = AssetDatabase.LoadAssetAtPath<WeaponCatalog>("Assets/Game/Content/Weapons/WeaponCatalog.asset");
            var missing = new List<string>();
            foreach (var weapon in catalog.Weapons)
            {
                var needed = WeaponSounds.Events(weapon).Where(e => !e.Optional && WeaponSounds.Applies(weapon, e.Suffix));
                missing.AddRange(needed.Select(e => PlayerAudio.SoundId(weapon, e.Suffix, id => set.Find(id) != null, catalog.FindWeapon))
                    .Where(i => set.Find(i) == null || set.Find(i).Clips.Any(c => c == null)));
            }

            missing.AddRange(new[]
            {
                "sfx.impact.flesh", "sfx.impact.head", "sfx.impact.sever", "sfx.impact.world", "sfx.hit.body", "sfx.hit.head", "sfx.hit.kill",
                "sfx.player.hurt", "sfx.player.death", "sfx.player.step", "sfx.player.step_hard", "sfx.player.jump", "sfx.player.land",
                "sfx.loot.pickup", "sfx.loot.ammo", "sfx.loot.drop", "sfx.loot.thud", "sfx.loot.open",
            }.Where(i => set.Find(i) == null));
            Assert.That(missing, Is.Empty);
        }

        [Test]
        public void TheEffectAsset_HasItsMaterials()
        {
            var feel = Resources.Load<GameFeel>(GameFeel.ResourceName);
            Assert.That(feel, Is.Not.Null);
            foreach (var material in new[] { feel.Glow, feel.Smoke, feel.Beam })
            {
                Assert.That(material, Is.Not.Null);
                Assert.That(material.shader.name, Is.EqualTo("Game/FX Sprite"));
                Assert.That(material.HasProperty("_MainTex"), Is.True);
            }
        }

        [Test]
        public void ThePostProcessing_CanBeSwitchedOffForASlowComputer()
        {
            Assert.That(GameFeel.Active.Look, Is.Not.Null);
            Assert.That(ScreenFx.SwitchedOff("https://game/?post=off", null), Is.True);
            Assert.That(ScreenFx.SwitchedOff("https://game/", new[] { "game", "-post", "off" }), Is.True);
            Assert.That(ScreenFx.SwitchedOff("https://game/", new[] { "game", "-post" }), Is.False);
            Assert.That(ScreenFx.Danger(1f), Is.Zero);
            Assert.That(ScreenFx.Danger(0.1f), Is.GreaterThan(ScreenFx.Danger(0.3f)));
        }

        [Test]
        public void TheHitMarker_SlamsInAndSettles()
        {
            var marker = default(HitMarkerState);
            marker.Trigger(new HitConfirmInfo { Region = HitboxRegion.Torso }, 10f);
            Assert.That(marker.Scale(10f), Is.EqualTo(1.75f).Within(0.01f));
            Assert.That(marker.Scale(10f + HitMarkerState.PopSeconds), Is.EqualTo(1f).Within(0.001f));
            marker.Trigger(new HitConfirmInfo { Region = HitboxRegion.Head, Killed = true }, 11f);
            Assert.That(marker.Scale(12f), Is.EqualTo(1.6f).Within(0.001f));
        }

        [Test]
        public void LowHealth_BeatsOnlyWhenNearlyDead_AndHarderTheLessIsLeft()
        {
            Assert.That(LowHealth.Alpha(1f, 3f), Is.Zero);
            Assert.That(LowHealth.Alpha(LowHealth.Below, 3f), Is.Zero);
            Assert.That(LowHealth.Alpha(0f, 3f), Is.Zero);
            float Most(float share) => Enumerable.Range(0, 300).Max(i => LowHealth.Alpha(share, i * 0.01f));
            Assert.That(Most(0.05f), Is.GreaterThan(Most(0.3f)));
            Assert.That(Most(0.05f), Is.InRange(0.2f, 1f));
        }

        [Test]
        public void AStrongerWeapon_KicksHarder()
        {
            float Of(string id)
            {
                var weapon = ScriptableObject.CreateInstance<WeaponDefinition>();
                StarterWeaponsGenerator.FillWeapon(weapon, id);
                var strength = CameraFeel.ShotStrength(new WeaponSettings { RecoilPattern = weapon.RecoilPattern });
                Object.DestroyImmediate(weapon);
                return strength;
            }

            Assert.That(Of("weapon.sniper_bolt"), Is.GreaterThan(Of("weapon.ar_battle")));
            Assert.That(Of("weapon.shotgun_pump"), Is.GreaterThan(Of("weapon.pistol_light")));
            Assert.That(PlayerAudio.Stride(7f), Is.GreaterThan(PlayerAudio.Stride(2f)));
        }
    }
}
