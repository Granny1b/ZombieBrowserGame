using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.DevTools.Editor;
using Game.Net;
using NUnit.Framework;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Game.Tests.EditMode
{
    /// <summary>What the browser build gets instead of the full map (ADR 008, addition of 2026-12-24). Needs no map.</summary>
    public sealed class WebBuildTests
    {
        private readonly List<Object> _made = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var thing in _made.Where(t => t != null))
            {
                Object.DestroyImmediate(thing);
            }

            _made.Clear();
        }

        private T Made<T>(T thing) where T : Object
        {
            _made.Add(thing);
            return thing;
        }

        /// <summary>A triangle with everything the merged meshes of a map carry.</summary>
        private Mesh Shape(string name) => Made(new Mesh
        {
            name = name, vertices = new[] { Vector3.zero, Vector3.up, Vector3.right }, normals = new[] { Vector3.back, Vector3.back, Vector3.back },
            tangents = new Vector4[3], uv = new[] { Vector2.zero, Vector2.up, Vector2.right }, uv2 = new Vector2[3], uv3 = new Vector2[3],
            colors32 = new Color32[3], triangles = new[] { 0, 1, 2 },
        });

        private Material Lit() => Made(new Material(Shader.Find("Universal Render Pipeline/Lit")));

        private GameObject Child(Transform parent, string name, params Type[] with)
        {
            var child = new GameObject(name, with);
            child.transform.SetParent(parent, false);
            return child;
        }

        private MeshFilter Drawn(Transform parent, Mesh mesh, Material material)
        {
            var filter = Child(parent, mesh.name, typeof(MeshFilter), typeof(MeshRenderer)).GetComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            filter.GetComponent<MeshRenderer>().sharedMaterial = material;
            return filter;
        }

        private WebMeshes.Result Lighten(GameObject root, Func<Shader, bool> isPlain)
        {
            var before = root.GetComponentsInChildren<MeshFilter>(true).Select(f => f.sharedMesh).ToList();
            var result = WebMeshes.Lighten(new[] { root }, isPlain);
            _made.AddRange(root.GetComponentsInChildren<MeshFilter>(true).Select(f => f.sharedMesh).Except(before));
            return result;
        }

        // ---------------------------------------------------------------- shapes

        [Test]
        public void AMeshThatIsOnlyDrawn_LeavesMainMemory_AndLosesWhatNobodyReads()
        {
            var world = Made(new GameObject("World"));
            var block = Shape("Block");
            var material = Lit();
            Drawn(world.transform, block, material);
            Drawn(world.transform, block, material);

            var result = Lighten(world, _ => true);

            var now = world.GetComponentsInChildren<MeshFilter>().Select(f => f.sharedMesh).Distinct().ToList();
            Assert.That(now, Has.Count.EqualTo(1), "two renderers of one mesh still share one");
            Assert.That(now[0], Is.Not.SameAs(block));
            Assert.That(now[0].name, Is.EqualTo("Block"));
            Assert.That(now[0].isReadable, Is.False);
            Assert.That(now[0].vertexCount, Is.EqualTo(3));
            Assert.That(now[0].bounds, Is.EqualTo(block.bounds));
            Assert.That(now[0].GetVertexAttributes().Select(a => a.attribute),
                Is.EquivalentTo(new[] { VertexAttribute.Position, VertexAttribute.Normal, VertexAttribute.TexCoord0 }));
            Assert.That(block.isReadable && block.HasVertexAttribute(VertexAttribute.Tangent), Is.True, "the asset itself stays as it is");
            Assert.That((result.Lightened, result.StillReadable, result.After < result.Before), Is.EqualTo((1, 0, true)));
        }

        [Test]
        public void AMeshThatACollider_OrParticles_Need_StaysReadable()
        {
            var world = Made(new GameObject("World"));
            var material = Lit();
            var road = Drawn(world.transform, Shape("Road"), material);
            road.gameObject.AddComponent<MeshCollider>().sharedMesh = road.sharedMesh;
            var cloud = Drawn(world.transform, Shape("Cloud"), material);
            var shape = Child(world.transform, "Dust", typeof(ParticleSystem)).GetComponent<ParticleSystem>().shape;
            shape.shapeType = ParticleSystemShapeType.Mesh;
            shape.mesh = cloud.sharedMesh;
            var (roadBefore, cloudBefore) = (road.sharedMesh, cloud.sharedMesh);

            var result = Lighten(world, _ => true);

            Assert.That(road.sharedMesh, Is.SameAs(roadBefore));
            Assert.That(cloud.sharedMesh, Is.SameAs(cloudBefore));
            Assert.That(roadBefore.isReadable && cloudBefore.isReadable, Is.True);
            Assert.That((result.Lightened, result.StillReadable), Is.EqualTo((0, 2)));
        }

        [Test]
        public void UnderAShaderWeDoNotKnow_AMeshKeepsEveryChannel_AndTheLogNamesIt()
        {
            var world = Made(new GameObject("World"));
            var filter = Drawn(world.transform, Shape("Block"), Lit());
            var result = Lighten(world, _ => false);
            Assert.That(filter.sharedMesh.isReadable, Is.False);
            Assert.That(filter.sharedMesh.GetVertexAttributes(), Has.Length.EqualTo(7));
            Assert.That(result.UnknownShaders, Is.EqualTo(new[] { "Universal Render Pipeline/Lit" }));
        }

        [Test]
        public void TangentsStay_WhereANormalMapMayShow()
        {
            var world = Made(new GameObject("World"));
            var material = Lit();
            material.SetTexture("_BumpMap", Made(new Texture2D(2, 2))); // not in a file, so nobody can say that it is flat
            var filter = Drawn(world.transform, Shape("Block"), material);
            Lighten(world, _ => true);
            Assert.That(filter.sharedMesh.HasVertexAttribute(VertexAttribute.Tangent), Is.True);
            Assert.That(filter.sharedMesh.HasVertexAttribute(VertexAttribute.TexCoord1), Is.False);
        }

        [Test]
        public void ALighterMesh_IsStillWholeInAFile()
        {
            var lighter = Made(WebMeshes.Lighter(Shape("Block"), false, false));
            var path = Path.Combine("Temp", Guid.NewGuid().ToString("N") + ".asset");
            try
            {
                InternalEditorUtility.SaveToSerializedFileAndForget(new Object[] { lighter }, path, false);
                var read = Made((Mesh)InternalEditorUtility.LoadSerializedFileAndForget(path).Single());
                Assert.That(read.isReadable, Is.False);
                using (var data = new SerializedObject(read))
                {
                    data.FindProperty("m_IsReadable").boolValue = true;
                    data.ApplyModifiedPropertiesWithoutUndo();
                }

                Assert.That(read.vertices, Is.EqualTo(new[] { Vector3.zero, Vector3.up, Vector3.right }));
                Assert.That(read.triangles, Is.EqualTo(new[] { 0, 1, 2 }));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestCase("SampleTexture2DNode", 0, ExpectedResult = true)]
        [TestCase("SampleTexture2DNode", 1, ExpectedResult = false, TestName = "a second set of texture coordinates")]
        [TestCase("VertexColorNode", 0, ExpectedResult = false)]
        [TestCase("SubGraphNode", 0, ExpectedResult = false)]
        [TestCase("TangentVectorNode", 0, ExpectedResult = false)]
        public bool AShaderGraphIsPlain_OnlyWithNodesWeKnow(string node, int channel) => WebMeshes.IsPlain(
            "{\n    \"m_Type\": \"UnityEditor.ShaderGraph.GraphData\"\n}\n{\n    \"m_Type\": \"UnityEditor.ShaderGraph.BlockNode\"\n}\n" +
            $"{{\n    \"m_Type\": \"UnityEditor.ShaderGraph.{node}\"\n}}\n{{\n    \"m_Type\": \"UnityEditor.ShaderGraph.UVMaterialSlot\",\n    \"m_Channel\": {channel}\n}}\n");

        [Test]
        public void AShaderWithoutAGraph_IsNotPlain()
        {
            Assert.That(WebMeshes.IsPlain(Shader.Find("Universal Render Pipeline/Lit")), Is.False);
            Assert.That(WebMeshes.IsPlain("Shader \"Something\" {}"), Is.False);
        }

        [Test]
        public void TheBuildWarns_AboutReadableMeshes_ThatWereNotKeptOnPurpose()
        {
            const long much = WebMeshes.WorthAWarning * 4;
            var kept = new Dictionary<string, int> { ["roads.asset"] = 94, ["mixed.asset"] = 1 };
            var found = WebMeshes.Unneeded(new[]
            {
                ("roads.asset", 94, much), ("mixed.asset", 4, much), ("small.asset", 1, 1000L), ("fixed.fbx", 9, much), ("level.unity", 9, much),
            }, kept, path => path != "fixed.fbx");
            Assert.That(found, Has.Count.EqualTo(1));
            Assert.That(found[0], Does.StartWith("mixed.asset (3 meshes, 6"));
        }

        // ---------------------------------------------------------------- pictures

        [TestCase("_Albedo_Map", ExpectedResult = 2048)]
        [TestCase("_BaseMap", ExpectedResult = 2048)]
        [TestCase("_Normal_Map", ExpectedResult = 1024)]
        [TestCase("_BumpMap", ExpectedResult = 1024)]
        [TestCase("_Emission_Map", ExpectedResult = 1024)]
        public int NormalMapsAndGlow_MayBeHalfAsLargeAsColour(string property) => WebTextures.LimitFor(property);

        [Test]
        public void ARendererGetsTheSmallPicture_ThroughACopyOfItsMaterial()
        {
            var world = Made(new GameObject("World"));
            Texture large = Made(new Texture2D(8, 8)), small = Made(new Texture2D(4, 4)), other = Made(new Texture2D(8, 8));
            var (shown, untouched) = (Lit(), Lit());
            shown.SetTexture("_BaseMap", large);
            untouched.SetTexture("_BaseMap", other);
            var renderers = new[] { shown, shown, untouched }.Select(m => Drawn(world.transform, Shape("Block"), m).GetComponent<MeshRenderer>()).ToArray();
            renderers[1].gameObject.SetActive(false);

            WebTextures.UseIn(new[] { world }, picture => picture == large ? small : picture);

            var copy = Made(renderers[0].sharedMaterial);
            Assert.That(copy, Is.Not.SameAs(shown));
            Assert.That(copy.GetTexture("_BaseMap"), Is.SameAs(small));
            Assert.That(renderers[1].sharedMaterial, Is.SameAs(copy), "one copy for all, also for what is switched off");
            Assert.That(renderers[2].sharedMaterial, Is.SameAs(untouched));
            Assert.That(shown.GetTexture("_BaseMap"), Is.SameAs(large), "the material of the pack stays as it is");
        }

        [Test]
        public void OnlyWhatLeadsToALargePicture_IsCopied()
        {
            var uses = new Dictionary<string, string[]>
            {
                ["registry"] = new[] { "registry", "wear", "gun", "sound" },
                ["wear"] = new[] { "helmet", "gun" },
                ["helmet"] = new[] { "steel", "helmet mesh" },
                ["gun"] = new[] { "plastic" },
                ["steel"] = new[] { "large", "shader" },
                ["plastic"] = new[] { "small" },
            };
            IEnumerable<string> Uses(string path) => uses.TryGetValue(path, out var used) ? used : Array.Empty<string>();
            Assert.That(WebTextures.Between("registry", Uses, path => path == "large"), Is.EquivalentTo(new[] { "registry", "wear", "helmet", "steel" }));
            Assert.That(WebTextures.Between("registry", Uses, path => path == "nowhere"), Is.Empty);
        }

        [Test]
        public void ACopiedFile_PointsAtTheOtherCopies_AndElseAtTheSame()
        {
            string a = new string('a', 32), b = new string('b', 32), c = new string('c', 32);
            Assert.That(WebTextures.WithGuids($"m_Texture: {{fileID: 2800000, guid: {a}, type: 3}}\nm_Shader: {{fileID: 1, guid: {b}, type: 3}}",
                    new Dictionary<string, string> { [a] = c }),
                Is.EqualTo($"m_Texture: {{fileID: 2800000, guid: {c}, type: 3}}\nm_Shader: {{fileID: 1, guid: {b}, type: 3}}"));
        }

        // ---------------------------------------------------------------- people

        /// <summary>As in the packs: every body of the pack below one skeleton, all but one switched off.</summary>
        private Transform Person(Transform parent, string name)
        {
            var person = Child(parent, name).transform;
            var hips = Child(person, "Hips").transform;
            Child(hips, "Tail").SetActive(false); // a bone, though it is switched off
            Child(hips, "Hat", typeof(MeshRenderer));
            var shown = Child(person, "Shown", typeof(SkinnedMeshRenderer)).GetComponent<SkinnedMeshRenderer>();
            shown.bones = new[] { hips, hips.GetChild(0) };
            Child(person, "Hidden 1", typeof(SkinnedMeshRenderer)).SetActive(false);
            Child(person, "Hidden 2", typeof(SkinnedMeshRenderer)).SetActive(false);
            return person;
        }

        private static string[] Names(Transform person) => person.GetComponentsInChildren<Transform>(true).Skip(1).Select(t => t.name).ToArray();

        [Test]
        public void BodiesNobodySees_AreRemoved_WhereNothingCanSwitchThemOn()
        {
            var world = Made(new GameObject("World"));
            var plain = Person(world.transform, "Plain");
            var scripted = Person(world.transform, "Scripted");
            scripted.gameObject.AddComponent<MapInfo>(); // any script
            var animated = Person(world.transform, "Animated");
            var clip = Made(new AnimationClip { legacy = true });
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.DiscreteCurve("Hidden 1", typeof(GameObject), "m_IsActive"), AnimationCurve.Constant(0f, 1f, 1f));
            var animation = animated.gameObject.AddComponent<Animation>();
            animation.AddClip(clip, "change");

            Assert.That(WebSceneProcessor.RemoveUnseenBodies(new[] { world }), Is.EqualTo((1, 2)));

            Assert.That(Names(plain), Is.EqualTo(new[] { "Hips", "Tail", "Hat", "Shown" }));
            Assert.That(Names(scripted), Has.Length.EqualTo(6));
            Assert.That(Names(animated), Has.Length.EqualTo(6));
        }
    }
}
