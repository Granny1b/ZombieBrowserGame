using System.IO;
using NUnit.Framework;

namespace Game.Net.FishNet.Tests
{
    /// <summary>The vendored Bayou keeps the patches of its CHANGELOG.txt that nothing else would miss.</summary>
    public sealed class BayouPatchTests
    {
        private const string Root = "Packages/com.firstgeargames.fishnet.bayou/";

        [Test]
        public void BothSockets_SendAtOnce_PatchF([Values("Core/ServerSocket.cs", "Core/ClientSocket.cs")] string file)
        {
            var code = File.ReadAllText(Path.GetFullPath(Root + file));
            Assert.That(code, Does.Contain("new TcpConfig(true,"), "the first value is noDelay");
            Assert.That(code, Does.Not.Contain("new TcpConfig(false,"));
            Assert.That(File.ReadAllText(Path.GetFullPath(Root + "CHANGELOG.txt")), Does.Contain("(f) Core/ServerSocket.cs"));
        }
    }
}
