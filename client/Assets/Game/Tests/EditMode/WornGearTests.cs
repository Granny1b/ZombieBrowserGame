using System.Collections.Generic;
using Game.Core;
using Game.Player;
using NUnit.Framework;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>Helmet, vest, backpack, harness and holster on a body made here: no bought art needed (ADR 028).</summary>
    public sealed class WornGearTests
    {
        private const string Character = "character.test";

        private readonly List<Object> _made = new List<Object>();
        private AssetRegistry _registry;
        private WearSet _set;
        private GameObject _body;
        private Animator _animator;
        private SkinnedMeshRenderer _skin;
        private WornGear _gear;

        [SetUp]
        public void SetUp()
        {
            _body = Keep(new GameObject("Body"));
            _skin = new GameObject("Skin").AddComponent<SkinnedMeshRenderer>();
            _skin.transform.SetParent(_body.transform, false);
            _skin.sharedMesh = Keep(new Mesh { name = "Own" });
            Child(_body, "Stock pack");
            Child(_body, "Hat").gameObject.AddComponent<MeshRenderer>();
            _animator = TestHuman.Build(_body, _made);

            _set = Keep(ScriptableObject.CreateInstance<WearSet>());
            _set.FitsBody = _skin.sharedMesh;
            _set.StockPack = new[] { "Stock pack" };
            _set.StockHat = new[] { "Hat" };
            _set.Harness = Piece("Harness", "Stow_rifle");
            _set.Holster = Piece("Holster", "Stow_pistol");
            _set.Pieces = new[]
            {
                new WearSet.Piece { ItemId = "helmet.a", Prefab = Piece("Helmet"), Broken = Piece("Helmet broken"), Bone = HumanBodyBones.Head, HidesHat = true },
                new WearSet.Piece { ItemId = "armor.a", Body = Keep(new Mesh { name = "Vest" }), BrokenBody = Keep(new Mesh { name = "Vest broken" }) },
                new WearSet.Piece { ItemId = "backpack.a", Prefab = Piece("Pack", "Stow_rifle"), Bone = HumanBodyBones.UpperChest },
            };
            _registry = Keep(ScriptableObject.CreateInstance<AssetRegistry>());
            _registry.Set(new AssetRegistry.Entry { Id = WearSet.IdOf(Character), Data = _set });
            _gear = WornGear.Create(Character, _registry, _body, _animator);
            Assert.That(_gear, Is.Not.Null);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _made)
            {
                Object.DestroyImmediate(o);
            }

            _made.Clear();
        }

        [Test]
        public void WithoutAWearSet_ThereIsNoGear() =>
            Assert.That(WornGear.Create("character.other", _registry, _body, _animator), Is.Null);

        [Test]
        public void AnotherBody_GetsNoGear_AndKeepsItsOwnThings()
        {
            var other = Keep(new GameObject("Other"));
            var skin = new GameObject("Skin").AddComponent<SkinnedMeshRenderer>();
            skin.transform.SetParent(other.transform, false);
            skin.sharedMesh = Keep(new Mesh { name = "Another" });
            var pack = Child(other, "Stock pack");
            Assert.That(WornGear.Create(Character, _registry, other, TestHuman.Build(other, _made)), Is.Null);
            Assert.That(pack.gameObject.activeSelf, "its own pack stays");
        }

        [Test]
        public void Helmet_SitsOnTheHead_InPlaceOfTheHat()
        {
            Assert.That(Shown("Hat"), "bareheaded with the hat");
            _gear.Wear(new WornLook { Helmet = "helmet.a" });
            Assert.That(Shown("Helmet") && !Shown("Hat"));
            Assert.That(Named("Helmet").parent, Is.SameAs(_animator.GetBoneTransform(HumanBodyBones.Head)));

            _gear.Wear(new WornLook { Helmet = "helmet.a", HelmetBroken = true });
            Assert.That(!Shown("Helmet") && Shown("Helmet broken") && !Shown("Hat"));

            _gear.Wear(default);
            Assert.That(!Shown("Helmet") && !Shown("Helmet broken") && Shown("Hat"));
        }

        [Test]
        public void Vest_IsAnotherBody_AndTheOwnOneComesBack()
        {
            var own = _skin.sharedMesh;
            _gear.Wear(new WornLook { Vest = "armor.a" });
            Assert.That(_skin.sharedMesh.name, Is.EqualTo("Vest"));
            _gear.Wear(new WornLook { Vest = "armor.a", VestBroken = true });
            Assert.That(_skin.sharedMesh.name, Is.EqualTo("Vest broken"));
            _gear.Wear(default);
            Assert.That(_skin.sharedMesh, Is.SameAs(own));
        }

        [Test]
        public void TheModelsOwnPack_IsNeverShown() => Assert.That(Shown("Stock pack"), Is.False);

        [Test]
        public void Harness_OnlyWithoutABackpack_AndOnlyForWeapons()
        {
            Assert.That(Shown("Harness"), Is.False);
            _gear.Carry(true, true);
            Assert.That(Shown("Harness") && Shown("Holster"));
            var version = _gear.MountVersion;

            _gear.Wear(new WornLook { Pack = "backpack.a" });
            Assert.That(Shown("Pack") && !Shown("Harness"));
            Assert.That(_gear.MountVersion, Is.Not.EqualTo(version), "the weapons move over");
            Assert.That(_gear.Mount("weapon.rifle", false).parent.name, Is.EqualTo("Pack"));
            Assert.That(_gear.Mount("weapon.pistol", true).parent.name, Is.EqualTo("Holster"));
            Assert.That(_gear.Mount("weapon.pistol.own", true), Is.SameAs(_gear.Mount("weapon.pistol", true)), "the owner chose another model for it");
            Assert.That(_gear.Mount("weapon.unknown", false), Is.Null);
        }

        [Test]
        public void TheSameLookAgain_MakesNothingNew()
        {
            var look = new WornLook { Helmet = "helmet.a", Pack = "backpack.a" };
            _gear.Wear(look);
            _gear.Wear(default);
            var count = _body.GetComponentsInChildren<Transform>(true).Length;
            var version = _gear.MountVersion;
            _gear.Wear(look);
            Assert.That(_body.GetComponentsInChildren<Transform>(true), Has.Length.EqualTo(count));
            Assert.That(_gear.MountVersion, Is.Not.EqualTo(version));
            version = _gear.MountVersion;
            _gear.Wear(look);
            Assert.That(_gear.MountVersion, Is.EqualTo(version));
        }

        [Test]
        public void HiddenBody_HidesTheGear_AndFarAwayOnlyTheOutlineStays()
        {
            _gear.Carry(true, true);
            _gear.Wear(new WornLook { Helmet = "helmet.a", Pack = "backpack.a" });
            Assert.That(Drawn("Helmet") && Drawn("Pack") && Drawn("Holster"));
            _gear.Show(false, 2);
            Assert.That(Drawn("Helmet") && Drawn("Pack") && !Drawn("Holster"));
            _gear.Show(true, 0);
            Assert.That(!Drawn("Helmet") && !Drawn("Pack") && !Drawn("Holster"));

            _gear.Wear(new WornLook { Helmet = "helmet.a", HelmetBroken = true });
            Assert.That(Drawn("Helmet broken"), Is.False, "put on while hidden");

            _gear.Wear(default);
            Assert.That(Drawn("Hat"), Is.False, "the helmet came off while hidden, the own hat stays hidden");
            _gear.Show(false, 0);
            Assert.That(Drawn("Hat"), Is.True);
        }

        // ------------------------------------------------------------------ the body

        private T Keep<T>(T o) where T : Object
        {
            _made.Add(o);
            return o;
        }

        private static Transform Child(GameObject parent, string name)
        {
            var t = new GameObject(name).transform;
            t.SetParent(parent.transform, false);
            return t;
        }

        /// <summary>A prefab stand-in: the mesh is on a child, as in the art (the root's own renderer is the webbing).</summary>
        private GameObject Piece(string name, string mount = null)
        {
            var piece = Keep(new GameObject(name));
            Child(piece, "Mesh").gameObject.AddComponent<MeshRenderer>();
            if (mount != null)
            {
                Child(piece, mount);
            }

            return piece;
        }

        private Transform Named(string name)
        {
            foreach (var t in _body.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == name)
                {
                    return t;
                }
            }

            return null;
        }

        private bool Shown(string name) => Named(name) != null && Named(name).gameObject.activeInHierarchy;

        private bool Drawn(string name) => Shown(name) && !Named(name).GetComponentInChildren<Renderer>().forceRenderingOff;
    }
}
