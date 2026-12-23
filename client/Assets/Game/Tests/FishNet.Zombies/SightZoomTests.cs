using System;
using System.Linq;
using Game.Net.Combat;
using Game.Weapons;
using NUnit.Framework;
using UnityEditor;
using Object = UnityEngine.Object;

namespace Game.Net.FishNet.Zombies.Tests
{
    /// <summary>How much a sight magnifies (ADR 038), also after the weapons in use were exchanged (ADR 040).</summary>
    public sealed class SightZoomTests
    {
        private WeaponCatalog _before, _build, _other;

        [SetUp]
        public void SetUp()
        {
            _before = WeaponCatalog.Active;
            _build = AssetDatabase.LoadAssetAtPath<WeaponCatalog>("Assets/Game/Content/Weapons/WeaponCatalog.asset");
            _other = Object.Instantiate(_build);
        }

        [TearDown]
        public void TearDown()
        {
            WeaponCatalog.SetActive(_before);
            Object.DestroyImmediate(_other);
        }

        [Test]
        public void ItFollowsTheCatalogInUse()
        {
            _other.Weapons = _build.Weapons.Reverse().ToArray();
            var sniper = Array.FindIndex(_build.Weapons, w => w.Id == "weapon.sniper_bolt");
            var moved = _build.Weapons.Length - 1 - sniper;
            Assert.That(sniper, Is.GreaterThanOrEqualTo(0).And.Not.EqualTo(moved));

            WeaponCatalog.SetActive(_build);
            Assert.That(SightZoom.Of(sniper, 0UL), Is.GreaterThanOrEqualTo(ScopeSight.MinZoom));
            var there = SightZoom.Of(moved, 0UL);
            WeaponCatalog.SetActive(_other);
            Assert.That(SightZoom.Of(moved, 0UL), Is.GreaterThanOrEqualTo(ScopeSight.MinZoom), "the sniper's new place");
            Assert.That(SightZoom.Of(sniper, 0UL), Is.EqualTo(there), "what stands at its old place now");
            WeaponCatalog.SetActive(_build);
            Assert.That(SightZoom.Of(sniper, 0UL), Is.GreaterThanOrEqualTo(ScopeSight.MinZoom), "and back");
        }

        [Test]
        public void ItFollowsThePartsInUse()
        {
            var parts = AttachmentCatalog.Load();
            var others = Object.Instantiate(parts);
            try
            {
                others.Standards = Array.Empty<AttachmentCatalog.Standard>();
                var sniper = Array.FindIndex(_build.Weapons, w => w.Id == "weapon.sniper_bolt");
                Assert.That(SightZoom.Of(_build, parts, sniper, 0UL), Is.GreaterThanOrEqualTo(ScopeSight.MinZoom));
                Assert.That(SightZoom.Of(_build, others, sniper, 0UL), Is.Zero);
                var scope = (ulong)(Array.FindIndex(parts.Attachments, p => p.Id == "attachment.scope_long") + 1);
                Assert.That(SightZoom.Of(_build, others, sniper, scope), Is.GreaterThanOrEqualTo(ScopeSight.MinZoom), "fitted");
            }
            finally
            {
                Object.DestroyImmediate(others);
            }
        }

        [Test]
        public void NothingToAsk_IsNoSight()
        {
            WeaponCatalog.SetActive(null);
            Assert.That(SightZoom.Of(0, 0UL), Is.Zero);
            WeaponCatalog.SetActive(_build);
            Assert.That(SightZoom.Of(-1, 0UL) + SightZoom.Of(255, 0UL), Is.Zero);
        }
    }
}
