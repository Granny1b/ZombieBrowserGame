using System.IO;
using FishNet.Object;
using FishNet.Object.Prediction;
using NUnit.Framework;

namespace Game.Net.FishNet.Tests
{
    /// <summary>
    /// ADR 005 W22: FishNet 4.7.5 is embedded under <c>Packages/com.firstgeargames.fishnet</c> with ZGZ patch (a), the
    /// server catch-up hook, and the player's motor implements it. The policy itself is tested FishNet-free
    /// (<c>InputCatchUpTests</c>); the hook's call site is exercised by the live runs (server-stats <c>inputQueue.caughtUp</c>).
    /// </summary>
    public sealed class CatchUpPatchTests
    {
        [Test]
        public void FishNet_IsTheEmbedded475_WithPatchA_AndItsNotices()
        {
            Assert.That(FishNetPackages.FishNetVersion, Is.EqualTo("4.7.5"));
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(NetworkBehaviour).Assembly);
            Assert.That(package, Is.Not.Null);
            Assert.That(package.name, Is.EqualTo("com.firstgeargames.fishnet"));
            Assert.That(package.source, Is.EqualTo(UnityEditor.PackageManager.PackageSource.Embedded));
            Assert.That(package.version, Is.EqualTo("4.7.5"));

            var root = package.resolvedPath;
            foreach (var notice in new[] { "LICENSE.txt", "NOTICE.txt", "THIRD PARTY NOTICE.md", "ZGZ-PATCHES.txt" })
            {
                Assert.That(File.Exists(Path.Combine(root, notice)), Is.True, notice);
            }

            var patched = File.ReadAllText(Path.Combine(root, "Runtime", "Object", "NetworkBehaviour", "NetworkBehaviour.Prediction.cs"));
            Assert.That(patched, Does.StartWith("﻿// Modified by ZombieGrandZ").Or.StartWith("// Modified by ZombieGrandZ"),
                "Apache-2.0 4(b): a modified file says so");
            Assert.That(patched, Does.Contain("ZGZ patch (a)"));
            Assert.That(patched, Does.Contain("this is IServerReplicateCatchUp"));
            Assert.That(File.ReadAllText(Path.Combine(root, "ZGZ-PATCHES.txt")), Does.Contain("(a) Bounded server catch-up hook"));
        }

        [Test]
        public void ThePlayerMotor_ImplementsTheCatchUpHook()
        {
            Assert.That(typeof(IServerReplicateCatchUp).IsAssignableFrom(typeof(FishNetPredictedMotor)), Is.True);
        }
    }
}
