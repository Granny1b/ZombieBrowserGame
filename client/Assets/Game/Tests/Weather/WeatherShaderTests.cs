using System;
using System.IO;
using System.Linq;
using Game.Weather.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Game.Tests.Weather
{
    /// <summary>The local copies of the evening's shaders (ADR 044 W4).</summary>
    public sealed class WeatherShaderTests
    {
        private static readonly WeatherShaders.Patch Patch = new WeatherShaders.Patch
        {
            Shader = "A/Sky", Copy = "ZGZ Local/B", Changes = new[] { ("return 1;", "col += 0; return 1;") },
        };

        [Test]
        public void ItAddsItsWords_AndTheCopyHasItsOwnName() =>
            Assert.That(WeatherShaders.Apply(Patch, "Shader \"A/Sky\"\r\n{ return 1; }", "x"), Is.EqualTo("Shader \"ZGZ Local/B\"\n{ col += 0; return 1; }"));

        [TestCase("Shader \"A/Sky\" { return 2; }", TestName = "APlaceThatIsGone_StopsLoudly")]
        [TestCase("Shader \"A/Sky\" { return 1; return 1; }", TestName = "APlaceThatIsThereTwice_StopsLoudly")]
        [TestCase("Shader \"ZGZ Local/B\" { return 1; }", TestName = "ACopyOfACopy_IsNotMade")]
        public void AnotherVersion(string text)
        {
            var wrong = Assert.Throws<InvalidOperationException>(() => WeatherShaders.Apply(Patch, text, "Sky.shader"));
            Assert.That(wrong.Message, Does.StartWith("Sky.shader"));
        }

        [Test]
        public void TheShadersOnThisPc_AreTheOnesItKnows_AndTheCopiesCompile()
        {
            if (Shader.Find(WeatherShaders.All[0].Shader) == null)
            {
                Assert.Ignore("No local map on this PC.");
            }

            foreach (var patch in WeatherShaders.All)
            {
                var original = AssetDatabase.GetAssetPath(Shader.Find(patch.Shader));
                Assert.DoesNotThrow(() => WeatherShaders.Apply(patch, File.ReadAllText(original), original));
                var copy = AssetDatabase.LoadAssetAtPath<Shader>(WeatherLocalLook.PathOf(patch));
                Assert.That(copy, Is.Not.Null, "Tools > Setup > Map Local Weather Look");
                Assert.That(copy.name, Is.EqualTo(patch.Copy));
                Assert.That(ShaderUtil.GetShaderMessages(copy).Select(m => m.message), Is.Empty);
            }
        }
    }
}
