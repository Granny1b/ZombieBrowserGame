using System.Collections.Generic;
using System.Linq;
using Game.Zombies;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.Zombies
{
    /// <summary>Changing the mesh level of a body never changes anything else about it (ADR 026). Bodies built in code, no bought art.</summary>
    public sealed class ZombieDetailTests
    {
        private const int Whole = ZombieAnatomy.Count;
        private readonly List<Object> _made = new List<Object>();
        private ModularZombie _body;
        private SkinnedMeshRenderer[] _skins;
        private ZombieMeshBank _bank;
        private int _said;

        /// <summary>Each level, style and part has its own number of vertices, so a wrong mesh is always noticed.</summary>
        private static int Vertices(int level, int style, int slot) => 3 + slot + ZombieMeshBank.Slots * (style + ZombieAnatomy.Styles * level);

        private Mesh Make(int level, int style, int slot)
        {
            var n = Vertices(level, style, slot);
            var mesh = new Mesh { name = $"level {level} style {style} slot {slot}" };
            mesh.vertices = Enumerable.Range(0, n).Select(i => new Vector3(i % 3, i % 5, i % 7) * 0.1f).ToArray();
            mesh.triangles = new[] { 0, 1, 2 };
            mesh.boneWeights = Enumerable.Repeat(new BoneWeight { weight0 = 1f }, n).ToArray();
            mesh.bindposes = new[] { Matrix4x4.identity };
            _made.Add(mesh);
            return mesh;
        }

        [SetUp]
        public void SetUp()
        {
            var root = new GameObject("body", typeof(Animator));
            _made.Add(root);
            _skins = new SkinnedMeshRenderer[ZombieMeshBank.Slots];
            for (var i = 0; i < _skins.Length; i++)
            {
                _skins[i] = new GameObject($"slot {i}").AddComponent<SkinnedMeshRenderer>();
                _skins[i].transform.SetParent(root.transform, false);
                _skins[i].bones = new[] { root.transform };
            }

            Mesh[] Styles(int level, int slot) => Enumerable.Range(0, ZombieAnatomy.Styles).Select(s => Make(level, s, slot)).ToArray();
            _body = root.AddComponent<ModularZombie>();
            _body.Configure(Enumerable.Range(0, Whole).Select(i => new ModularZombie.Slot { skin = _skins[i], variants = Styles(0, i) }).ToArray(),
                _skins[Whole], Styles(0, Whole), null);
            var lighter = new Mesh[ZombieMeshBank.Levels * ZombieAnatomy.Styles * ZombieMeshBank.Slots];
            for (var level = 1; level <= ZombieMeshBank.Levels; level++)
            for (var style = 0; style < ZombieAnatomy.Styles; style++)
            for (var slot = 0; slot <= Whole; slot++)
                lighter[ZombieMeshBank.Index(level, style, slot)] = Make(level, style, slot);
            _bank = ScriptableObject.CreateInstance<ZombieMeshBank>();
            _bank.Configure(lighter, new ZombieMeshBank.Gear[0]);
            _made.Add(_bank);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var copy in Copies()) Object.DestroyImmediate(copy.GetComponent<MeshFilter>().sharedMesh);
            foreach (var made in _made) if (made) Object.DestroyImmediate(made);
            _made.Clear();
        }

        private MeshRenderer[] Copies() => _body.GetComponentsInChildren<MeshRenderer>(true);

        private void Check(int level, uint look, LimbLoss loss, string when)
        {
            var whole = loss == LimbLoss.None && look == ZombieAnatomy.Preset(ZombieAnatomy.Style(look, ZombiePart.Torso));
            for (var i = 0; i <= Whole; i++)
            {
                var part = (ZombiePart)i;
                var shown = i == Whole ? whole : !whole && !ZombieAnatomy.Missing(loss, part);
                var style = (int)ZombieAnatomy.Style(look, i == Whole ? ZombiePart.Torso : part);
                var copy = _skins[i].GetComponentInChildren<MeshRenderer>(true);
                Assert.That(_skins[i].enabled, Is.EqualTo(shown && !_body.Frozen), $"{when}: skin {i}");
                Assert.That(copy != null && copy.enabled, Is.EqualTo(shown && _body.Frozen), $"{when}: copy {i}");
                Assert.That(_skins[i].sharedMesh.vertexCount, Is.EqualTo(Vertices(level, style, i)), $"{when}: mesh {i}");
                if (shown && _body.Frozen)
                    Assert.That(copy.GetComponent<MeshFilter>().sharedMesh.vertexCount, Is.EqualTo(Vertices(level, style, i)), $"{when}: baked mesh {i}");
            }

            Assert.That(_body.Loss, Is.EqualTo(ZombieAnatomy.Normalize(loss)), when);
            Assert.That(_body.Appearance, Is.EqualTo(look), when);
        }

        private void Listen()
        {
            _said = 0;
            _body.AnatomyChanged += _ => _said++;
            _body.PartSevered += _ => _said++;
            _body.PresentationReset += () => _said++;
        }

        [Test]
        public void EveryLevel_KeepsTheLostLimbs_TheLook_AndSaysNothing(
            [Values(LimbLoss.None, LimbLoss.UpperArmR, LimbLoss.ThighL | LimbLoss.HandR, LimbLoss.Head)] LimbLoss loss,
            [Values(0x05555555u, 0x0fffffffu, 0x0D8724E9u & 0x0fffffffu)] uint look, [Values] bool frozen, [Values] bool dead)
        {
            _body.Restore(look, loss, dead);
            if (frozen) _body.SetFrozen(true);
            Listen();
            foreach (var level in new[] { 2, 3, 0, 1, 1, 0 })
            {
                _body.SetDetail(_bank, level);
                if (frozen) _body.Rebake();
                Check(level, look, loss, $"level {level}");
                Assert.That(_body.IsDead, Is.EqualTo(dead || loss == LimbLoss.Head));
            }

            Assert.That(_said, Is.EqualTo(0), "a change of the mesh is not an event");
        }

        [Test]
        public void ABodyThatIsUsedAgainWithAnotherLook_HasNoOldMesh([Values(0, 1, 3)] int level)
        {
            _body.Restore(ZombieAnatomy.Preset(ZombieStyle.Cinder), LimbLoss.UpperArmL);
            _body.SetDetail(_bank, 2);
            _body.SetDetail(_bank, level);
            var mixed = ZombieAnatomy.WithStyle(ZombieAnatomy.Preset(ZombieStyle.Static), ZombiePart.Head, ZombieStyle.Breakwater);
            _body.Restore(mixed, LimbLoss.None);
            Check(level, mixed, LimbLoss.None, "a mixed look");
            _body.Restore(ZombieAnatomy.Preset(ZombieStyle.Triage), LimbLoss.None);
            Check(level, ZombieAnatomy.Preset(ZombieStyle.Triage), LimbLoss.None, "whole again");
        }

        [Test]
        public void ALateJoinersSnapshot_KeepsTheLevel()
        {
            _body.Restore(0u, LimbLoss.None);
            _body.SetDetail(_bank, 3);
            Assert.That(_body.ApplySnapshot(1, 0x0AAAAAAAu, LimbLoss.ShinL, false, true, false), Is.True);
            Check(3, 0x0AAAAAAAu, LimbLoss.ShinL, "snapshot");
            Assert.That(_body.NeedsCrawl, Is.True);
        }

        [Test]
        public void ACutOnABakedBody_ShowsAtOnce_WithTheMeshesOfItsLevel()
        {
            _body.Restore(0x05555555u, LimbLoss.None);
            _body.SetDetail(_bank, 2);
            _body.SetFrozen(true);
            Check(2, 0x05555555u, LimbLoss.None, "whole");
            Assert.That(_body.Sever(ZombiePart.ForearmL, debris: false), Is.True);
            Check(2, 0x05555555u, LimbLoss.ForearmL, "cut");
            _body.SetFrozen(false);
            _body.SetDetail(_bank, 0);
            Check(0, 0x05555555u, LimbLoss.ForearmL, "near again");
        }

        [Test]
        public void WithoutLighterMeshes_TheOriginalStays()
        {
            var empty = ScriptableObject.CreateInstance<ZombieMeshBank>();
            _made.Add(empty);
            _body.Restore(0x05555555u, LimbLoss.None);
            _body.SetDetail(empty, 3);
            Check(0, 0x05555555u, LimbLoss.None, "an empty bank");
            _body.SetDetail(null, 3);
            Check(0, 0x05555555u, LimbLoss.None, "no bank");
        }

        [Test]
        public void TheGear_ChangesItsMesh_ButNeverWhetherTheHelmetIsWorn()
        {
            var helmet = new GameObject(ZombieArmorLook.HelmetName, typeof(MeshFilter), typeof(MeshRenderer));
            helmet.transform.SetParent(_body.transform, false);
            Mesh original = Make(0, 0, 0), light = Make(1, 0, 0);
            helmet.GetComponent<MeshFilter>().sharedMesh = original;
            _bank.Configure(new Mesh[0], new[] { new ZombieMeshBank.Gear { Original = original, Lighter = new[] { light, light, null } } });
            var look = new ZombieArmorLook(_body.transform);
            look.Show(false);
            foreach (var (level, mesh) in new[] { (1, light), (2, light), (3, original), (0, original) })
            {
                look.SetMeshes(_bank, level);
                Assert.That(helmet.GetComponent<MeshFilter>().sharedMesh, Is.SameAs(mesh), $"level {level}");
                Assert.That(helmet.activeSelf, Is.False);
            }

            look.Show(true);
            look.SetMeshes(_bank, 1);
            Assert.That(helmet.activeSelf, Is.True);
        }
    }
}
