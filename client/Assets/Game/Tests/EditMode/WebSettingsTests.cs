using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Game.Tests.EditMode
{
    /// <summary>The browser has its own quality level with render settings from git (ADR 027).</summary>
    public sealed class WebSettingsTests
    {
        [Test]
        public void EachPlatform_KeepsItsQualityLevel()
        {
            Assert.That(QualitySettings.names, Is.EqualTo(new[] { "Mobile", "PC", "Web" }), "Platforms name their level by position.");
            var lines = File.ReadAllLines("ProjectSettings/QualitySettings.asset").Select(l => l.Trim()).ToArray();
            Assert.That(lines, Does.Contain("Server: 0").And.Contain("Standalone: 1").And.Contain("WebGL: 2"));
        }

        [Test]
        public void TheBrowsersRenderSettings_NeedNothingThatIsNotInGit()
        {
            var pipeline = QualitySettings.GetRenderPipelineAssetAt(2);
            Assert.That(pipeline, Is.Not.Null);
            var path = AssetDatabase.GetAssetPath(pipeline);
            Assert.That(path, Is.EqualTo("Assets/Settings/WebGL_RPAsset.asset"));
            var local = AssetDatabase.GetDependencies(path, true).Where(d =>
                d.StartsWith("Assets/ThirdParty/") || d.StartsWith("Assets/Synty/") || d.StartsWith("Assets/AssetRegistry/Local/"));
            Assert.That(local, Is.Empty);
        }
    }
}
