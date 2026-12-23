using Game.DevTools.Editor;
using NUnit.Framework;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Tests.EditMode
{
    public sealed class SlimMeshTests
    {
        private Mesh _mesh, _slim;

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_mesh);
            Object.DestroyImmediate(_slim);
        }

        [Test]
        public void KeepsTheShape_AndTheTwoStrongestBones_AndDropsTheRest()
        {
            _mesh = new Mesh
            {
                vertices = new[] { Vector3.zero, Vector3.up, Vector3.right }, normals = new[] { Vector3.back, Vector3.back, Vector3.back },
                uv = new[] { Vector2.zero, Vector2.up, Vector2.right }, uv2 = new Vector2[3], tangents = new Vector4[3], triangles = new[] { 0, 1, 2 },
                bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity, Matrix4x4.identity },
            };
            using (var counts = new NativeArray<byte>(new byte[] { 1, 2, 3 }, Allocator.Temp))
            using (var weights = new NativeArray<BoneWeight1>(new[]
                   {
                       Weight(2, 1f), Weight(0, 0.7f), Weight(1, 0.3f), Weight(1, 0.6f), Weight(0, 0.2f), Weight(2, 0.2f),
                   }, Allocator.Temp))
            {
                _mesh.SetBoneWeights(counts, weights);
            }

            _slim = SlimMesh.Of(_mesh, false);
            Assert.AreEqual(3, _slim.vertexCount);
            Assert.AreEqual(3, _slim.bindposes.Length);
            Assert.AreEqual(_mesh.bounds, _slim.bounds);
            Assert.IsTrue(_slim.HasVertexAttribute(VertexAttribute.Normal) && _slim.HasVertexAttribute(VertexAttribute.TexCoord0));
            Assert.IsFalse(_slim.HasVertexAttribute(VertexAttribute.Tangent) || _slim.HasVertexAttribute(VertexAttribute.TexCoord1));
            Assert.AreEqual(2, _slim.GetVertexAttributeDimension(VertexAttribute.BlendWeight));
            var at = System.Array.IndexOf(_slim.vertices, Vector3.right);
            var bone = _slim.boneWeights[at];
            Assert.AreEqual(1, bone.boneIndex0);
            Assert.AreEqual(0.75f, bone.weight0, 0.001f);
            Assert.AreEqual(0.25f, bone.weight1, 0.001f);
        }

        [Test]
        public void ANormalMapCounts_OnlyWhereTheMeshShowsIt()
        {
            _mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.up, Vector3.right }, uv = new[] { Vector2.zero, Vector2.up * 0.4f, Vector2.right * 0.4f }, triangles = new[] { 0, 1, 2 } };
            var map = new Texture2D(8, 8, TextureFormat.RGBA32, false, true);
            var pixels = new Color32[64];
            System.Array.Fill(pixels, new Color32(127, 127, 255, 255));
            pixels[63] = new Color32(200, 127, 255, 255); // the far corner, not on the mesh
            map.SetPixels32(pixels);
            Assert.IsTrue(SlimMesh.FlatOn(_mesh, map));
            pixels[1] = pixels[63];
            map.SetPixels32(pixels);
            Assert.IsFalse(SlimMesh.FlatOn(_mesh, map));
            Object.DestroyImmediate(map);
        }

        private static BoneWeight1 Weight(int bone, float weight) => new BoneWeight1 { boneIndex = bone, weight = weight };
    }
}
